using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Headless;
using AwAUI.MacOS;
using AwAUI.Platform;
using AwAUI.Win32;

namespace AwAUI.Platform.UnitTests;

/// <summary>
/// 桌面系统服务（design/59，D94–D97）：外部激活解析、单实例互斥与参数转发、全局快捷键映射、
/// 首选项与安全存储的跨平台参考实现。
/// </summary>
public class DesktopOsServicesTests
{
    // ------------------------------------------------------------ 激活（D94）

    [Fact]
    public void Activation_parses_custom_scheme_uri_and_skips_switches()
    {
        var args = DesktopAppActivationService.ParseArguments(["--verbose", "awacode://auth/callback?code=42"]);

        Assert.NotNull(args);
        Assert.Equal(AppActivationKind.Uri, args!.Kind);
        Assert.Equal("awacode", args.Uri!.Scheme);
        Assert.Equal("?code=42", args.Uri.Query);
    }

    [Fact]
    public void Activation_parses_existing_files_and_file_uris_as_file_activation()
    {
        string dir = Directory.CreateTempSubdirectory("awaui-act-").FullName;
        try
        {
            string a = Path.Combine(dir, "a.txt");
            string b = Path.Combine(dir, "b.txt");
            File.WriteAllText(a, "a");
            File.WriteAllText(b, "b");

            var args = DesktopAppActivationService.ParseArguments([a, new Uri(b).AbsoluteUri, "-x"]);

            Assert.NotNull(args);
            Assert.Equal(AppActivationKind.File, args!.Kind);
            Assert.Equal([a, b], args.Files.Select(f => f.Path));
            Assert.Equal("a.txt", args.Files[0].Name);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Activation_returns_null_for_plain_arguments()
    {
        Assert.Null(DesktopAppActivationService.ParseArguments(["--flag", "relative-word-that-does-not-exist"]));
        Assert.Null(DesktopAppActivationService.ParseArguments([]));
    }

    [Fact]
    public void Activation_before_subscription_becomes_initial_activation_and_later_ones_raise_event()
    {
        var service = new DesktopAppActivationService();
        service.NotifyUri(new Uri("myapp://first"));
        Assert.Equal("myapp://first", service.InitialActivation!.Uri!.OriginalString);

        var received = new List<AppActivationArgs>();
        service.Activated += received.Add;
        service.NotifyUri(new Uri("myapp://second"));

        Assert.Single(received);
        Assert.Equal("myapp://second", received[0].Uri!.OriginalString);
        Assert.Equal("myapp://first", service.InitialActivation!.Uri!.OriginalString);
    }

    [Fact]
    public void Activation_from_another_thread_is_posted_to_the_attached_dispatcher()
    {
        var platform = new HeadlessPlatform();
        var service = platform.Activation;
        int raisedOnThread = -1;
        service.Activated += _ => raisedOnThread = Environment.CurrentManagedThreadId;

        // 用独立线程而不是 await Task.Run：异步测试在 await 期间会把当前线程还给线程池，
        // 工作项可能恰好在 dispatcher 所在的线程上执行，事件就被同步触发了
        var ipc = new Thread(() => service.NotifyUri(new Uri("myapp://from-ipc")));
        ipc.Start();
        ipc.Join();
        Assert.Equal(-1, raisedOnThread); // 还在调度队列里

        platform.RunFrame();
        Assert.Equal(Environment.CurrentManagedThreadId, raisedOnThread);
    }

    [Fact]
    public void SetInitialArguments_does_not_overwrite_an_existing_initial_activation()
    {
        var service = new DesktopAppActivationService(initialArguments: ["myapp://a"]);
        Assert.True(service.SetInitialArguments(["myapp://b"]));
        Assert.Equal("myapp://a", service.InitialActivation!.Uri!.OriginalString);
        Assert.False(service.SetInitialArguments(["--nothing"]));
    }

    [Fact]
    public void Headless_platform_exposes_desktop_services_through_GetService()
    {
        var platform = new HeadlessPlatform();
        Assert.Same(platform.Activation, platform.GetService<IAppActivationService>());
        Assert.Same(platform.Preferences, platform.GetService<PreferencesStore>());
        Assert.Same(platform.SecureStorage, platform.GetService<SecureStorage>());
        Assert.Same(platform.GlobalHotKeys, platform.GetService<GlobalHotKeyService>());
    }

    // ------------------------------------------------------------ 单实例（D94）

    [Fact]
    public void SingleInstance_frame_round_trips_unicode_and_empty_arguments()
    {
        using var stream = new MemoryStream();
        SingleInstanceGuard.WriteArguments(stream, ["myapp://打开?x=1", "", "/tmp/文件 名.txt"]);
        stream.Position = 0;

        Assert.Equal(["myapp://打开?x=1", "", "/tmp/文件 名.txt"], SingleInstanceGuard.ReadArguments(stream));
    }

    [Fact]
    public void SingleInstance_rejects_truncated_or_hostile_frames()
    {
        Assert.Empty(SingleInstanceGuard.ReadArguments(new MemoryStream([0xFF, 0xFF, 0xFF, 0x7F]))); // 巨大计数
        Assert.Empty(SingleInstanceGuard.ReadArguments(new MemoryStream([1, 0]))); // 截断的长度前缀

        using var partial = new MemoryStream();
        SingleInstanceGuard.WriteArguments(partial, ["ok", "second"]);
        var bytes = partial.ToArray()[..^3];
        Assert.Equal(["ok"], SingleInstanceGuard.ReadArguments(new MemoryStream(bytes)));
    }

    [Fact]
    public void SingleInstance_secondary_forwards_arguments_to_primary()
    {
        string appId = "awaui.tests.single-instance." + Guid.NewGuid().ToString("N");
        using var received = new BlockingCollectionLite<SingleInstanceActivation>();

        using var primary = SingleInstanceGuard.TryAcquire(appId, onSecondaryInstance: received.Add);
        Assert.True(primary.IsPrimaryInstance);

        using var secondary = SingleInstanceGuard.TryAcquire(appId, ["myapp://forwarded", "--flag"]);
        Assert.False(secondary.IsPrimaryInstance);
        Assert.True(secondary.ForwardedToPrimary);

        var activation = received.Take(TimeSpan.FromSeconds(5));
        Assert.Equal(["myapp://forwarded", "--flag"], activation.Arguments);
    }

    [Fact]
    public void SingleInstance_lock_is_released_on_dispose()
    {
        string appId = "awaui.tests.single-instance." + Guid.NewGuid().ToString("N");
        using (var first = SingleInstanceGuard.TryAcquire(appId))
            Assert.True(first.IsPrimaryInstance);

        using var second = SingleInstanceGuard.TryAcquire(appId);
        Assert.True(second.IsPrimaryInstance);
    }

    [Fact]
    public void SingleInstance_channel_key_is_stable_and_app_specific()
    {
        Assert.Equal(SingleInstanceGuard.ComputeChannelKey("com.example.a"), SingleInstanceGuard.ComputeChannelKey("com.example.a"));
        Assert.NotEqual(SingleInstanceGuard.ComputeChannelKey("com.example.a"), SingleInstanceGuard.ComputeChannelKey("com.example.b"));
        Assert.Equal(24, SingleInstanceGuard.ComputeChannelKey("x").Length);
    }

    // ------------------------------------------------------------ 全局快捷键（D95）

    [Fact]
    public void Win32_hotkey_mapping_covers_letters_digits_function_keys_and_modifiers()
    {
        Assert.Equal((uint)'A', Win32HotKeyLogic.MapVirtualKey(PhysicalKey.KeyA));
        Assert.Equal((uint)'7', Win32HotKeyLogic.MapVirtualKey(PhysicalKey.Digit7));
        Assert.Equal(0x70u, Win32HotKeyLogic.MapVirtualKey(PhysicalKey.F1));
        Assert.Equal(0x87u, Win32HotKeyLogic.MapVirtualKey(PhysicalKey.F24));
        Assert.Equal(0x20u, Win32HotKeyLogic.MapVirtualKey(PhysicalKey.Space));
        Assert.Equal(0u, Win32HotKeyLogic.MapVirtualKey(PhysicalKey.Unknown));

        uint mods = Win32HotKeyLogic.MapModifiers(KeyModifiers.Control | KeyModifiers.Shift | KeyModifiers.Meta);
        Assert.Equal(Win32HotKeyLogic.ModControl | Win32HotKeyLogic.ModShift | Win32HotKeyLogic.ModWin | Win32HotKeyLogic.ModNoRepeat, mods);
    }

    [Fact]
    public void Mac_hotkey_mapping_uses_ansi_virtual_key_codes_and_carbon_modifiers()
    {
        Assert.True(MacHotKeyLogic.TryMapKeyCode(PhysicalKey.KeyA, out uint a));
        Assert.Equal(0x00u, a);
        Assert.True(MacHotKeyLogic.TryMapKeyCode(PhysicalKey.Space, out uint space));
        Assert.Equal(0x31u, space);
        Assert.False(MacHotKeyLogic.TryMapKeyCode(PhysicalKey.Unknown, out _));

        Assert.Equal(MacHotKeyLogic.CmdKey | MacHotKeyLogic.OptionKey, MacHotKeyLogic.MapModifiers(KeyModifiers.Meta | KeyModifiers.Alt));
    }

    [Fact]
    public void Headless_hotkeys_trigger_reject_conflicts_and_unregister()
    {
        var service = new HeadlessGlobalHotKeyService();
        var gesture = new GlobalHotKeyGesture(PhysicalKey.Space, KeyModifiers.Alt);
        int hits = 0;

        var registration = service.Register(gesture, () => hits++);
        Assert.NotNull(registration);
        Assert.Null(service.Register(gesture, () => { })); // 同一组合重复注册

        service.ReservedGestures.Add(new GlobalHotKeyGesture(PhysicalKey.KeyK, KeyModifiers.Control));
        Assert.Null(service.Register(new GlobalHotKeyGesture(PhysicalKey.KeyK, KeyModifiers.Control), () => { }));

        Assert.True(service.Trigger(gesture));
        registration!.Dispose();
        Assert.True(registration.IsDisposed);
        Assert.False(service.Trigger(gesture));
        Assert.Equal(1, hits);
    }

    [Fact]
    public void Hotkey_gesture_formats_modifiers()
    {
        Assert.Equal("Control+Shift+KeyA", new GlobalHotKeyGesture(PhysicalKey.KeyA, KeyModifiers.Shift | KeyModifiers.Control).ToString());
        Assert.Equal("F5", new GlobalHotKeyGesture(PhysicalKey.F5, KeyModifiers.None).ToString());
    }

    // ------------------------------------------------------------ 安全存储（D96）

    [Fact]
    public void Win32_credentials_are_chunked_above_the_blob_limit()
    {
        Assert.Equal(1, Win32SecureStorageLogic.ChunkCount(0));
        Assert.Equal(1, Win32SecureStorageLogic.ChunkCount(Win32SecureStorageLogic.MaxBlobBytes));
        Assert.Equal(2, Win32SecureStorageLogic.ChunkCount(Win32SecureStorageLogic.MaxBlobBytes + 1));
        Assert.Throws<ArgumentException>(() => Win32SecureStorageLogic.ChunkCount(Win32SecureStorageLogic.MaxBlobBytes * Win32SecureStorageLogic.MaxChunks + 1));

        int length = Win32SecureStorageLogic.MaxBlobBytes * 2 + 10;
        Assert.Equal((0, Win32SecureStorageLogic.MaxBlobBytes), Win32SecureStorageLogic.ChunkRange(length, 0));
        Assert.Equal((Win32SecureStorageLogic.MaxBlobBytes * 2, 10), Win32SecureStorageLogic.ChunkRange(length, 2));

        Assert.Equal("AwAUI:app:token", Win32SecureStorageLogic.ChunkTarget("AwAUI:app:token", 0));
        Assert.NotEqual("AwAUI:app:token", Win32SecureStorageLogic.ChunkTarget("AwAUI:app:token", 1));
        Assert.Equal(3, Win32SecureStorageLogic.ParseChunkComment(Win32SecureStorageLogic.FormatChunkComment(3)));
        Assert.Equal(1, Win32SecureStorageLogic.ParseChunkComment(null));
        Assert.Equal(1, Win32SecureStorageLogic.ParseChunkComment("user comment"));
        Assert.Equal(1, Win32SecureStorageLogic.ParseChunkComment("awaui-chunks:9999"));
    }

    [Fact]
    public async Task Memory_secure_storage_round_trips()
    {
        var storage = new MemorySecureStorage();
        await storage.SetAsync("token", "secret");
        Assert.Equal("secret", await storage.GetAsync("token"));
        Assert.True(await storage.RemoveAsync("token"));
        Assert.False(await storage.RemoveAsync("token"));
        Assert.Null(await storage.GetAsync("token"));
        await Assert.ThrowsAsync<ArgumentException>(() => storage.GetAsync(""));
    }

    [Fact]
    public async Task File_secure_storage_persists_and_is_user_only_on_unix()
    {
        string dir = Directory.CreateTempSubdirectory("awaui-sec-").FullName;
        try
        {
            string path = Path.Combine(dir, "nested", "secrets.json");
            var storage = new UserIsolatedFileSecureStorage(path);
            await storage.SetAsync("api", "k-123");
            await storage.SetAsync("refresh", new string('x', 10_000));

            var reloaded = new UserIsolatedFileSecureStorage(path);
            Assert.Equal("k-123", await reloaded.GetAsync("api"));
            Assert.Equal(10_000, (await reloaded.GetAsync("refresh"))!.Length);
            Assert.False(File.Exists(path + ".tmp"));

            if (!OperatingSystem.IsWindows())
            {
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                    File.GetUnixFileMode(Path.GetDirectoryName(path)!));
            }

            await reloaded.ClearAsync();
            Assert.False(File.Exists(path));
            Assert.Null(await new UserIsolatedFileSecureStorage(path).GetAsync("api"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // ------------------------------------------------------------ 首选项（D97）

    [Fact]
    public void Json_preferences_round_trip_typed_values_atomically()
    {
        string dir = Directory.CreateTempSubdirectory("awaui-pref-").FullName;
        try
        {
            string path = Path.Combine(dir, "prefs", "preferences.json");
            var store = new JsonFilePreferencesStore(path);
            var changes = new List<string?>();
            store.Changed += changes.Add;

            store.SetString("theme", "dark");
            store.SetInt("fontSize", 14);
            store.SetLong("lastOpened", long.MaxValue);
            store.SetDouble("zoom", 1.25);
            store.SetBool("sidebar", true);

            var reloaded = new JsonFilePreferencesStore(path);
            Assert.Equal("dark", reloaded.GetString("theme"));
            Assert.Equal(14, reloaded.GetInt("fontSize"));
            Assert.Equal(long.MaxValue, reloaded.GetLong("lastOpened"));
            Assert.Equal(1.25, reloaded.GetDouble("zoom"));
            Assert.True(reloaded.GetBool("sidebar"));
            Assert.Equal(7, reloaded.GetInt("missing", 7));
            Assert.Equal(3, reloaded.GetInt("theme", 3)); // 类型不符回退默认值
            Assert.False(File.Exists(path + ".tmp"));
            Assert.Equal(["theme", "fontSize", "lastOpened", "zoom", "sidebar"], changes);

            Assert.True(reloaded.Remove("theme"));
            reloaded.Clear();
            Assert.False(new JsonFilePreferencesStore(path).ContainsKey("zoom"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Json_preferences_tolerate_a_corrupt_file()
    {
        string path = Path.Combine(Path.GetTempPath(), "awaui-pref-corrupt-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(path, "{ not json", Encoding.UTF8);
            var store = new JsonFilePreferencesStore(path);
            Assert.Null(store.GetString("anything"));
            store.SetString("k", "v");
            Assert.Equal("v", new JsonFilePreferencesStore(path).GetString("k"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Default_preferences_path_is_per_app_and_sanitized()
    {
        string path = JsonFilePreferencesStore.GetDefaultPath("com.example/../evil app");
        Assert.EndsWith(Path.Combine("com.example_.._evil_app", "preferences.json"), path);
        Assert.Throws<ArgumentException>(() => JsonFilePreferencesStore.GetDefaultPath(" "));
    }

    sealed class StringOnlyStore : PreferencesStore
    {
        readonly Dictionary<string, string> _values = new();
        public override bool ContainsKey(string key) => _values.ContainsKey(key);
        public override string? GetString(string key, string? defaultValue = null) => _values.TryGetValue(key, out var v) ? v : defaultValue;
        public override void SetString(string key, string value) => _values[key] = value;
        public override bool Remove(string key) => _values.Remove(key);
        public override void Clear() => _values.Clear();
    }

    [Fact]
    public void Custom_store_only_needs_string_primitives()
    {
        var store = new StringOnlyStore();
        store.SetDouble("d", 0.1);
        store.SetBool("b", true);
        Assert.Equal(0.1, store.GetDouble("d"));
        Assert.True(store.GetBool("b"));
    }

    [Fact]
    public void Window_bounds_round_trip_and_never_restore_minimized()
    {
        var store = new MemoryPreferencesStore();
        WindowBoundsPersistence.Save(store, "main", new WindowBoundsSnapshot(new Point(10, 20), new Size(800, 600), WindowState.Minimized));

        Assert.True(WindowBoundsPersistence.TryLoad(store, "main", out var snapshot));
        Assert.Equal(new Point(10, 20), snapshot.Position);
        Assert.Equal(new Size(800, 600), snapshot.Size);
        Assert.Equal(WindowState.Normal, snapshot.State);
        Assert.False(WindowBoundsPersistence.TryLoad(store, "other", out _));
    }

    [Fact]
    public void Window_bounds_are_clamped_back_onto_a_remaining_screen()
    {
        var primary = new Screen("primary", new Rect(0, 0, 1920, 1080), new Rect(0, 0, 1920, 1040), 1, isPrimary: true);
        var screens = new FixedScreens(primary);

        // 原来在已拔掉的副屏上（x = 2500）
        var restored = WindowBoundsPersistence.ClampToScreens(
            new WindowBoundsSnapshot(new Point(2500, 100), new Size(800, 600), WindowState.Normal), screens);
        Assert.Equal(new Point(1120, 100), restored.Position);

        // 比工作区还大：缩到工作区内
        var huge = WindowBoundsPersistence.ClampToScreens(
            new WindowBoundsSnapshot(new Point(-50, -50), new Size(4000, 3000), WindowState.Maximized), screens);
        Assert.Equal(new Rect(0, 0, 1920, 1040), new Rect(huge.Position.X, huge.Position.Y, huge.Size.Width, huge.Size.Height));
        Assert.Equal(WindowState.Maximized, huge.State);
    }

    // ------------------------------------------------------------ 开机自启（#215）

    [Fact]
    public async Task Headless_auto_start_records_state_and_options_through_PlatformServices()
    {
        var platform = new HeadlessPlatform();
        var services = new PlatformServices(platform);
        Assert.Same(platform.AutoStart, services.AutoStart);
        Assert.Same(platform.AutoStart, services.Get<AutoStartService>());
        Assert.True(services.AutoStart.IsSupported);
        Assert.False(await services.AutoStart.IsEnabledAsync());

        var opts = new AutoStartOptions { DisplayName = "My Tray App", Arguments = ["--minimized", "--tray"] };
        Assert.True(await services.AutoStart.SetEnabledAsync(true, opts));
        Assert.True(await services.AutoStart.IsEnabledAsync());
        Assert.Equal("My Tray App", platform.AutoStart.LastOptions?.DisplayName);
        Assert.Equal(["--minimized", "--tray"], platform.AutoStart.LastOptions?.Arguments);

        Assert.True(await services.AutoStart.SetEnabledAsync(false));
        Assert.False(await services.AutoStart.IsEnabledAsync());
        Assert.Null(platform.AutoStart.LastOptions);
    }

    [Fact]
    public void Desktop_auto_start_formats_windows_macos_and_linux_entries_safely()
    {
        Assert.Equal("com.example.my_app", DesktopAutoStartService.SanitizeEntryName("com.example.my/app"));

        string winCmd = DesktopAutoStartService.FormatWindowsCommandLine(
            @"C:\Program Files\My App\app.exe",
            ["--minimized", "--title", "hello \"world\"", @"C:\data\"]);
        Assert.Equal("\"C:\\Program Files\\My App\\app.exe\" --minimized --title \"hello \\\"world\\\"\" C:\\data\\", winCmd);

        string plist = DesktopAutoStartService.BuildMacLaunchAgentPlist(
            "com.example.app",
            "/Applications/My & App.app/Contents/MacOS/MyApp",
            ["--tray"]);
        Assert.Contains("<string>com.example.app</string>", plist);
        Assert.Contains("<string>/Applications/My &amp; App.app/Contents/MacOS/MyApp</string>", plist);
        Assert.Contains("<string>--tray</string>", plist);
        Assert.Contains("<key>RunAtLoad</key>\n  <true/>", plist);

        string desktop = DesktopAutoStartService.BuildLinuxDesktopEntry(
            "My App",
            "/opt/My App/my-app",
            ["--minimized", "100%"]);
        Assert.Contains("Name=My App\n", desktop);
        Assert.Contains("Exec=\"/opt/My App/my-app\" --minimized 100%%\n", desktop);
        Assert.Contains("X-GNOME-Autostart-enabled=true\n", desktop);
    }

    [Fact]
    public async Task Desktop_auto_start_roundtrips_macos_plist_and_linux_desktop_files()
    {
        string tempDir = Directory.CreateTempSubdirectory("awaui-autostart-").FullName;
        try
        {
            var mac = new DesktopAutoStartService("com.example.demo", DesktopAutoStartService.AutoStartBackendKind.MacOS, tempDir);
            Assert.True(mac.IsSupported);
            Assert.False(await mac.IsEnabledAsync());
            Assert.True(await mac.SetEnabledAsync(true, new AutoStartOptions { ExecutablePath = "/usr/local/bin/demo", Arguments = ["--tray"] }));
            Assert.True(await mac.IsEnabledAsync());
            string plistPath = DesktopAutoStartService.GetMacPlistPath("com.example.demo", tempDir);
            Assert.True(File.Exists(plistPath));
            Assert.Contains("<string>--tray</string>", File.ReadAllText(plistPath));
            Assert.True(await mac.SetEnabledAsync(false));
            Assert.False(await mac.IsEnabledAsync());
            Assert.False(File.Exists(plistPath));

            var linux = new DesktopAutoStartService("com.example.demo", DesktopAutoStartService.AutoStartBackendKind.Linux, tempDir);
            Assert.True(linux.IsSupported);
            Assert.False(await linux.IsEnabledAsync());
            Assert.True(await linux.SetEnabledAsync(true, new AutoStartOptions { DisplayName = "Demo", ExecutablePath = "/usr/bin/demo", Arguments = ["--minimized"] }));
            Assert.True(await linux.IsEnabledAsync());
            string desktopPath = DesktopAutoStartService.GetLinuxDesktopFilePath("com.example.demo", tempDir);
            Assert.True(File.Exists(desktopPath));
            Assert.Contains("Exec=/usr/bin/demo --minimized", File.ReadAllText(desktopPath));
            Assert.True(await linux.SetEnabledAsync(false));
            Assert.False(await linux.IsEnabledAsync());
            Assert.False(File.Exists(desktopPath));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    sealed class FixedScreens(params Screen[] screens) : Screens
    {
        public override IReadOnlyList<Screen> All { get; } = screens;
        public override Screen Primary => screens[0];
    }

    /// <summary>最小的线程安全收件箱（避免为测试引入 System.Collections.Concurrent 的阻塞集合语义差异）。</summary>
    sealed class BlockingCollectionLite<T> : IDisposable
    {
        readonly Queue<T> _items = new();
        readonly SemaphoreSlim _signal = new(0);

        public void Add(T item)
        {
            lock (_items) _items.Enqueue(item);
            _signal.Release();
        }

        public T Take(TimeSpan timeout)
        {
            Assert.True(_signal.Wait(timeout), "Timed out waiting for the forwarded activation.");
            lock (_items) return _items.Dequeue();
        }

        public void Dispose() => _signal.Dispose();
    }
}
