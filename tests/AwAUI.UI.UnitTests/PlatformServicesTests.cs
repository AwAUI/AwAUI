using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Headless;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.Platform;
using AwAUI.Threading;
using AwAUI.UI;

namespace AwAUI.UI.UnitTests;

/// <summary>统一平台服务入口（<see cref="PlatformServices"/>）的可达性与语义契约。</summary>
public class PlatformServicesTests
{
    static readonly PropertyInfo[] ServiceProperties = typeof(PlatformServices)
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.Name is not (nameof(PlatformServices.Backend) or nameof(PlatformServices.Owner) or nameof(PlatformServices.PlatformName) or nameof(PlatformServices.Settings)))
        .ToArray();

    [Fact]
    public void Every_service_property_is_never_null_even_without_a_backend()
    {
        foreach (var property in ServiceProperties)
            Assert.True(property.GetValue(PlatformServices.Detached) is not null, $"{property.Name} returned null");
    }

    [Fact]
    public void Detached_services_report_unsupported()
    {
        var services = PlatformServices.Detached;
        Assert.False(services.Clipboard.IsSupported);
        Assert.False(services.Files.IsSupported);
        Assert.Equal(FilePickerCapabilities.None, services.Files.Capabilities);
        Assert.False(services.Launcher.IsSupported);
        Assert.False(services.Notifications.IsSupported);
        Assert.False(services.Screens.IsSupported);
        Assert.False(services.HotKeys.IsSupported);
        Assert.False(services.Tray.IsSupported);
        Assert.False(services.MenuBar.IsSupported);
        Assert.False(services.Preferences.IsSupported);
        Assert.False(services.SecureStorage.IsSupported);
        Assert.False(services.Share.IsSupported);
        Assert.False(services.Haptics.IsSupported);
        Assert.False(services.Dialogs.IsSupported);
        Assert.Null(services.Backend);
        Assert.Null(services.Settings);
    }

    [Fact]
    public async Task Unsupported_calls_return_unsupported_results_instead_of_throwing()
    {
        var services = PlatformServices.Detached;
        Assert.Equal(PickerStatus.Unsupported, (await services.Files.PickFilesAsync(new FilePickerOptions())).Status);
        Assert.Equal(PickerStatus.Unsupported, (await services.Files.PickSaveFileAsync(new FilePickerOptions())).Status);
        Assert.Equal(PickerStatus.Unsupported, (await services.Files.PickFolderAsync(new FilePickerOptions())).Status);
        Assert.Equal(MessageBoxResult.Unsupported, await services.Dialogs.ShowMessageAsync("hi"));
        Assert.False(await services.Dialogs.ConfirmAsync("delete?"));
        Assert.False(await services.Clipboard.SetTextAsync("x"));
        Assert.False(await services.Launcher.LaunchUriAsync(new Uri("https://example.com")));
        Assert.Null(services.HotKeys.Register(new GlobalHotKeyGesture(PhysicalKey.KeyA, KeyModifiers.Control), () => { }));
        Assert.Equal(NotificationPermission.Unsupported, await services.Notifications.GetPermissionAsync());

        // 首选项退回到进程内存，读写仍然可用
        services.Preferences.SetString("k", "v");
        Assert.Equal("v", services.Preferences.GetString("k"));
    }

    [Fact]
    public void Headless_window_services_resolve_to_the_backend_instances()
    {
        var platform = new HeadlessPlatform();
        var window = platform.CreateWindow(new WindowOptions());
        var services = new PlatformServices(platform, window);

        Assert.Same(platform, services.Backend);
        Assert.Same(window, services.Owner);
        Assert.Same(platform.Clipboard, services.Clipboard);
        Assert.Same(platform.Launcher, services.Launcher);
        Assert.Same(platform.Notifications, services.Notifications);
        Assert.Same(platform.Screens, services.Screens);
        Assert.Same(platform.TrayIcons, services.Tray);
        Assert.True(services.Dialogs.IsSupported);
        Assert.Same(platform.GetService<GlobalHotKeyService>(), services.HotKeys);
        Assert.Same(platform.GetService<PreferencesStore>(), services.Preferences);
        Assert.Same(platform.GetService<SecureStorage>(), services.SecureStorage);
        Assert.Same(platform.GetService<PlatformSettings>(), services.Settings);
        Assert.True(services.Files.IsSupported);
        Assert.Equal("Headless", services.PlatformName);
    }

    [Fact]
    public void Get_reaches_window_features_and_backend_services_through_one_call()
    {
        var platform = new HeadlessPlatform();
        var window = platform.CreateWindow(new WindowOptions());
        var services = new PlatformServices(platform, window);

        // 外观偏好：Win32 / macOS 只在窗口特性上提供，X11 / Wayland 两处都有。统一入口两种都能拿到。
        Assert.NotNull(services.Get<IAppearancePreference>());
        Assert.Same(platform.GetService<IAppActivationService>(), services.Get<IAppActivationService>());
        Assert.Null(services.Get<UnknownService>());
    }

    [Fact]
    public void Services_only_offered_by_the_backend_are_reachable_from_a_window()
    {
        // 回归：macOS 的菜单栏是应用级（只在后端），移动端的通知也只在后端；窗口入口过去返回 null。
        var platform = new PlatformOnlyBackend();
        var window = new BareWindow();
        var services = new PlatformServices(platform, window);

        Assert.Same(platform.MenuBarInstance, services.MenuBar);
        Assert.Same(platform.NotificationsInstance, services.Notifications);
    }

    [Fact]
    public void Window_level_services_win_over_backend_services()
    {
        var platform = new PlatformOnlyBackend();
        var window = new BareWindow { MenuBarFeature = new StubMenuBar() };
        var services = new PlatformServices(platform, window);
        Assert.Same(window.MenuBarFeature, services.MenuBar);
    }

    [Fact]
    public async Task File_picker_results_distinguish_ok_and_cancelled()
    {
        var platform = new HeadlessPlatform();
        var window = platform.CreateWindow(new WindowOptions());
        var files = new PlatformServices(platform, window).Files;
        var storage = (HeadlessStorageProvider)platform.StorageProvider;

        storage.EnqueueOpenFiles(new HeadlessStorageFile("a.txt", "/tmp/a.txt"));
        var ok = await files.PickFilesAsync(new FilePickerOptions());
        Assert.Equal(PickerStatus.Ok, ok.Status);
        Assert.Equal("a.txt", Assert.Single(ok.Value!).Name);

        storage.EnqueueOpenFiles();
        Assert.Equal(PickerStatus.Cancelled, (await files.PickFilesAsync(new FilePickerOptions())).Status);

        storage.EnqueueOpenFolder(null);
        Assert.Equal(PickerStatus.Cancelled, (await files.PickFolderAsync(new FilePickerOptions())).Status);
    }

    [Fact]
    public async Task Window_bound_pickers_and_dialogs_fill_in_the_owner()
    {
        var platform = new HeadlessPlatform();
        var window = platform.CreateWindow(new WindowOptions());
        var other = platform.CreateWindow(new WindowOptions());
        var services = new PlatformServices(platform, window);
        var storage = (HeadlessStorageProvider)platform.StorageProvider;

        await services.Files.OpenFilesAsync(new FilePickerOptions());
        Assert.Same(window, storage.OpenFilesRequests[^1].Owner);

        // 显式指定的 owner 不被覆盖
        await services.Files.SaveFileAsync(new FilePickerOptions { Owner = other });
        Assert.Same(other, storage.SaveFileRequests[^1].Owner);

        platform.Dialogs.Enqueue(MessageBoxResult.Cancel);
        Assert.False(await services.Dialogs.ConfirmAsync("Delete 3 files?", "This cannot be undone.", confirm: "Delete", destructive: true));
        var request = platform.Dialogs.Requests[^1];
        Assert.Same(window, request.Owner);
        Assert.True(request.IsDestructive);
        Assert.Equal("Delete", request.ConfirmText);
        Assert.Equal(MessageBoxButtons.OkCancel, request.Buttons);
    }

    [Fact]
    public async Task Cancellation_token_stops_waiting_for_a_picker()
    {
        var provider = new NeverCompletingStorageProvider();
        using var cts = new CancellationTokenSource();
        var pending = provider.PickFilesAsync(new FilePickerOptions(), cts.Token);
        Assert.False(pending.IsCompleted);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
    }

    [Fact]
    public async Task Picker_exceptions_map_to_unsupported_or_failed()
    {
        Assert.Equal(PickerStatus.Unsupported, (await new ThrowingStorageProvider(new PlatformNotSupportedException()).PickFilesAsync(new FilePickerOptions())).Status);
        var failed = await new ThrowingStorageProvider(new InvalidOperationException("boom")).PickFilesAsync(new FilePickerOptions());
        Assert.Equal(PickerStatus.Failed, failed.Status);
        Assert.Equal("boom", failed.Error!.Message);
    }

    [Fact]
    public async Task Clipboard_custom_formats_round_trip_on_headless()
    {
        var clipboard = new HeadlessClipboard();
        Assert.True(clipboard.SupportedFormats.HasFlag(ClipboardFormats.Custom));
        Assert.True(await clipboard.SetDataAsync("application/x-awaui-node", new byte[] { 1, 2, 3 }, "plain"));
        Assert.Equal(new byte[] { 1, 2, 3 }, await clipboard.GetDataAsync("application/x-awaui-node"));
        Assert.Equal("plain", await clipboard.GetTextAsync());
        Assert.Null(await clipboard.GetDataAsync("application/x-other"));
        await Assert.ThrowsAsync<ArgumentException>(() => clipboard.GetDataAsync("bad format"));
    }

    [Fact]
    public void App_paths_are_created_under_the_app_id()
    {
        var paths = new AppPaths("com.example.paths-test");
        Assert.Equal("com.example.paths-test", paths.AppId);
        Assert.EndsWith("com.example.paths-test", paths.AppData.TrimEnd('/', '\\'));
        Assert.True(System.IO.Directory.Exists(paths.AppData));
        Assert.Contains("com.example.paths-test", paths.Cache);
        Assert.True(System.IO.Directory.Exists(paths.Temp));
        Assert.Equal("a_b", new AppPaths("a/b").AppId);
    }

    [Fact]
    public void Hosts_and_roots_expose_window_bound_services()
    {
        var platform = new HeadlessPlatform();
        var backend = new SoftwareRenderBackend();
        var host = AwApp.CreateHost(platform, new WindowOptions(), backend, new TestTextEngine(), new Div());

        Assert.Same(platform, host.PlatformBackend);
        Assert.Same(host.Window, host.Platform.Owner);
        Assert.Same(host.Platform, host.Root.Platform);
        Assert.Same(((HeadlessWindow)host.Window).MenuBar, host.Platform.MenuBar);
        Assert.Same(((HeadlessWindow)host.Window).MenuBar, host.MenuBar);
        Assert.Same(platform.Clipboard, host.Root.Platform.Clipboard);
    }

    sealed class UnknownService;

    sealed class StubMenuBar : NativeMenuBar
    {
        public override NativeMenu? Menu { get; set; }
    }

    sealed class StubNotifications : NotificationService
    {
        public override Task<string?> ShowAsync(NotificationRequest request, CancellationToken cancellationToken = default) => Task.FromResult<string?>("1");
    }

    sealed class PlatformOnlyBackend : PlatformBackend
    {
        public readonly StubMenuBar MenuBarInstance = new();
        public readonly StubNotifications NotificationsInstance = new();
        public override string Name => "Stub";
        public override IDispatcher Dispatcher => throw new NotSupportedException();
        public override WindowImpl CreateWindow(WindowOptions options) => new BareWindow();
        public override void Run() { }
        public override void Exit() { }
        public override T? GetService<T>() where T : class =>
            MenuBarInstance as T ?? NotificationsInstance as T;
    }

    sealed class BareWindow : WindowImpl
    {
        public NativeMenuBar? MenuBarFeature;
        public override T? GetFeature<T>() where T : class => MenuBarFeature as T ?? base.GetFeature<T>();
        public override AwAUI.Graphics.NativeSurface Surface => null!;
        public override Size ClientSize => new(100, 100);
        public override double RenderScale => 1;
        public override void Show() { }
        public override void Close() { }
        public override void SetTitle(string title) { }
        public override void RequestFrame() { }
    }

    sealed class NeverCompletingStorageProvider : StorageProvider
    {
        public override Task<IReadOnlyList<StorageFile>> OpenFilesAsync(FilePickerOptions options) => new TaskCompletionSource<IReadOnlyList<StorageFile>>().Task;
        public override Task<StorageFile?> SaveFileAsync(FilePickerOptions options) => new TaskCompletionSource<StorageFile?>().Task;
        public override Task<StorageFolder?> OpenFolderAsync(FilePickerOptions options) => new TaskCompletionSource<StorageFolder?>().Task;
    }

    sealed class ThrowingStorageProvider(Exception error) : StorageProvider
    {
        public override Task<IReadOnlyList<StorageFile>> OpenFilesAsync(FilePickerOptions options) => throw error;
        public override Task<StorageFile?> SaveFileAsync(FilePickerOptions options) => throw error;
        public override Task<StorageFolder?> OpenFolderAsync(FilePickerOptions options) => throw error;
    }
}
