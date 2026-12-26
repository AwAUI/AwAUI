using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Css;
using AwAUI.Platform;
using AwAUI.UI;
using UiText = AwAUI.UI.Text;

namespace AwAUI.Samples.MobileServices;

/// <summary>
/// 移动端平台服务验收页：原生消息框、分享面板、剪贴板、触觉反馈与打开链接。
/// 每个场景的结果以 <c>[AWAUI_SERVICES]</c> 前缀写入日志（iOS 标准输出 / Android logcat），
/// 启动时指定场景名（iOS 环境变量 <c>AWAUI_SERVICES_SCENARIO</c>、Android Intent extra <c>scenario</c>）会在首帧后自动执行。
/// </summary>
public sealed class ServicesPage : Component
{
    public const string LogPrefix = "[AWAUI_SERVICES]";

    readonly Action<string> _log;
    readonly string? _autoScenario;
    readonly List<(string Name, string Label, Func<Task<string>> Run)> _scenarios;
    string _lastResult = "尚未运行";
    bool _autoStarted;

    public ServicesPage(Action<string> log, string? autoScenario = null)
    {
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _autoScenario = string.IsNullOrWhiteSpace(autoScenario) ? null : autoScenario.Trim();
        _scenarios = new()
        {
            ("message", "提示框（Ok）", () => Dialog(new MessageBoxOptions
            {
                Title = "已保存",
                Message = "更改已写入草稿。",
            })),
            ("okcancel", "确认框（OkCancel）", () => Dialog(new MessageBoxOptions
            {
                Title = "上传照片？",
                Message = "将使用移动数据上传 3 张照片。",
                Kind = MessageBoxKind.Question,
                Buttons = MessageBoxButtons.OkCancel,
            })),
            ("yesno", "是 / 否（YesNo）", () => Dialog(new MessageBoxOptions
            {
                Title = "开启通知？",
                Message = "有新消息时提醒你。",
                Kind = MessageBoxKind.Question,
                Buttons = MessageBoxButtons.YesNo,
            })),
            ("yesnocancel", "保存更改（YesNoCancel）", () => Dialog(new MessageBoxOptions
            {
                Title = "保存对文稿的更改？",
                Message = "不保存将丢失最近的编辑。",
                Kind = MessageBoxKind.Warning,
                Buttons = MessageBoxButtons.YesNoCancel,
            })),
            ("destructive", "破坏性确认（删除）", () => Dialog(new MessageBoxOptions
            {
                Title = "删除 12 个项目？",
                Message = "此操作无法撤销。",
                Kind = MessageBoxKind.Warning,
                Buttons = MessageBoxButtons.OkCancel,
                ConfirmText = "删除",
                CancelText = "保留",
                IsDestructive = true,
            })),
            ("token", "令牌取消（3 秒后自动关闭）", DialogCancelledByToken),
            ("share", "分享文本 + 链接", () => Share(new ShareRequest
            {
                Title = "AwAUI",
                Text = "来自 AwAUI 的分享",
                Uri = new Uri("https://example.com/awaui"),
            })),
            ("share-file", "分享文件（缓存目录）", ShareFile),
            ("share-files", "分享多个文件 + 文本", ShareFiles),
            ("share-outside", "分享应用目录外的文件", ShareOutsideFile),
            ("clipboard", "剪贴板往返", ClipboardRoundTrip),
            ("haptics", "触觉反馈（Success）", () =>
            {
                var haptics = Platform.Haptics;
                haptics.Perform(HapticFeedbackKind.Success);
                return Task.FromResult("supported=" + haptics.IsSupported);
            }),
            ("open-url", "打开链接", async () =>
                "launched=" + await Platform.Launcher.LaunchUriAsync(new Uri("https://example.com/"))),
            ("preferences-write", "保存示例首选项", () => Task.FromResult(WritePreferences())),
            ("preferences-verify", "重启后验证并删除示例首选项", () => Task.FromResult(VerifyPreferences())),
        };
    }

    public static StyleSheet Styles { get; } = StyleSheet.Parse("""
        .page {
            width: 100%;
            height: 100%;
            padding: 56px 20px 32px 20px;
            display: flex;
            flex-direction: column;
            gap: 10px;
            overflow-y: auto;
            background-color: #0f172a;
            color: #f8fafc;
        }
        .title {
            font-size: 22px;
            font-weight: 700;
            color: #38bdf8;
        }
        .result {
            font-size: 13px;
            color: #cbd5e1;
            padding: 10px 12px;
            border-radius: 10px;
            background-color: #1e293b;
        }
        button.btn {
            height: 44px;
            padding: 0 16px;
            border-radius: 12px;
            font-size: 15px;
            font-weight: 600;
            border: 1px solid #334155;
            background-color: #1e293b;
            color: #f8fafc;
        }
        """);

    protected override void OnMount()
    {
        if (_autoScenario is null || _autoStarted) return;
        _autoStarted = true;
        _ = RunAutoAsync();
    }

    async Task RunAutoAsync()
    {
        // 等首帧呈现、窗口挂好根视图控制器 / Activity 完成布局后再弹系统界面
        await Task.Delay(1500);
        var scenario = _scenarios.Find(s => string.Equals(s.Name, _autoScenario, StringComparison.OrdinalIgnoreCase));
        if (scenario.Run is null)
        {
            _log($"{LogPrefix} unknown scenario '{_autoScenario}'");
            return;
        }
        await RunAsync(scenario.Name, scenario.Run);
    }

    async Task RunAsync(string name, Func<Task<string>> run)
    {
        _log($"{LogPrefix} {name} start platform={Platform.PlatformName}");
        string result;
        try
        {
            result = await run();
        }
        catch (OperationCanceledException)
        {
            result = "canceled";
        }
        catch (Exception ex)
        {
            result = "error " + ex.GetType().Name + ": " + ex.Message;
        }
        _log($"{LogPrefix} {name} -> {result}");
        _lastResult = name + " → " + result;
        Invalidate();
    }

    async Task<string> Dialog(MessageBoxOptions options)
    {
        var dialogs = Platform.Dialogs;
        if (!dialogs.IsSupported) return "unsupported-service";
        return (await dialogs.ShowAsync(options)).ToString();
    }

    async Task<string> DialogCancelledByToken()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var result = await Platform.Dialogs.ShowAsync(new MessageBoxOptions
        {
            Title = "3 秒后自动关闭",
            Message = "取消令牌触发后对话框应自行消失。",
            Buttons = MessageBoxButtons.OkCancel,
        }, cts.Token);
        return result.ToString();
    }

    async Task<string> Share(ShareRequest request)
    {
        var share = Platform.Share;
        if (!share.IsSupported) return "unsupported-service";
        return "started=" + await share.ShareAsync(request);
    }

    // Android 上临时目录就是应用缓存目录（Context.CacheDir），在 AwAUIFileProvider 的根目录内
    async Task<string> ShareFile()
    {
        string path = Path.Combine(Path.GetTempPath(), "awaui-share.txt");
        File.WriteAllText(path, "AwAUI 分享文件示例\n");
        return $"path={path} " + await Share(new ShareRequest { Title = "awaui-share.txt", Files = new StorageFile[] { new LocalFile(path) } });
    }

    // 缓存目录的文本 + 应用数据目录（Android 为 Context.FilesDir）的 PNG，外加文字与链接：Android 用 ACTION_SEND_MULTIPLE
    async Task<string> ShareFiles()
    {
        string text = Path.Combine(Path.GetTempPath(), "awaui-notes.txt");
        File.WriteAllText(text, "AwAUI 多文件分享\n");
        string dataDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        Directory.CreateDirectory(dataDir);
        string png = Path.Combine(dataDir, "awaui-pixel.png");
        File.WriteAllBytes(png, Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg=="));
        return $"paths={text},{png} " + await Share(new ShareRequest
        {
            Title = "AwAUI 文件",
            Text = "两个附件",
            Uri = new Uri("https://example.com/awaui"),
            Files = new StorageFile[] { new LocalFile(text), new LocalFile(png) },
        });
    }

    // 应用目录之外、但应用可读的文件：Android 先复制到缓存目录 awaui-share/ 再分享
    async Task<string> ShareOutsideFile()
    {
        string path = File.Exists("/system/etc/hosts") ? "/system/etc/hosts" : "/etc/hosts";
        return $"path={path} " + await Share(new ShareRequest { Title = "hosts", Files = new StorageFile[] { new LocalFile(path) } });
    }

    async Task<string> ClipboardRoundTrip()
    {
        var clipboard = Platform.Clipboard;
        string text = "awaui-clipboard-" + DateTime.UtcNow.Ticks;
        bool set = await clipboard.SetTextAsync(text);
        string? read = await clipboard.GetTextAsync();
        return $"set={set} roundtrip={string.Equals(read, text, StringComparison.Ordinal)}";
    }

    const string ThemeKey = "MobileServices.theme";
    const string SizeKey = "MobileServices.fontSize";
    const string SerifKey = "MobileServices.serif";

    string WritePreferences()
    {
        var preferences = Platform.Preferences;
        if (!preferences.IsSupported) return "unsupported-service";
        preferences.SetString(ThemeKey, "dark");
        preferences.SetInt(SizeKey, 18);
        preferences.SetBool(SerifKey, true);
        preferences.Flush();
        return "written";
    }

    string VerifyPreferences()
    {
        var preferences = Platform.Preferences;
        if (!preferences.IsSupported) return "unsupported-service";
        if (!preferences.ContainsKey(ThemeKey) && !preferences.ContainsKey(SizeKey) && !preferences.ContainsKey(SerifKey))
            return "missing";
        if (preferences.GetString(ThemeKey) != "dark" || preferences.GetInt(SizeKey) != 18 || !preferences.GetBool(SerifKey))
            return "mismatch";
        if (!preferences.Remove(ThemeKey) || !preferences.Remove(SizeKey) || !preferences.Remove(SerifKey))
            return "remove-failed";
        return "verified";
    }

    protected override Node Build()
    {
        var page = new Div
        {
            Class = "page",
            Children =
            {
                new UiText("平台服务") { Class = "title" },
                new UiText(_lastResult) { Class = "result" },
            },
        };
        foreach (var (name, label, run) in _scenarios)
        {
            page.Children.Add(new Button(label)
            {
                Class = "btn",
                OnClick = e => { _ = RunAsync(name, run); },
            });
        }
        return page;
    }

    /// <summary>按普通路径给出的文件（iOS 按路径分享；Android 经 AwAUIFileProvider 转成 content:// URI）。</summary>
    sealed class LocalFile(string path) : StorageFile
    {
        public override string Name => System.IO.Path.GetFileName(path);
        public override string Path => path;
        public override Task<Stream> OpenReadAsync() => Task.FromResult<Stream>(File.OpenRead(path));
        public override Task<Stream> OpenWriteAsync() => Task.FromResult<Stream>(File.Create(path));
        public override Task<long> GetSizeAsync() => Task.FromResult(new FileInfo(path).Length);
    }
}
