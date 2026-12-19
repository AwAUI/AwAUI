using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Android.App;
using Android.Content;
using Android.OS;
using Android.Views;
using AwAUI.Mobile;
using AwAUI.Platform;
using AndroidUri = Android.Net.Uri;

namespace AwAUI.Android;

/// <summary>Android 触觉反馈服务（基于 <see cref="View.PerformHapticFeedback(FeedbackConstants)"/>）。</summary>
public sealed class AndroidHapticsService : IHapticsService
{
    readonly AndroidPlatform _platform;
    readonly Activity _activity;

    public AndroidHapticsService(AndroidPlatform platform, Activity activity)
    {
        _platform = platform ?? throw new ArgumentNullException(nameof(platform));
        _activity = activity ?? throw new ArgumentNullException(nameof(activity));
    }

    public void Perform(HapticFeedbackKind kind)
    {
        var view = (View?)_platform.CurrentWindow?.View ?? _activity.Window?.DecorView;
        if (view is null) return;

        FeedbackConstants constant = MapFeedbackConstant(kind);
        view.PerformHapticFeedback(constant);
    }

    static FeedbackConstants MapFeedbackConstant(HapticFeedbackKind kind)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            return kind switch
            {
                HapticFeedbackKind.Success => FeedbackConstants.Confirm,
                HapticFeedbackKind.Error => FeedbackConstants.Reject,
                HapticFeedbackKind.Warning => FeedbackConstants.Reject,
                HapticFeedbackKind.Selection => FeedbackConstants.ClockTick,
                HapticFeedbackKind.Heavy => FeedbackConstants.LongPress,
                HapticFeedbackKind.Medium => FeedbackConstants.ContextClick,
                _ => FeedbackConstants.KeyboardTap,
            };
        }

        return kind switch
        {
            HapticFeedbackKind.Heavy => FeedbackConstants.LongPress,
            HapticFeedbackKind.Selection => FeedbackConstants.ClockTick,
            HapticFeedbackKind.Medium => FeedbackConstants.ContextClick,
            _ => FeedbackConstants.KeyboardTap,
        };
    }
}

/// <summary>
/// Android 系统分享面板服务（<see cref="Intent.ActionSend"/> / <see cref="Intent.ActionSendMultiple"/> + <c>Intent.CreateChooser</c>）。
/// <para>
/// 文件按 <see cref="StorageFile.Path"/> 分三类：<c>content://</c> URI（如 SAF 选择结果）原样分享；应用缓存、文件、外部缓存、
/// 外部文件目录下的普通路径（含 <c>file://</c>）经 <see cref="AwAUIFileProvider"/> 转成 <c>content://</c> URI；
/// 其余路径（其他目录、无路径但可读的文件）先用 <see cref="StorageFile.OpenReadAsync"/> 复制到缓存目录下的
/// <c>awaui-share/</c> 再分享（超过一天的旧副本在下次分享时清理）。任何一个文件无法读取或复制时不弹面板，返回 false。
/// 分享目标通过 <c>FLAG_GRANT_READ_URI_PERMISSION</c> 与 <see cref="ClipData"/> 获得只读的临时授权。
/// </para>
/// </summary>
public sealed class AndroidShareService : IShareService
{
    static readonly TimeSpan s_stagingMaxAge = TimeSpan.FromDays(1);

    readonly Activity _activity;
    readonly AndroidDispatcher _dispatcher;

    public AndroidShareService(Activity activity, AndroidDispatcher dispatcher)
    {
        _activity = activity ?? throw new ArgumentNullException(nameof(activity));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    public Task<bool> ShareAsync(ShareRequest request)
    {
        if (request is null || request.IsEmpty)
            return Task.FromResult(false);
        return ShareCoreAsync(request);
    }

    async Task<bool> ShareCoreAsync(ShareRequest request)
    {
        // 复制文件可能较慢，放到线程池；启动 Activity 回到 UI 线程
        IReadOnlyList<(AndroidUri Uri, string Mime)>? files;
        try
        {
            files = request.Files.Count == 0
                ? Array.Empty<(AndroidUri, string)>()
                : await Task.Run(() => ResolveFilesAsync(request.Files)).ConfigureAwait(false);
        }
        catch
        {
            files = null;
        }
        if (files is null) return false;
        var resolved = files;

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Action action = () =>
        {
            try
            {
                tcs.TrySetResult(StartShareIntent(request, resolved));
            }
            catch
            {
                tcs.TrySetResult(false);
            }
        };

        if (_dispatcher.CheckAccess()) action();
        else _dispatcher.Post(action);
        return await tcs.Task.ConfigureAwait(false);
    }

    /// <summary>把每个文件解析为可授权的 <c>content://</c> URI 与 MIME 类型；任一失败返回 null。</summary>
    async Task<IReadOnlyList<(AndroidUri Uri, string Mime)>?> ResolveFilesAsync(IReadOnlyList<StorageFile> files)
    {
        var result = new List<(AndroidUri, string)>(files.Count);
        string? stagingDir = null;
        for (int i = 0; i < files.Count; i++)
        {
            var f = files[i];
            if (f is null) return null;
            AndroidUri? uri = null;
            if (f is AndroidStorageFile asf)
            {
                uri = asf.ContentUri;
            }
            else
            {
                switch (MobileShareLogic.ClassifyPath(f.Path, out string? localPath))
                {
                    case MobileSharePathKind.ContentUri:
                        uri = AndroidUri.Parse(f.Path.Trim());
                        break;
                    case MobileSharePathKind.LocalFile:
                        if (!File.Exists(localPath)) return null;
                        uri = AwAUIFileProvider.GetUriForFile(_activity, localPath!);
                        break;
                }
                if (uri is null)
                {
                    stagingDir ??= CreateStagingDirectory();
                    string? copy = await CopyToStagingAsync(f, stagingDir).ConfigureAwait(false);
                    if (copy is null) return null;
                    uri = AwAUIFileProvider.GetUriForFile(_activity, copy);
                }
            }
            if (uri is null) return null;

            string mime = MobileShareLogic.MimeTypeForFile(f.Name);
            if (mime == "*/*" && uri.Scheme == "content")
            {
                // content:// 的真实类型由提供方给出（SAF 文档名不一定带扩展名）
                try { mime = _activity.ContentResolver?.GetType(uri) ?? mime; }
                catch (Java.Lang.SecurityException) { }
            }
            result.Add((uri, mime));
        }
        return result;
    }

    string CreateStagingDirectory()
    {
        string root = Path.Combine(_activity.CacheDir!.AbsolutePath, MobileShareLogic.StagingDirectoryName);
        Directory.CreateDirectory(root);
        // 接收方可能在分享面板关闭后才读文件，所以不立即删除副本，只清理一天前的
        foreach (string dir in Directory.EnumerateDirectories(root))
        {
            try
            {
                if (DateTime.UtcNow - Directory.GetLastWriteTimeUtc(dir) > s_stagingMaxAge)
                    Directory.Delete(dir, recursive: true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        string staging = Path.Combine(root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        return staging;
    }

    static async Task<string?> CopyToStagingAsync(StorageFile file, string stagingDir)
    {
        string name = MobileShareLogic.SafeFileName(string.IsNullOrEmpty(file.Name) ? Path.GetFileName(file.Path) : file.Name);
        string target = Path.Combine(stagingDir, name);
        for (int n = 2; File.Exists(target); n++)
            target = Path.Combine(stagingDir, Path.GetFileNameWithoutExtension(name) + " (" + n + ")" + Path.GetExtension(name));
        try
        {
            using var source = await file.OpenReadAsync().ConfigureAwait(false);
            using var destination = File.Create(target);
            await source.CopyToAsync(destination).ConfigureAwait(false);
            return target;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or Java.Lang.Exception)
        {
            try { File.Delete(target); } catch (IOException) { }
            return null;
        }
    }

    bool StartShareIntent(ShareRequest request, IReadOnlyList<(AndroidUri Uri, string Mime)> files)
    {
        string? combinedText = BuildShareText(request.Text, request.Uri);
        Intent intent;
        if (MobileShareLogic.UseSendMultiple(files.Count))
        {
            intent = new Intent(Intent.ActionSendMultiple);
            var list = new List<IParcelable>(files.Count);
            var mimes = new string?[files.Count];
            for (int i = 0; i < files.Count; i++)
            {
                list.Add(files[i].Uri);
                mimes[i] = files[i].Mime;
            }
            intent.SetType(MobileShareLogic.ResolveIntentMimeType(mimes));
            intent.PutParcelableArrayListExtra(Intent.ExtraStream, list);
        }
        else if (files.Count == 1)
        {
            intent = new Intent(Intent.ActionSend);
            intent.SetType(files[0].Mime);
            intent.PutExtra(Intent.ExtraStream, files[0].Uri);
        }
        else
        {
            if (string.IsNullOrEmpty(combinedText)) return false;
            intent = new Intent(Intent.ActionSend);
            intent.SetType("text/plain");
        }

        if (files.Count > 0)
        {
            // EXTRA_STREAM 本身不会带上授权：URI 同时放进 ClipData，CreateChooser 会把 ClipData 与授权标志转给选中的目标
            var clip = ClipData.NewRawUri(request.Title ?? "", files[0].Uri);
            if (clip is not null)
            {
                for (int i = 1; i < files.Count; i++)
                    clip.AddItem(new ClipData.Item(files[i].Uri));
                intent.ClipData = clip;
            }
            intent.AddFlags(ActivityFlags.GrantReadUriPermission);
        }

        if (!string.IsNullOrEmpty(request.Title))
            intent.PutExtra(Intent.ExtraSubject, request.Title);
        if (!string.IsNullOrEmpty(combinedText))
            intent.PutExtra(Intent.ExtraText, combinedText);

        using (intent)
        using (var chooser = Intent.CreateChooser(intent, request.Title))
        {
            if (chooser is null) return false;
            try
            {
                _activity.StartActivity(chooser);
                return true;
            }
            catch (Exception ex) when (ex is ActivityNotFoundException or Java.Lang.SecurityException)
            {
                return false;
            }
        }
    }

    static string? BuildShareText(string? text, Uri? uri)
    {
        if (!string.IsNullOrEmpty(text) && uri is not null)
            return text + "\n" + uri.AbsoluteUri;
        if (!string.IsNullOrEmpty(text)) return text;
        return uri?.AbsoluteUri;
    }
}

/// <summary>Android Deep Link / 文件关联唤起服务（接收 <c>Activity.Intent</c> 与 <c>OnNewIntent</c>）。</summary>
public sealed class AndroidAppActivationService : IAppActivationService
{
    readonly Activity _activity;
    AppActivationArgs? _initialActivation;

    public AndroidAppActivationService(Activity activity)
    {
        _activity = activity ?? throw new ArgumentNullException(nameof(activity));
        _initialActivation = TryParseIntent(activity.Intent);
    }

    public AppActivationArgs? InitialActivation => _initialActivation;
    public event Action<AppActivationArgs>? Activated;

    internal void HandleIntent(Intent? intent)
    {
        var args = TryParseIntent(intent);
        if (args is null) return;
        _initialActivation ??= args;
        Activated?.Invoke(args);
    }

    AppActivationArgs? TryParseIntent(Intent? intent)
    {
        if (intent is null) return null;
        string? action = intent.Action;
        if (!string.Equals(action, Intent.ActionView, StringComparison.Ordinal)
            && !string.Equals(action, Intent.ActionSend, StringComparison.Ordinal))
        {
            return null;
        }

        AndroidUri? androidUri = intent.Data;
        if (androidUri is null) return null;
        string? raw = androidUri.ToString();
        if (string.IsNullOrEmpty(raw)) return null;

        if (raw!.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
        {
            var file = new AndroidStorageFile(_activity, androidUri);
            Uri.TryCreate(raw, UriKind.Absolute, out var parsed);
            return new AppActivationArgs(AppActivationKind.File, parsed, new StorageFile[] { file });
        }

        if (Uri.TryCreate(raw, UriKind.Absolute, out var uri))
            return new AppActivationArgs(AppActivationKind.Uri, uri);

        return null;
    }
}

/// <summary>Android 系统状态栏与导航栏前景图标外观服务。</summary>
public sealed class AndroidSystemBarsService : ISystemBarsService
{
    readonly Activity _activity;
    SystemBarStyle _statusBarStyle = SystemBarStyle.Default;
    SystemBarStyle _navigationBarStyle = SystemBarStyle.Default;

    public AndroidSystemBarsService(Activity activity) =>
        _activity = activity ?? throw new ArgumentNullException(nameof(activity));

    public SystemBarStyle StatusBarStyle => _statusBarStyle;
    public SystemBarStyle NavigationBarStyle => _navigationBarStyle;

    public void SetStatusBarStyle(SystemBarStyle style)
    {
        _statusBarStyle = style;
        Apply();
    }

    public void SetNavigationBarStyle(SystemBarStyle style)
    {
        _navigationBarStyle = style;
        Apply();
    }

    internal void Apply()
    {
        var window = _activity.Window;
        var decor = window?.DecorView;
        if (window is null || decor is null) return;

        if (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            var controller = window.InsetsController;
            if (controller is null) return;

            const int lightStatus = (int)WindowInsetsControllerAppearance.LightStatusBars;
            const int lightNav = (int)WindowInsetsControllerAppearance.LightNavigationBars;

            if (_statusBarStyle != SystemBarStyle.Default)
            {
                int value = _statusBarStyle == SystemBarStyle.DarkContent ? lightStatus : 0;
                controller.SetSystemBarsAppearance(value, lightStatus);
            }
            if (_navigationBarStyle != SystemBarStyle.Default)
            {
                int value = _navigationBarStyle == SystemBarStyle.DarkContent ? lightNav : 0;
                controller.SetSystemBarsAppearance(value, lightNav);
            }
        }
        else
        {
#pragma warning disable CA1422 // API < 30 回退使用 SystemUiFlags
            var flags = decor.SystemUiFlags;
            if (_statusBarStyle == SystemBarStyle.DarkContent)
                flags |= SystemUiFlags.LightStatusBar;
            else if (_statusBarStyle == SystemBarStyle.LightContent)
                flags &= ~SystemUiFlags.LightStatusBar;

            if (OperatingSystem.IsAndroidVersionAtLeast(26))
            {
                if (_navigationBarStyle == SystemBarStyle.DarkContent)
                    flags |= SystemUiFlags.LightNavigationBar;
                else if (_navigationBarStyle == SystemBarStyle.LightContent)
                    flags &= ~SystemUiFlags.LightNavigationBar;
            }
            decor.SystemUiFlags = flags;
#pragma warning restore CA1422
        }
    }
}
