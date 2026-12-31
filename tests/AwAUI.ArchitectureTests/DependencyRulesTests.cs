using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Xml.Linq;

namespace AwAUI.ArchitectureTests;

/// <summary>程序集依赖规则（design/01）。违反分层的引用在这里失败，而不是在代码评审中被发现。</summary>
public class DependencyRulesTests
{
    // 每个程序集允许引用的 AwAUI 程序集（不含自身）
    static readonly Dictionary<string, string[]> Allowed = new()
    {
        ["AwAUI.Foundation"] = Array.Empty<string>(),
        ["AwAUI.Graphics"] = new[] { "AwAUI.Foundation" },
        ["AwAUI.Imaging"] = new[] { "AwAUI.Foundation", "AwAUI.Graphics" },
        ["AwAUI.Render"] = new[] { "AwAUI.Foundation", "AwAUI.Graphics", "AwAUI.Scene" },
        // design/18：Scene 是与后端无关的层树模型（Foundation + Graphics）；软件合成器是渲染后端实现，放在 AwAUI.Render.Compositing
        ["AwAUI.Scene"] = new[] { "AwAUI.Foundation", "AwAUI.Graphics" },
        ["AwAUI.Platform"] = new[] { "AwAUI.Foundation", "AwAUI.Graphics" },
        ["AwAUI.Headless"] = new[] { "AwAUI.Foundation", "AwAUI.Graphics", "AwAUI.Platform" },
        ["AwAUI.MacOS"] = new[] { "AwAUI.Foundation", "AwAUI.Graphics", "AwAUI.Platform" },
        ["AwAUI.Win32"] = new[] { "AwAUI.Foundation", "AwAUI.Graphics", "AwAUI.Platform" },
        // AT-SPI Text 的字素簇 / 单词 / 句子分段用 AwAUI.Unicode（无任何 AwAUI 依赖的叶子程序集，不引入分层倒置）
        ["AwAUI.X11"] = new[] { "AwAUI.Foundation", "AwAUI.Graphics", "AwAUI.Platform", "AwAUI.Unicode" },
        ["AwAUI.Framebuffer"] = new[] { "AwAUI.Foundation", "AwAUI.Graphics", "AwAUI.Platform" },
        ["AwAUI.Linux.Gtk"] = new[] { "AwAUI.Foundation", "AwAUI.Graphics", "AwAUI.Platform" },
        ["AwAUI.Diagnostics"] = new[] { "AwAUI.Foundation" },
        ["AwAUI.Unicode"] = Array.Empty<string>(),
        ["AwAUI.Css"] = new[] { "AwAUI.Foundation" },
        ["AwAUI.Text"] = new[] { "AwAUI.Foundation", "AwAUI.Graphics", "AwAUI.Unicode" },
        ["AwAUI.Layout"] = new[] { "AwAUI.Foundation" },
        // design/01：UI 不引用 Render（渲染后端由应用的组合根选择）；Diagnostics 提供 DevTools 的检查接缝。
        // design/18：UI 在绘制阶段产出 LayerDescription 层树（Scene 只含与后端无关的模型），呈现仍由组合根选择的后端负责。
        ["AwAUI.UI"] = new[] { "AwAUI.Foundation", "AwAUI.Graphics", "AwAUI.Platform", "AwAUI.Css", "AwAUI.Layout", "AwAUI.Text", "AwAUI.Diagnostics", "AwAUI.Imaging", "AwAUI.Svg", "AwAUI.Scene", "AwAUI.Unicode" },
        // 内嵌 DevTools 面板：用 UI 写成，只经 Diagnostics 的协议客户端访问被检查的应用；不引用 Render（后端由组合根传入）；
        // 工具栏拾取图标使用 AwAUI.UI.Svg，因此允许引用 AwAUI.Svg（与 AwAUI.Controls 相同）。
        ["AwAUI.DevTools"] = new[] { "AwAUI.Foundation", "AwAUI.Graphics", "AwAUI.Platform", "AwAUI.Css", "AwAUI.Layout", "AwAUI.Text", "AwAUI.Diagnostics", "AwAUI.UI", "AwAUI.Svg", "AwAUI.Hosting" },
        ["AwAUI.Markup.Compiler"] = Array.Empty<string>(),
        ["AwAUI.Svg"] = new[] { "AwAUI.Foundation", "AwAUI.Graphics" },
        // design/23 第 3 层（D41）：Tailwind 工具类引擎只输出 CSS 文本，不引用任何 AwAUI 程序集，可被 Roslyn 源生成器（netstandard2.0）引用
        ["AwAUI.Tailwind"] = Array.Empty<string>(),
        // 组件库（design/23，D38）：原语与基础控件只建立在 UI 及其公开的下层之上；不引用 Diagnostics / Imaging / Render。
        // 例外：ProgressRing 用 SVG 描边画圆环（BoxPainter 不画 conic-gradient），因此允许引用 AwAUI.Svg。
        ["AwAUI.Controls"] = new[] { "AwAUI.Foundation", "AwAUI.Graphics", "AwAUI.Platform", "AwAUI.Css", "AwAUI.Layout", "AwAUI.Text", "AwAUI.UI", "AwAUI.Svg" },
        // 数据表格（design/23）：与 Avalonia 相同拆成独立包，只依赖基础控件与 UI 的公开层
        ["AwAUI.Controls.DataGrid"] = new[] { "AwAUI.Foundation", "AwAUI.Platform", "AwAUI.Layout", "AwAUI.UI", "AwAUI.Controls" },
        // 可选通用流式 Markdown 引擎与纯 C# Mermaid 图表插件（原 AwA.Arc.StreamMark 抽离）：零第三方依赖，不引用渲染器或平台实现
        ["AwAUI.Markdown"] = new[] { "AwAUI.Foundation", "AwAUI.Graphics", "AwAUI.Imaging", "AwAUI.Platform", "AwAUI.Svg", "AwAUI.Text", "AwAUI.UI", "AwAUI.Controls" },
        ["AwAUI.Markdown.Mermaid"] = new[] { "AwAUI.Foundation", "AwAUI.Graphics", "AwAUI.Svg", "AwAUI.Text", "AwAUI.UI", "AwAUI.Markdown" },
        // 可选 MVVM 适配层（design/23、24）：只桥接 UI 的 Node / State，不引用控件、渲染或平台实现
        ["AwAUI.Mvvm"] = new[] { "AwAUI.UI" },
        // 可选导航与路由框架（design/57）：建立在 Foundation / Platform / UI 公开层之上，不引用具体平台实现或渲染器
        ["AwAUI.Router"] = new[] { "AwAUI.Foundation", "AwAUI.Platform", "AwAUI.UI" },
        // 可选 Web Canvas 2D / ZRender 适配层（design/34，D67–D69）：只建立在接缝①与 UI 公开层之上，不引用渲染器或任何 JS 引擎
        ["AwAUI.Canvas2D"] = new[] { "AwAUI.Foundation", "AwAUI.Graphics", "AwAUI.Text", "AwAUI.Css", "AwAUI.UI" },
        // 可选 WebView 组件库核心（design/31，D54）：只建立在 Foundation / Graphics / Platform / UI 之上，不引用具体平台实现或渲染器
        ["AwAUI.WebView"] = new[] { "AwAUI.Foundation", "AwAUI.Graphics", "AwAUI.Platform", "AwAUI.UI" },
        // 桌面 WebView 平台实现与聚合组合根（design/31 §1，D56）：零第三方依赖，仅引用自身对应平台与 WebView 核心
        // WebView2 快照返回编码后的 PNG，Windows 后端用 AwAUI.Imaging 解码为 Bitmap。
        ["AwAUI.WebView.Win32"] = new[] { "AwAUI.Foundation", "AwAUI.Graphics", "AwAUI.Imaging", "AwAUI.Platform", "AwAUI.Win32", "AwAUI.WebView" },
        ["AwAUI.WebView.MacOS"] = new[] { "AwAUI.Foundation", "AwAUI.Graphics", "AwAUI.Platform", "AwAUI.MacOS", "AwAUI.WebView" },
        ["AwAUI.WebView.Linux"] = new[] { "AwAUI.Foundation", "AwAUI.Graphics", "AwAUI.Platform", "AwAUI.X11", "AwAUI.Wayland", "AwAUI.Linux.Gtk", "AwAUI.WebView" },
        ["AwAUI.WebView.Desktop"] = new[] { "AwAUI.Foundation", "AwAUI.Graphics", "AwAUI.Platform", "AwAUI.UI", "AwAUI.Desktop", "AwAUI.Linux.Gtk", "AwAUI.WebView", "AwAUI.WebView.Win32", "AwAUI.WebView.MacOS", "AwAUI.WebView.Linux" },
        // 鸿蒙平台后端与混合 WebView 后端（design/24、design/31 D57）
        ["AwAUI.HarmonyOS"] = new[] { "AwAUI.Foundation", "AwAUI.Graphics", "AwAUI.Platform" },
        ["AwAUI.WebView.HarmonyOS"] = new[] { "AwAUI.Foundation", "AwAUI.Graphics", "AwAUI.Platform", "AwAUI.HarmonyOS", "AwAUI.WebView" },
        // 可选音视频组件库核心与各平台实现（design/32，D58–D61）：零第三方依赖，仅引用自身对应平台与 Media 核心
        ["AwAUI.Media"] = new[] { "AwAUI.Foundation", "AwAUI.Graphics", "AwAUI.Platform", "AwAUI.UI" },
        ["AwAUI.Media.Win32"] = new[] { "AwAUI.Foundation", "AwAUI.Graphics", "AwAUI.Platform", "AwAUI.Win32", "AwAUI.Media" },
        ["AwAUI.Media.MacOS"] = new[] { "AwAUI.Foundation", "AwAUI.Graphics", "AwAUI.Platform", "AwAUI.MacOS", "AwAUI.Media" },
        ["AwAUI.Media.Linux"] = new[] { "AwAUI.Foundation", "AwAUI.Graphics", "AwAUI.Platform", "AwAUI.X11", "AwAUI.Linux.Gtk", "AwAUI.Media" },
        ["AwAUI.Media.Desktop"] = new[] { "AwAUI.Foundation", "AwAUI.Graphics", "AwAUI.Platform", "AwAUI.UI", "AwAUI.Desktop", "AwAUI.Media", "AwAUI.Media.Win32", "AwAUI.Media.MacOS", "AwAUI.Media.Linux" },
        ["AwAUI.Media.HarmonyOS"] = new[] { "AwAUI.Foundation", "AwAUI.Graphics", "AwAUI.Platform", "AwAUI.HarmonyOS", "AwAUI.Media" },
        // design/15：RHI 抽象与 GPU 后端在 AwAUI.Render（Rhi/、Gpu/），各图形 API 的实现是 src/Rhi 下的独立程序集
        ["AwAUI.Rhi.Metal"] = new[] { "AwAUI.Foundation", "AwAUI.Graphics", "AwAUI.Render" },
        // D3D11（Windows）与 GLES3/EGL（X11 / Wayland / Android）：与 Metal 相同的依赖面。WebGL2 只有 net10.0-browser 目标，不在此加载。
        ["AwAUI.Rhi.D3D11"] = new[] { "AwAUI.Foundation", "AwAUI.Graphics", "AwAUI.Render" },
        ["AwAUI.Rhi.Gles"] = new[] { "AwAUI.Foundation", "AwAUI.Graphics", "AwAUI.Render" },
        ["AwAUI.Rhi.Vulkan"] = new[] { "AwAUI.Foundation", "AwAUI.Graphics", "AwAUI.Render" },
        // 桌面组合根（design/01 规则 5、design/15）：仓库内始终平台中立，不引用任何平台后端；
        // 平台后端由 AwAUI.Desktop.Windows / macOS / Linux 元包注入注册。允许列表保留全部可能项，
        // 以兼容显式 -p:AwAUIDesktopTargetOS 的编译期静态选择（构建产物里最多只出现一个）。
        ["AwAUI.Hosting"] = new[] { "AwAUI.Foundation", "AwAUI.Graphics", "AwAUI.Platform", "AwAUI.Css", "AwAUI.Text", "AwAUI.UI", "AwAUI.Themes.Fluent" },
        // 单视图平台的入口包（AwAUI.Browser.App / iOS.App / Android.App 只有平台专属目标，不在此加载）：
        // 构建器在 Hosting 之上把平台后端与渲染器组合起来，是平台层之上唯一同时引用 UI 与具体后端的地方
        ["AwAUI.HarmonyOS.App"] = new[] { "AwAUI.Foundation", "AwAUI.Graphics", "AwAUI.Platform", "AwAUI.Text", "AwAUI.Render", "AwAUI.UI", "AwAUI.Hosting", "AwAUI.HarmonyOS", "AwAUI.Rhi.Gles" },
        ["AwAUI.Desktop"] = new[] { "AwAUI.Foundation", "AwAUI.Graphics", "AwAUI.Platform", "AwAUI.Css", "AwAUI.Text", "AwAUI.Render", "AwAUI.UI", "AwAUI.Themes.Fluent", "AwAUI.Hosting", "AwAUI.Headless", "AwAUI.MacOS", "AwAUI.Win32", "AwAUI.X11", "AwAUI.Rhi.Metal", "AwAUI.Rhi.D3D11", "AwAUI.Rhi.Gles" },
    };

    public static IEnumerable<object[]> Assemblies => Allowed.Keys.Select(k => new object[] { k });

    [Theory]
    [MemberData(nameof(Assemblies))]
    public void Assembly_only_references_allowed_layers(string name)
    {
        var asm = Assembly.Load(name);
        var refs = asm.GetReferencedAssemblies()
            .Select(r => r.Name!)
            .Where(n => n.StartsWith("AwAUI", StringComparison.Ordinal))
            .ToArray();
        var illegal = refs.Except(Allowed[name]).ToArray();
        Assert.True(illegal.Length == 0, $"{name} must not reference: {string.Join(", ", illegal)}");
    }

    [Theory]
    [MemberData(nameof(Assemblies))]
    public void Core_assemblies_have_no_third_party_dependencies(string name)
    {
        var asm = Assembly.Load(name);
        var thirdParty = asm.GetReferencedAssemblies()
            .Select(r => r.Name!)
            .Where(n => !n.StartsWith("AwAUI", StringComparison.Ordinal) && !n.StartsWith("System", StringComparison.Ordinal)
                        && n != "netstandard" && n != "mscorlib"
                        // net10 兼容门面：System.ComponentModel.Win32Exception 由它转出（X11 / Launcher 捕获进程启动失败）
                        && n != "Microsoft.Win32.Primitives")
            .ToArray();
        Assert.True(thirdParty.Length == 0, $"{name} references third-party assemblies: {string.Join(", ", thirdParty)}");
    }

    [Theory]
    [MemberData(nameof(Assemblies))]
    public void Public_extension_points_are_abstract_classes_not_interfaces(string name)
    {
        // design/11 规则 1：可能演进的扩展点用抽象类。允许的接口必须是小而稳定的契约或能力查询。
        var allowedInterfaces = new HashSet<string>
        {
            "AwAUI.Threading.IDispatcher",
            "AwAUI.Graphics.IFramebufferSurface",
            "AwAUI.Graphics.ILockedFramebuffer",
            // design/02 的表面能力接口（平台层实现，Metal 设备查询）
            "AwAUI.Graphics.IMetalLayerSurface",
            // design/24：Android / HarmonyOS / Wayland 的 EGL 窗口表面能力（GLES RHI 查询，平台层不引用渲染实现）
            "AwAUI.Graphics.IAndroidWindowSurface",
            "AwAUI.Graphics.IOhosWindowSurface",
            "AwAUI.Graphics.IWlEglSurface",
            // design/02：D3D11 / GLES(X11) / WebGL2 的窗口表面能力，同上
            "AwAUI.Graphics.IWin32WindowSurface",
            "AwAUI.Graphics.IX11WindowSurface",
            "AwAUI.Graphics.IWebCanvasSurface",
            "AwAUI.Platform.IWindowEvents",
            // design/04「IME」：由框架（UI 的可编辑元素）实现、平台只调用的文本输入客户端，与 IWindowEvents 同类
            "AwAUI.Platform.ITextInputClient",
            // design/04「平台偏好」：经 WindowImpl.GetFeature<T>() 查询的只读能力契约，与 IWindowEvents 同类
            "AwAUI.Platform.IReducedMotionPreference",
            // design/04「平台偏好」：系统浅色 / 深色外观，同样经 GetFeature<T>() 查询
            "AwAUI.Platform.IAppearancePreference",
            // #305：CSS 动画与定时器通过 GetFeature<T>() 查询的可选时钟，契约由下方测试限定。
            "AwAUI.Platform.IPlatformClock",
            // design/04「窗口装饰」：自绘标题栏的窗口动作（拖动 / 最小化 / 最大化），经 GetFeature<T>() 查询
            "AwAUI.Platform.IWindowChrome",
            // design/04「生命周期」：平台 → 框架的可选回调，用 Events as 查询；不能改 IWindowEvents，
            // 否则既有实现（示例、测试宿主）会因 netstandard2.0 无默认接口成员而无法编译
            "AwAUI.Platform.IWindowLifecycleEvents",
            "AwAUI.Platform.IWindowStateEvents",
            "AwAUI.Platform.IWindowUserResizeEvents",
            // design/24：移动端的内存压力回调，同样用 Events as 查询
            "AwAUI.Platform.IWindowMemoryPressureEvents",
            // design/04「拖放」：窗口作为拖放目标的可选回调，同样用 Events as 查询
            "AwAUI.Platform.IWindowDragDropEvents",
            // 浏览器原生粘贴：通过 Events as 查询的可选回调，不给现有 IWindowEvents 实现增加成员。
            "AwAUI.Platform.IWindowClipboardEvents",
            // design/21、B9：桌面 / 平板原生触控板高级手势（捏合 / 旋转 / 轻扫 / 智能缩放）的可选回调，同样用 Events as 查询
            "AwAUI.Platform.IWindowGestureEvents",
            // design/24：移动端系统服务能力契约（返回键、触觉、分享、外部唤起、系统栏），经 GetService/GetFeature 查询
            "AwAUI.Platform.IBackButtonService",
            "AwAUI.Platform.IHapticsService",
            "AwAUI.Platform.IShareService",
            "AwAUI.Platform.IAppActivationService",
            "AwAUI.Platform.ISystemBarsService",
            // 路线图第 3 阶段：各平台构建器（AppBuilder<TSelf> 的 CRTP 子类）共同的“运行应用”能力，供 RunHosted 等扩展使用
            "AwAUI.IApplicationRunner",
            // design/23、24：MVVM 绑定目标与值转换器是小而稳定的能力契约，与 WPF 的 IValueConverter 对应
            "AwAUI.Mvvm.IBindingTarget",
            "AwAUI.Mvvm.IValueConverter",
            // design/31（D55）：原生子视图槽位与 WebView 后端回调框架的最小稳定接口，与 IWindowEvents 同类
            "AwAUI.Platform.INativeViewSlotEvents",
            "AwAUI.WebView.IWebViewEvents",
            // design/32（D58）：音视频后端回调框架的最小稳定接口，与 IWindowEvents / IWebViewEvents 同类
            "AwAUI.Media.IMediaPlayerEvents",
            // Issue #143：渐进式自定义媒体数据源契约，与 IFontFileSource 同类的小而稳定读取接口
            "AwAUI.Media.IMediaDataSource",
            // Wayland（#45）：窗口实现的可选能力，宿主经 as 查询，首帧提交前需要平台许可
            "AwAUI.Platform.IWindowPresentationGate",
            // 软件呈现表面的可选能力（LCD 子像素文字、仅诊断用的光栅计时），与 IWindowEvents 一样按 as 查询
            "AwAUI.Graphics.ISoftwareLcdTextSurface",
            "AwAUI.Graphics.ISoftwareRasterTimingSink",
            // 字体可选能力：原生字形后端按原始文件与集合索引重建同一字型
            "AwAUI.Graphics.Text.IFontFileSource",
            // AwAUI.Markdown（自 AwA.Arc.StreamMark 抽离）：保留既有稳定插件、语法高亮、图表/数学渲染、图片管线与选区契约接口，
            // 以保证与 AwA.Arc.Markdown / StreamMark.Mermaid / StreamMark.RaTeX / AwA.Arc.Chat 的源码与二进制兼容。
            "StreamMark.Core.Highlighting.ISyntaxHighlighter",
            "StreamMark.Core.Highlighting.IHighlightSession",
            "StreamMark.Core.Parsing.IBlockSyntaxRule",
            "StreamMark.Core.Parsing.IInlineSyntaxRule",
            "StreamMark.AwAUI.Images.IImageFetcher",
            "StreamMark.AwAUI.Images.IImageEncoder",
            "StreamMark.AwAUI.Images.ISvgRasterizer",
            "StreamMark.AwAUI.Images.IMarkdownImage",
            "StreamMark.AwAUI.Plugins.IMarkdownPlugin",
            "StreamMark.AwAUI.Plugins.IInlineComponentRenderer",
            "StreamMark.AwAUI.Extensions.ISourceProvider",
            "StreamMark.AwAUI.Extensions.IDiagramRenderer",
            "StreamMark.AwAUI.Extensions.IMathRenderer",
            "StreamMark.AwAUI.Selection.ISelectionHost",
            "StreamMark.AwAUI.Selection.ISelectableSegment",
        };
        var asm = Assembly.Load(name);
        var unexpected = asm.GetExportedTypes()
            .Where(t => t.IsInterface && !allowedInterfaces.Contains(t.FullName!))
            .Select(t => t.FullName)
            .ToArray();
        Assert.True(unexpected.Length == 0,
            $"New public interfaces need review (prefer abstract classes): {string.Join(", ", unexpected)}");
    }

    [Fact]
    public void Native_paste_is_an_optional_single_callback()
    {
        var events = typeof(AwAUI.Platform.IWindowClipboardEvents);
        Assert.Empty(events.GetInterfaces());
        Assert.False(events.IsAssignableFrom(typeof(AwAUI.Platform.IWindowEvents)));
        var paste = Assert.Single(events.GetMethods());
        Assert.Equal("OnPaste", paste.Name);
        Assert.Equal(typeof(bool), paste.ReturnType);
        Assert.Equal(new[] { typeof(string), typeof(IReadOnlyList<AwAUI.Platform.StorageFile>) },
            paste.GetParameters().Select(p => p.ParameterType));
    }

    [Fact]
    public void Platform_clock_is_a_read_only_time_source_with_one_scheduling_method()
    {
        var clock = typeof(AwAUI.Platform.IPlatformClock);
        Assert.True(clock.IsInterface);
        Assert.Empty(clock.GetInterfaces());
        var now = Assert.Single(clock.GetProperties());
        Assert.Equal("Now", now.Name);
        Assert.Equal(typeof(TimeSpan), now.PropertyType);
        Assert.True(now.CanRead);
        Assert.False(now.CanWrite);
        var schedule = Assert.Single(clock.GetMethods(), m => m != now.GetMethod);
        Assert.Equal("Schedule", schedule.Name);
        Assert.Equal(typeof(IDisposable), schedule.ReturnType);
        Assert.Equal(new[] { typeof(TimeSpan), typeof(Action) }, schedule.GetParameters().Select(p => p.ParameterType));
    }

    [Theory]
    [MemberData(nameof(Assemblies))]
    public void Public_fake_closed_hierarchies_must_use_csharp15_closed_modifier(string name)
    {
        // C# 15 CS9383 限制：非泛型 closed 类不能拥有引入新类型参数的直接泛型子类，下列基类因此保留 abstract + private protected ctor。
        HashSet<string> genericSubclassExceptions =
        [
            with(StringComparer.Ordinal),
            "AwAUI.Css.Values.CssValue",
            "AwAUI.UI.ReactiveCell",
            "AwAUI.Controls.DataGrid.TreeDataGridColumn",
        ];
        var asm = Assembly.Load(name);
        var violations = new List<string>();
        foreach (var t in asm.GetExportedTypes())
        {
            if (!t.IsClass || !t.IsAbstract || t.IsSealed || t.IsGenericType) continue;
            if (genericSubclassExceptions.Contains(t.FullName!)) continue;
            bool isClosed = t.GetCustomAttributes(inherit: false)
                .Any(a => a.GetType().FullName == "System.Runtime.CompilerServices.IsClosedTypeAttribute");
            if (isClosed) continue;

            var ctors = t.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (ctors.Length > 0 && ctors.All(c => c.IsFamilyAndAssembly || c.IsAssembly || c.IsPrivate))
            {
                violations.Add(t.FullName!);
            }
        }
        Assert.True(violations.Count == 0,
            $"Public abstract classes with only internal/private-protected constructors must be declared 'closed': {string.Join(", ", violations)}");
    }

    [Fact]
    public void Src_and_core_tests_do_not_reference_samples()
    {
        var root = FindRepoRoot();
        var violations = new List<string>();
        foreach (string area in new[] { "src", "tests" })
        {
            string dir = Path.Combine(root, area);
            if (!Directory.Exists(dir)) continue;
            foreach (string csproj in Directory.EnumerateFiles(dir, "*.csproj", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(root, csproj).Replace('\\', '/');
                if (rel.StartsWith("tests/AwAUI.Samples.Tests/", StringComparison.Ordinal)) continue;
                string text = File.ReadAllText(csproj);
                if (text.Contains("/samples/", StringComparison.OrdinalIgnoreCase)
                    || text.Contains("\\samples\\", StringComparison.OrdinalIgnoreCase))
                    violations.Add(rel);
            }
        }
        Assert.True(violations.Count == 0,
            "Core libraries and non-sample tests must not reference samples/: " + string.Join(", ", violations));
    }

    /// <summary>MSBuild 里写错的裁剪开关名不会报错，只会静默失效：每个名字都必须对应代码里的一个特性开关。</summary>
    [Fact]
    public void Msbuild_trimming_switches_exist_in_code()
    {
        const BindingFlags anyStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        var declared = Allowed.Keys
            .SelectMany(name => Assembly.Load(name).GetTypes())
            .SelectMany(t => t.GetProperties(anyStatic))
            .Select(p => p.GetCustomAttribute<FeatureSwitchDefinitionAttribute>()?.SwitchName)
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);

        var root = FindRepoRoot();
        int used = 0;
        var violations = new List<string>();
        foreach (string area in new[] { "src", "samples", "templates" })
        foreach (string pattern in new[] { "*.props", "*.targets", "*.csproj" })
        foreach (string file in Directory.EnumerateFiles(Path.Combine(root, area), pattern, SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (rel.Contains("/obj/", StringComparison.Ordinal) || rel.Contains("/bin/", StringComparison.Ordinal)) continue;
            foreach (var option in XDocument.Load(file).Descendants().Where(e => e.Name.LocalName == "RuntimeHostConfigurationOption"))
            {
                string name = (string?)option.Attribute("Include") ?? "";
                if (!name.StartsWith("AwAUI.", StringComparison.Ordinal)) continue;
                used++;
                if (!declared.Contains(name)) violations.Add($"{rel}: {name}");
            }
        }
        Assert.True(used > 0, "No AwAUI trimming switches found; the scan is broken.");
        Assert.True(violations.Count == 0,
            "RuntimeHostConfigurationOption names without a matching [FeatureSwitchDefinition]: " + string.Join(", ", violations));
    }

    static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "AwAUI.slnx"))) return dir.FullName;
        throw new DirectoryNotFoundException("Repository root (AwAUI.slnx) not found above " + AppContext.BaseDirectory);
    }
}
