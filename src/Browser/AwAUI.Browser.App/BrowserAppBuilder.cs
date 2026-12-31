using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
#if !NETWASM && !AWAUI_NETWASM
using System.Runtime.InteropServices.JavaScript;
#endif
using System.Threading.Tasks;
using AwAUI.Browser.Interop;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Rhi.WebGL;
using AwAUI.Text;
using AwAUI.UI;

namespace AwAUI.Browser;

/// <summary>
/// 浏览器（WebAssembly）应用构建器：把应用挂到页面里的 <c>&lt;canvas&gt;</c> 上。
/// <code>
/// public static Task&lt;int&gt; Main(string[] args) => BrowserAppBuilder.Create().RunAsync&lt;MainPage&gt;(args);
/// </code>
/// <para>
/// 默认值：画布 id 为 <c>app</c>；WebGL2 渲染（不可用时回退软件渲染；<c>--software</c> 参数或页面查询参数
/// <c>?renderer=software</c> 强制软件渲染）；内置 Noto Sans 作为所有通用字体族；Fluent 主题（没有其他主题接管时）。
/// 样式表、字体、<c>ConfigureHost</c> 等配置与桌面 <c>AwAppBuilder</c> 相同（见 <see cref="AppBuilder{TSelf}"/>）。
/// </para>
/// <para>
/// <c>RunAsync</c> 挂载完成后立即返回 0，应用随页面一直运行：浏览器的消息循环由 <c>requestAnimationFrame</c> 驱动，
/// 构建器在内部持有运行会话，<c>Main</c> 不需要保存任何对象。
/// </para>
/// </summary>
public sealed class BrowserAppBuilder : AppBuilder<BrowserAppBuilder>
{
    const string FontResourceName = "AwAUI.Browser.App.NotoSans-Regular.ttf";
    const string DefaultFontFamily = "Noto Sans";
    static readonly string[] s_genericFamilies = ["sans-serif", "system-ui", "ui-sans-serif", "serif", "monospace", "ui-monospace", "-apple-system", "BlinkMacSystemFont"];

    // 运行中的会话：浏览器的 Main 在挂载后就返回，这里让会话与渲染器保持可达
    static readonly List<IDisposable> s_sessions = new();

    string _canvasId = "app";
    bool _forceSoftware;
    readonly List<(string Url, bool Preload)> _fallbackFonts = new();
    readonly List<byte[]> _preloadedFonts = new();
    FallbackFontLoader? _fallbackLoader;

    BrowserAppBuilder()
    {
    }

    /// <summary>创建构建器。所有装配项都有默认值，见类型说明。</summary>
    public static BrowserAppBuilder Create() => new();

    /// <summary>挂载到指定 id 的 <c>&lt;canvas&gt;</c>（默认 <c>app</c>）。</summary>
    public BrowserAppBuilder UseCanvas(string canvasId)
    {
        ThrowIfDisposed();
        if (string.IsNullOrWhiteSpace(canvasId)) throw new ArgumentException("Canvas id must not be empty.", nameof(canvasId));
        _canvasId = canvasId;
        return this;
    }

    /// <summary>
    /// 强制软件渲染（2D canvas 呈现）。只想临时切换时不需要改代码：<c>--software</c> 参数或 <c>?renderer=software</c> 查询参数即可。
    /// </summary>
    public BrowserAppBuilder UseSoftwareRenderer()
    {
        ThrowIfDisposed();
        _forceSoftware = true;
        return this;
    }

    /// <summary>
    /// 添加一个回退字体（相对页面的 URL，例如放在 <c>wwwroot/fonts/</c> 下的中日韩字体）。内置的 Noto Sans 只覆盖拉丁、希腊与西里尔文字，
    /// 其他文字缺字时由回退字体显示。
    /// <para>
    /// 默认按需加载：第一次遇到内置字体没有的字符时才下载，下载完成后重新排版已显示的文字（之前短暂显示为方块）。
    /// 界面主要使用这种文字时传 <paramref name="preload"/> = true，在挂载前下载，首帧就能正确显示。
    /// 下载失败只写入控制台错误，不影响应用运行。
    /// </para>
    /// </summary>
    public BrowserAppBuilder UseFallbackFont(string url, bool preload = false)
    {
        ThrowIfDisposed();
        if (string.IsNullOrWhiteSpace(url)) throw new ArgumentException("Font URL must not be empty.", nameof(url));
        _fallbackFonts.Add((url, preload));
        return this;
    }

    /// <summary>
    /// 最简入口：<typeparamref name="TRoot"/> 作为整个画布的主视图。<paramref name="configureWindow"/> 只在桌面端有意义，
    /// 这里保留同名参数以便与桌面入口写法一致。
    /// </summary>
    public Task<int> RunAsync<TRoot>(string[]? args = null, Action<WindowOptions>? configureWindow = null) where TRoot : Node, new()
    {
        ThrowIfDisposed();
        return RunApplicationAsync(CreateRootApplication<TRoot>(configureWindow), args ?? Array.Empty<string>());
    }

    /// <summary>启动 <typeparamref name="TApp"/>；应用重写 <see cref="Application.CreateMainView"/> 或在初始化时设置主视图。</summary>
    public Task<int> RunAsync<TApp>(params string[] args) where TApp : Application, new()
    {
        ThrowIfDisposed();
        return RunApplicationAsync(new TApp(), args);
    }

    /// <summary>启动一个已经构造好的应用实例。挂载完成后返回 0。</summary>
    public async Task<int> RunApplicationAsync(Application application, params string[] args)
    {
        ThrowIfDisposed();
        if (application is null) throw new ArgumentNullException(nameof(application));
        args ??= Array.Empty<string>();
        // 页面地址带 ?devtools 时与桌面的 --devtools 启动参数等价（DevTools 面板挂载后立即打开）
        if (Array.IndexOf(args, AppLaunchOptions.DevToolsArgument) < 0 && AppLaunchOptions.DevToolsRequestedByQuery(GetLocationSearch()))
            args = [.. args, AppLaunchOptions.DevToolsArgument];

        var platform = await BrowserPlatform.CreateAsync().ConfigureAwait(true);
        RunPlatformConfiguration(platform);

        foreach (var (url, preload) in _fallbackFonts)
            if (preload && await FallbackFontLoader.TryDownloadAsync(url).ConfigureAwait(true) is { } bytes)
                _preloadedFonts.Add(bytes);
        var lazyUrls = _fallbackFonts.Where(f => !f.Preload).Select(f => f.Url).ToArray();
        if (lazyUrls.Length > 0)
        {
            var loader = new FallbackFontLoader(lazyUrls, platform);
            _fallbackLoader = loader;
            ConfigureHost(loader.AddHost);
        }

        bool useWebGL = Renderer is null && !SoftwareRequested(args);
        var window = platform.AttachCanvas(_canvasId, new BrowserWindowOptions { WebGL = useWebGL });
        RenderBackend? owned = null;
        var renderer = Renderer;
        if (renderer is null)
        {
            renderer = useWebGL
                ? await WebGLRenderer.CreateAsync(window.Handle, preferGpu: true).ConfigureAwait(true)
                : new SoftwareRenderBackend();
            owned = renderer;
        }

        try
        {
            var session = AttachSingleView(application, window, platform, renderer, args);
            lock (s_sessions) s_sessions.Add(new Session(session, owned));
        }
        catch
        {
            owned?.Dispose();
            throw;
        }
        finally
        {
            Dispose();
        }
        return 0;
    }

    bool SoftwareRequested(string[] args)
    {
        if (_forceSoftware || Array.IndexOf(args, AppLaunchOptions.SoftwareRendererArgument) >= 0) return true;
        string search = GetLocationSearch();
        return search.IndexOf("renderer=software", StringComparison.OrdinalIgnoreCase) >= 0
            || search.IndexOf("renderer=canvas", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    /// <summary>
    /// 停止并释放通过 <see cref="BrowserAppBuilder"/> 启动的全部运行会话（供页面卸载或 NetWasm <c>pagehide</c> 清理资源）。
    /// </summary>
    public static void StopAll()
    {
        IDisposable[] sessions;
        lock (s_sessions)
        {
            if (s_sessions.Count == 0) return;
            sessions = s_sessions.ToArray();
            s_sessions.Clear();
        }
        foreach (var session in sessions)
        {
            try { session.Dispose(); } catch (Exception) { }
        }
    }

    /// <summary>当前浏览器页面的查询字符串（<c>location.search</c>，如 <c>?dark=1</c>）；非浏览器或不可用时返回空串。</summary>
    public static string LocationSearch => GetLocationSearch();

    static string GetLocationSearch()
    {
        if (!OperatingSystem.IsBrowser()) return "";
        try
        {
#if NETWASM || AWAUI_NETWASM
            return BrowserInterop.GetLocationSearch() ?? "";
#else
            using var location = JSHost.GlobalThis.GetPropertyAsJSObject("location");
            return location?.GetPropertyAsString("search") ?? "";
#endif
        }
        catch (Exception)
        {
            return "";
        }
    }

    /// <summary>内置 Noto Sans，并把所有通用字体族映射到它（WebAssembly 无法枚举系统字体）。</summary>
    protected override FontCollection CreateFontCollection(PlatformBackend? platform)
    {
        var fonts = new FontCollection();
        using var stream = typeof(BrowserAppBuilder).Assembly.GetManifestResourceStream(FontResourceName)
            ?? throw new InvalidOperationException("Missing embedded font resource: " + FontResourceName);
        byte[] bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        fonts.Register(bytes);
        foreach (string family in s_genericFamilies)
            fonts.SetGenericFamily(family, DefaultFontFamily);
        foreach (byte[] preloaded in _preloadedFonts)
            fonts.Register(preloaded);
        _fallbackLoader?.Watch(fonts);
        return fonts;
    }

    /// <summary>按需回退字体：第一次缺字时下载全部 URL，注册后让已挂载的宿主重新排版文字。</summary>
    sealed class FallbackFontLoader(string[] urls, PlatformBackend platform)
    {
        readonly List<UIHost> _hosts = new();
        FontCollection? _fonts;
        bool _started;

        public void AddHost(UIHost host) => _hosts.Add(host);

        public void Watch(FontCollection fonts)
        {
            _fonts = fonts;
            fonts.MissingGlyphs += OnMissingGlyphs;
        }

        void OnMissingGlyphs(object? sender, MissingGlyphEventArgs e)
        {
            if (_started) return;
            _started = true;
            _fonts!.MissingGlyphs -= OnMissingGlyphs;
            _ = LoadAsync();
        }

        async Task LoadAsync()
        {
            var loaded = new List<byte[]>();
            foreach (string url in urls)
                if (await TryDownloadAsync(url).ConfigureAwait(false) is { } bytes)
                    loaded.Add(bytes);
            if (loaded.Count == 0) return;
            platform.Dispatcher.Post(() =>
            {
                foreach (byte[] bytes in loaded) _fonts!.Register(bytes);
                foreach (UIHost host in _hosts)
                {
                    host.Pipeline.InvalidateTextLayout();
                    host.RequestFrame();
                }
            });
        }

        public static async Task<byte[]?> TryDownloadAsync(string url)
        {
            try
            {
                using var http = new HttpClient();
                return await http.GetByteArrayAsync(ResolveUrl(url)).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or UriFormatException or InvalidOperationException)
            {
                Console.Error.WriteLine($"AwAUI: failed to load fallback font '{url}': {ex.Message}");
                return null;
            }
        }

        static Uri ResolveUrl(string url)
        {
            // 只把 http(s) 当作绝对地址：Unix 上 "/fonts/a.ttf" 也能解析成 file:// 绝对 URI
            if (Uri.TryCreate(url, UriKind.Absolute, out var absolute) && (absolute.Scheme == Uri.UriSchemeHttp || absolute.Scheme == Uri.UriSchemeHttps))
                return absolute;
#if NETWASM || AWAUI_NETWASM
            string href = BrowserInterop.GetLocationHref();
            if (string.IsNullOrEmpty(href)) throw new InvalidOperationException("The page location is not available.");
#else
            using var location = JSHost.GlobalThis.GetPropertyAsJSObject("location");
            string href = location?.GetPropertyAsString("href") ?? throw new InvalidOperationException("The page location is not available.");
#endif
            return new Uri(new Uri(href), url);
        }
    }

    sealed class Session(IDisposable session, RenderBackend? renderer) : IDisposable
    {
        public void Dispose()
        {
            session.Dispose();
            renderer?.Dispose();
        }
    }
}
