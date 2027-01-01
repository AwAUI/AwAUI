# 入门

本页从零开始创建一个 AwAUI 桌面应用，并说明框架替你做了哪些默认选择、什么时候需要改。浏览器与移动端见[第 3 节](#3-其他平台)。

动手教程：[使用 CSS 构建原生应用：AwAUI 桌面开发入门](css-native-app.zh-CN.md)，从一张专注记录卡学会布局、响应式状态和样式调试。

## 1. 创建项目

需要 .NET SDK 10 或 11。

```sh
dotnet new install AwAUI.Templates
dotnet new awaui-app -n MyApp
cd MyApp
dotnet run
```

本文内容适用于 AwAUI 0.4（从 0.3 升级请先查看[0.3 → 0.4 迁移指南](migration-0.4.md)）。

其他模板：

| 模板 | 用途 |
|---|---|
| `awaui-app` | 默认桌面应用：`.awaui` 标记 + **AwA.Arc（推荐组件库）** + Tailwind CSS v4（`--UiStack shadcn` / `fluent` 可切换组件库） |
| `awaui-arc` | 独立 **AwA.Arc（推荐）** 桌面应用：OKLCH 色彩与强调色预设 + 弹簧动效 + Tailwind CSS v4 + 默认 Debug DevTools |
| `awaui-cross` | 桌面、浏览器、iOS、Android、HarmonyOS 多端共享（默认 **AwA.Arc**，`--UiStack shadcn` / `fluent` 可切换） |
| `awaui-shadcn` | `.awaui` + shadcn/ui + Tailwind CSS v4 |
| `awaui-csharp` | 纯 C# 组件，不用标记 |
| `awaui-mvvm` | MVVM（`AwAUI.Mvvm`） |
| `awaui-lib` | 跨端可复用组件库（`net10.0;net11.0`） |
| `awaui-browser-app` / `awaui-ios-app` / `awaui-android-app` / `awaui-harmony-app` | 单个平台的应用（见[第 3 节](#3-其他平台)） |

### 手动引用

不用模板时，桌面应用只需要引用一个包：

```xml
<PackageReference Include="AwAUI.Desktop.App" Version="x.y.z" />
<!-- 使用 .awaui 标记时再加 -->
<PackageReference Include="AwAUI.Markup" Version="x.y.z" />
<!-- 使用推荐组件库 AwA.Arc 时再加（AwAUI.Arc 独立发版） -->
<PackageReference Include="AwAUI.Arc" Version="a.b.c" />
<PackageReference Include="AwAUI.Tailwind" Version="x.y.z" />
```

`AwAUI.Desktop.App` 包含 AwAUI 运行时、标准控件、Fluent 主题和 Windows / macOS / Linux 三个后端。构建时按目标平台只保留一个后端：有 `-r <RID>` 时按 RID，没有时按构建机的 OS。`AwAUI.Desktop.Windows / macOS / Linux` 仍然可以单独引用，只需要某个平台时用它们。

## 2. 最小程序

单窗口应用不需要写 `Application` 子类，把根组件交给 `Run<TRoot>` 就行：

```csharp
using AwAUI.Desktop;

return AwAppBuilder.Create().Run<MainPage>(args);   // MainPage.awaui 生成的组件，或任何 Component
```

主窗口标题默认取入口程序集名，窗口居中，大小是 `WindowOptions` 的默认值（800×600）。要调整时传第二个参数，它最后执行，可以覆盖所有默认值：

```csharp
return AwAppBuilder.Create().Run<MainPage>(args, window =>
{
    window.Title = "Hello";
    window.Size = new Size(640, 400);
});
```

根组件在平台初始化完成后、在 UI 线程上构造，所以构造函数里可以访问 `Application.Current` 与平台服务。

已有 `Application` 子类（例如在 `Initialize` 里注册主题、跨端共享同一个应用）时，重写 `CreateMainView` 返回主视图即可，桌面端会把它放进主窗口，浏览器和移动端把它作为整个视图：

```csharp
return AwAppBuilder.Create().Run<HelloApp>(args);

sealed class HelloApp : Application
{
    protected override Node CreateMainView() => new MainPage();

    // 只在桌面端生效，在 Run 的窗口默认值之后执行
    protected override void ConfigureMainWindow(WindowOptions options)
    {
        options.Title = "Hello";
        options.Size = new Size(640, 400);
    }
}
```

两种写法共用同一个 `Run<T>` 名字，编译器按类型约束选择：`T` 是组件时走单窗口入口，是 `Application` 时走应用入口。需要多窗口、托盘或自定义生命周期时，不重写 `CreateMainView`，改为重写 `OnFrameworkInitializationCompleted`，按 `Lifetime` 自己创建窗口。

## 3. 其他平台

每个平台都有一个入口包，里面是 AwAUI 运行时、该平台的后端、默认渲染器和一个构建器。构建器与 `AwAppBuilder` 共用同一个基类 `AppBuilder<TSelf>`，所以 `UseStyleSheet`、`ConfigureFonts`、`ConfigureHost`、`ConfigurePlatform` 等写法在各端都一样。

| 平台 | 入口包 | 入口 | 默认渲染（不可用时回退软件渲染） |
|---|---|---|---|
| 桌面 | `AwAUI.Desktop.App` | `AwAppBuilder.Create().Run<MainPage>(args)` | D3D11 / Metal / OpenGL ES |
| 浏览器 | `AwAUI.Browser.App` | `BrowserAppBuilder.Create().RunAsync<MainPage>(args)` | WebGL2（`?renderer=software` 强制软件渲染） |
| iOS | `AwAUI.iOS.App` | `IosAppBuilder.Create().Run<MainPage>(args)` | Metal |
| Android | `AwAUI.Android.App` | `MainActivity : AwAUIActivity`，重写 `CreateMainView` | OpenGL ES 3（可选 Vulkan） |
| HarmonyOS | `AwAUI.HarmonyOS.App` | 导出函数里 `OhosAppBuilder.Create().Init<MainPage>(…)` | OpenGL ES 3 |

浏览器包还带了 Noto Sans，WebAssembly 不能读系统字体，所以应用不用再嵌入字体。Noto Sans 只覆盖拉丁、希腊和西里尔文字；显示中日韩等文字时，把字体文件放进 `wwwroot/fonts/`，再用 `UseFallbackFont` 注册为回退字体：

```csharp
BrowserAppBuilder.Create()
    .UseFallbackFont("fonts/NotoSansSC-Regular.otf")                 // 第一次缺字时才下载，下载后重新排版
    // .UseFallbackFont("fonts/NotoSansSC-Regular.otf", preload: true) // 界面以中文为主时在首帧前下载
    .RunAsync<MainPage>(args);
```

页面需要平台服务时（触觉反馈、系统栏、设备类型），用带上下文的重载，主视图在平台和渲染器就绪后创建：

```csharp
// iOS
IosAppBuilder.Create().Run(args, context => new MainPage(context.Platform, context.Renderer.Name));

// Android
public sealed class MainActivity : AwAUIActivity
{
    protected override Node CreateMainView(AppHostContext context) => new MainPage(context.Platform);
    protected override void Configure(AndroidAppBuilder builder) => builder.UseStyleSheet(MainPage.Styles);
}

// HarmonyOS（ArkTS XComponent 宿主调用这个导出函数；callbacks 是宿主回调表，消息框、剪贴板、分享等服务经它调用 ArkTS）
[UnmanagedCallersOnly(EntryPoint = "awaui_ohos_app_init", CallConvs = new[] { typeof(CallConvCdecl) })]
public static int Init(int width, int height, double density, OhosHostCallbacks* callbacks) =>
    OhosAppBuilder.Create().Init(width, height, density, callbacks, context => new MainPage((OhosPlatform)context.Platform));
```

跨端共享同一个 `Application` 时，各端分别用 `RunApplicationAsync(new App(), args)`（浏览器）、`RunApplication(context => new App(), args)`（iOS）、重写 `CreateApplication`（Android）或 `InitApplication(…)`（HarmonyOS）。`awaui-cross` 模板就是这样组织的。

### Android 选用 Vulkan

`AwAUI.Android.App` 默认使用 OpenGL ES 3。要试用 Vulkan，可在 `AwAUIActivity` 的 `Configure` 中选用它，或在应用进程启动时设置 `AWAUI_RENDERER=vulkan`。两种方式都不需要再引用其他包。

```csharp
protected override void Configure(AndroidAppBuilder builder) =>
    builder.UseVulkanRenderer();
```

首次创建窗口渲染目标时才初始化 Vulkan。设备或表面创建失败时自动回退软件渲染，可在 `CreateMainView` 中订阅 `context.Renderer.Degraded` 获取原因。`UseSoftwareRenderer()` 或 `AWAUI_RENDERER=software` 优先于 Vulkan。通过 `UseRenderer(...)` 提供的自定义后端始终优先，由调用方负责释放。

## 4. 默认值

不写任何配置时，`AwAppBuilder` 按下表装配。只有需要偏离默认值时才调用对应方法。

| 装配项 | 默认 | 怎么改 |
|---|---|---|
| 平台 | 按当前 OS 自动选择（由 `AwAUI.Desktop.App` 带的平台后端注册） | `UsePlatform(...)`（自定义平台、无窗口测试） |
| 渲染 | GPU：Windows 用 Direct3D 11，macOS 用 Metal，Linux 用 OpenGL ES（`AWAUI_RENDERER=vulkan` 选 Vulkan）。设备不可用时自动回退软件渲染 | `--software` 参数、`AWAUI_RENDERER=software` 环境变量，或代码里 `UseSoftwareRenderer()` |
| 文本 | 系统字体 + 默认整形器 | `ConfigureFonts(...)` 追加字体，`UseTextEngine(...)` 整体替换 |
| 文字抗锯齿 | 灰度 | 在 `ConfigureMainWindow` 等处设置 `WindowOptions.TextAntialiasing = TextAntialiasingMode.Auto`。目前只在 Windows 上有效（Direct3D 11 与软件渲染）：系统启用了 ClearType 时使用 LCD 子像素抗锯齿；透明窗口、系统背景材质、半透明图层和合成斜体仍用灰度 |
| 主题 | Fluent（默认模板 `awaui-app` / `awaui-arc` / `awaui-cross` 使用推荐组件库 AwA.Arc） | `.UseArcTheme()` 启用 AwA.Arc，`.UseShadcnTheme()` 换成 shadcn/ui；`AppTheme.Use(AppTheme.None)` 不要任何内置主题 |
| 触屏和触控板滚动 | 窗口提供的边缘效果 | `.UseScrollPhysics(...)` 设置应用默认值，`ScrollController.Physics` 单独指定某个容器 |
| 诊断 / DevTools | 只在 Debug 构建开启；Release 中整体裁剪 | `-p:AwAUIDiagnostics=true` 在 Release 中保留 |
| 退出策略 | 最后一个窗口关闭时退出 | `UseShutdownMode(...)`；代码中主动退出调用 `((DesktopApplicationLifetime)Application.Current!.Lifetime!).Shutdown(0)`（或 `TryShutdown(0)`） |

显式指定平台（`UsePlatform`，例如无头测试）时，默认渲染是软件渲染，因为自定义平台没有对应的 GPU 表面。

### 滚动到边界时的效果

Windows 和 Linux 默认使用 `ScrollPhysics.Overpan`（平移后回位），macOS、iOS 和 HarmonyOS 使用 `ScrollPhysics.Elastic`（橡皮筋回弹），Android 使用 `ScrollPhysics.Stretch`（拉伸内容，逻辑偏移停在边界）。没有声明偏好的宿主默认使用 `ScrollPhysics.None`，仍能正常滚动和惯性滑行。

在桌面入口为整个应用选择平移回弹。

```csharp
using AwAUI.Desktop;
using AwAUI.UI;

return AwAppBuilder.Create()
    .UseScrollPhysics(ScrollPhysics.Overpan)
    .Run<MainPage>(args);
```

在 `MainPage.awaui` 中为横向列表单独选择拉伸。其他列表继续沿用应用的设置。

```razor
@using AwAUI.Controls
@using AwAUI.UI

<ScrollViewer HorizontalScroll="true" VerticalScroll="false" ScrollController="@Albums">
    <div style="width:1200px;flex-shrink:0;"><text>我的专辑</text></div>
</ScrollViewer>

@code {
    public ScrollController Albums { get; } = new() { Physics = ScrollPhysics.Stretch };
}
```

设为 `Albums.Physics = null` 可恢复继承，设为 `ScrollPhysics.None` 可关闭该列表的越界反馈。也可以在 `ConfigureHost` 中分别设置 `host.Pipeline.TouchScrollPhysics` 和 `host.Pipeline.TrackpadScrollPhysics`。容器的设置优先于输入设备设置，最后才使用窗口默认值。新的选择从下一次手势生效。

横向和纵向使用相同的规则。普通鼠标滚轮和键盘不会触发回弹。`overscroll-behavior: contain` 阻止继续向外层滚动，但允许本层回弹。`overscroll-behavior: none` 同时关闭本层回弹。系统开启减少动态效果时也会关闭回弹。

## 5. 启动参数与环境变量

框架统一识别这些约定，应用不需要自己解析：

| 参数 / 变量 | 作用 |
|---|---|
| `--software`、`AWAUI_RENDERER=software` | 强制软件渲染，用于排查显卡驱动问题 |
| `AWAUI_RENDERER=vulkan` | Linux 和 Android 上使用 Vulkan 后端 |
| `--devtools`、`AWAUI_DEVTOOLS=open` | DevTools 面板挂载后立即打开 |
| `AWAUI_HOTRELOAD=1` | 在调试器 / `dotnet watch` 之外显式启用热重载 |

```sh
dotnet run -- --software --devtools
```

## 6. DevTools

`awaui new <名称> --devtools` 生成的项目已经配好。手动添加时分两步：只在 Debug 引用包，组合根里用 `#if DEBUG` 加一行。

```xml
<PackageReference Include="AwAUI.DevTools" Version="x.y.z" Condition="'$(Configuration)' == 'Debug'" />
```

```csharp
using AwAUI.Desktop;   // UseDevToolsPanel() 在这个命名空间里，不需要 using AwAUI.DevTools

return AwAppBuilder.Create()
#if DEBUG
    .UseDevToolsPanel()
#endif
    .Run<App>(args);
```

这样 Release 构建和 `dotnet publish`（默认 Release）的输出里完全没有 DevTools 程序集。

- F12 进入元素拾取，`Ctrl+Shift+I`（macOS 为 `Cmd+Option+I`）开关面板，`--devtools` 启动参数让面板随窗口一起打开。
- 自定义选项：`.UseDevToolsPanel(o => o.OpenOnAttach = true)`。桌面默认是独立的面板窗口，`o.Mode = DevToolsPanelMode.Docked` 改为停靠在应用窗口内（面板上的按钮可以再拆成独立窗口）。
- 即使包被带进了 Release（例如去掉了上面的条件），诊断开关在 Release 中也是常量 `false`（所有入口包——桌面、浏览器、iOS、Android、鸿蒙——都经 `AwAUI.Hosting` 的 buildTransitive 设置这个默认值），`UseDevToolsPanel()` 直接返回，NativeAOT 会裁掉面板；只是非裁剪发布的输出里还会有程序集文件。`-p:AwAUIDiagnostics=true` 让 Release 保留诊断。
- 每个窗口只附加一个面板，重复调用或与手写的 `DevToolsPanel.Attach(...)` 共存时以先执行的为准。
- `UseDevTools()` 是另一回事：它只开启窗口内的 Agent（F12 拾取、WebSocket 远程调试），不带面板窗口。
- `awaui dev --agent` 启动的开发会话，以及在 IDE 里按 F5 启动的热重载调试会话，都可以用 `awaui debug snapshot` / `a11y` / `inspect` / `screenshot` / `verify` 等命令检查运行中的界面（`awaui debug sessions` 列出窗口）。在无桌面环境的 Linux 控制台 / Docker / CI 中，加上 `--headless`（或 `AWAUI_PLATFORM=headless`）即可使用纯 C# 无窗口离屏后端搭配软件渲染运行。
- 加上 `--allow-input`（`awaui dev --agent --allow-input [--headless]`）后，还可以用单步交互命令直接驱动界面：`awaui debug click`、`hover`、`type`、`key`、`scroll`、`resize`、`theme`、`wait-frames`。
- 需要以 MCP（Model Context Protocol）形式接入 AI 客户端时，可直接运行内置的 stdio MCP 服务：

  ```bash
  awaui debug mcp --project ./MyApp --headless   # 自动托管无窗口离屏实例（无需 X11/Wayland/Xvfb）
  awaui debug mcp --project ./MyApp              # 附加到已有 awaui dev --agent / F5 会话
  awaui debug mcp --remote ws://127.0.0.1:9230/devtools  # 桥接 UseRemoteDevTools() 远程端点
  ```

- 同一窗口的完整 DevTools 协议（与面板相同的 Tree、Css、Layout、Perf、Render 等域）也对 CLI 开放：

  ```bash
  awaui debug devtools                       # 打印本窗口的回环 WebSocket 端点
  awaui debug call Tree.getDocument --params '{"depth":2}'
  awaui debug call Perf.getMetrics --json
  ```

  端点只绑定 127.0.0.1，路径带每窗口随机密钥，只写在用户私有目录的会话标记里，并拒绝浏览器来源的连接。`call` 会先启用方法所在的域。设置 `AWAUI_AGENT_DEVTOOLS=0` 关闭该端点，`AWAUI_AGENT=0` 让进程完全不登记调试会话。

### 浏览器与移动端

浏览器、iOS、Android、鸿蒙的构建器上有同名的 `UseDevToolsPanel()`，各自在 `AwAUI.Browser`、`AwAUI.iOS`、`AwAUI.Android`、`AwAUI.HarmonyOS` 命名空间里，和构建器同一个 `using`。包引用与 `#if DEBUG` 的写法与桌面相同，`awaui new -t awaui-browser-app|awaui-ios-app|awaui-android-app|awaui-harmony-app|awaui-cross --devtools` 生成的项目已经配好。

这些平台只有一个视图，没有第二个窗口可开，面板因此停靠在应用视图里：

- 宽屏横向（宽 ≥ 720 且大于高）停靠在右侧，其余（手机竖屏）停靠在底部、占一半高度；旋转屏幕或改变页面大小时自动换边。拖动分隔条或调用 `SetPosition` 之后就固定下来，不再自动换边。
- 右下角有一个浮动按钮，面板关闭时显示，点一下打开。不需要时用 `o.ConfigureDock = d => d.ShowLauncher = false` 关掉。
- 移动端：三指同时轻触开关面板（`UIDevToolsOptions.TogglePanelTouchPoints`，小于 2 关闭这个手势），面板的按钮与分隔条放大到便于触摸的尺寸。
- 浏览器：F12 和 `Ctrl+Shift+I` 会被浏览器自己的开发者工具拿走，用 `Alt+Shift+D` 开关面板（各平台都可用）；页面地址加 `?devtools`（如 `index.html?devtools`）让面板随页面一起打开。

#### 远程检查（移动端）

手机屏幕放不下完整面板时，可以在电脑上检查设备里运行的应用。`UseRemoteDevTools()` 让应用在设备的回环地址上监听 DevTools 协议，默认端口 9230：

```csharp
IosAppBuilder.Create()
#if DEBUG
    .UseDevToolsPanel()
    .UseRemoteDevTools()        // ws://127.0.0.1:9230/devtools；端口可传参数修改
#endif
    .Run<App>(args);
```

端点只绑定设备的 127.0.0.1，不暴露在局域网里，电脑经调试连接把端口转发过来：

| 平台 | 电脑上运行 | 然后连接 |
|---|---|---|
| iOS 模拟器 | 不需要：模拟器与电脑共用回环地址 | `ws://127.0.0.1:9230/devtools` |
| iOS 真机 | `iproxy 9230 9230`（libimobiledevice） | 同上 |
| Android 模拟器 / 真机 | `adb forward tcp:9230 tcp:9230` | 同上 |
| 鸿蒙模拟器 / 真机 | `hdc fport tcp:9230 tcp:9230` | 同上 |

应用启动时会在控制台打印实际端点和对应平台的转发命令（`RemoteDevToolsForwarding` 提供同样的字符串）。端口被占用时应用照常启动，只是不开远程检查，并在控制台说明原因。仓库里的 `samples/_tools/RemoteDevTools` 是一个桌面连接工具，连上后在电脑上打开完整面板窗口，断线自动重连：

```bash
dotnet run --project samples/_tools/RemoteDevTools -- ws://127.0.0.1:9230/devtools
```

自己的工具可以直接调用 `RemoteDevToolsSession.ConnectAsync(...)`。浏览器里的应用不能监听端口，`UseRemoteDevTools()` 在浏览器中只打印一条提示，用页面内的面板即可。

在非 AOT CoreCLR Debug 构建（如 Android Debug）上，`UseRemoteDevTools()` 还会默认开启远程热重载通道（无需 `DOTNET_STARTUP_HOOKS`）。完成端口转发后，在宿主机运行：

```bash
awaui dev . --remote ws://127.0.0.1:9230/devtools
```

或使用 VS Code 的 `AwAUI: Connect Remote Hot Reload (Android / Mobile)` 命令，保存 `.awaui`、`.css` 或纯 C# 组件 `.cs` 时即可直接热更新设备界面并保留组件状态。

若应用组件或其嵌套类型为 `internal`，可在应用项目中仅为 Debug 授予补丁程序集访问权限：

```xml
<ItemGroup Condition="'$(Configuration)' == 'Debug'">
  <InternalsVisibleTo Include="AwAUI.HotPatch" />
</ItemGroup>
```

`enc-notify` 只通知设备刷新，不会传输新的 IL。修改非组件 `.cs`、代码隐藏文件或内联 `const string` 样式后，需要 IDE EnC 或重新构建；要实时更新样式，优先使用 `.css` 文件。

鸿蒙的 `awaui harmony build` 默认是 Release，要带上 DevTools 需加 `-c Debug`。

## 7. 主题

引擎默认套用 Fluent；官方项目模板默认使用推荐组件库 **AwA.Arc**（`AwAUI.Arc`）。使用 AwA.Arc 时在构建器上调用 `UseArcTheme()`（`using AwA.Arc;`，各平台构建器都可用；同时在入口调用 `ArcControls.Register()` 确保控件样式注册），它会注册 Arc 样式、接管应用外观并在宿主挂载后自动绑定 `ArcTheme`：

```csharp
using AwA.Arc;
using AwAUI.Desktop;

ArcControls.Register();
AwAppBuilder.Create().UseArcTheme().Run<MainPage>(args);
```

切换深浅色或 OKLCH 强调色调用 `ArcTheme.SetDark(Root, true)` 或 `ArcTheme.Apply(t => t.Dark().Accent(ArcAccentPreset.Violet))`。已有 `Application` 子类时，在 `Initialize` 里调用 `ArcControls.Register(); ArcTheme.Register();` 并在页面 `OnMount` 中调用 `ArcTheme.Attach(Root)` 即可。

使用 Fluent 并需要切换调色板时在 `ConfigureHost` 里调用，它在默认主题之后执行：

```csharp
using AwAUI.Themes.Fluent;

AwAppBuilder.Create()
    .ConfigureHost(host => FluentTheme.SetVariant(host.Root, FluentThemeVariant.Dark))
    .Run<HelloApp>(args);
```

使用 shadcn/ui 时在构建器上调用 `UseShadcnTheme()`（`using AwAUI.Shadcn;`，各平台的构建器都可用）。它注册 shadcn/ui 的样式并声明接管外观，构建器因此不再套用 Fluent：

```csharp
AwAppBuilder.Create().UseShadcnTheme().Run<MainPage>(args);
```

切换 shadcn/ui 深色模式时，请调用 `ShadcnTheme.SetDark(Root, true)`（而不是只在根 `<div>` 上加 `.dark` 类）：`.dark` 类仅影响当前子树，不会传播到挂在 Portal 层的浮层组件（`Dialog`、`Select`、`DropdownMenu`）；`ShadcnTheme.SetDark` 会把 `data-aw-theme="dark"` 设置在 `Root.RootElement` 上，整窗与全部 Portal 同步生效。

已有 `Application` 子类时，在 `Initialize` 里调用 `ShadcnTheme.Register()` 效果相同。其他自带外观的组件库在注册时调用 `AppTheme.Use("<名称>")` 达到同样效果。

## 8. 发布

```sh
# 普通发布
dotnet publish -c Release -r osx-arm64

# 单文件 NativeAOT
dotnet publish -c Release -r osx-arm64 -p:NativeAot=true

# 体积优先：关闭全球化数据、堆栈信息等；只需要软件渲染时再加 AwAUIGpuRenderer=false 裁掉 GPU 后端
dotnet publish -c Release -r osx-arm64 -p:NativeAot=true -p:SizeOptimized=true -p:AwAUIGpuRenderer=false

# macOS 小堆应用低内存预设（独立于 SizeOptimized，减少启动私有页并允许 Metal 简单单批画面走计算管线）
dotnet publish -c Release -r osx-arm64 -p:NativeAot=true -p:AwAUILowMemory=true
```

> **提示**：命令行发布请使用 `-p:NativeAot=true`（或 `awaui package --aot`），**不要直接传全局 `-p:PublishAot=true`**。全局 `PublishAot=true` 会在 `restore` 阶段传播给引用图里的 `netstandard2.0` 源生成器或跨端非桌面项目（如 Browser / Android），触发 `NETSDK1207` 错误。

`SizeOptimized` 只在 NativeAOT 发布时生效，下面两项会让发布版的行为与 Debug 不同，发布时也会在输出里提示：

| 预设值 | 影响 | 需要保留时在项目文件中设置 |
|---|---|---|
| `InvariantGlobalization=true` | 日期、数字格式和排序不再按系统语言处理，例如中文不按拼音排序 | `<InvariantGlobalization>false</InvariantGlobalization>`；HelloWorld（osx-arm64）约增加 100 KB，Linux 目标机器还需要安装 ICU（`libicu`） |
| `StackTraceSupport=false` | 异常堆栈里没有方法名 | `<StackTraceSupport>true</StackTraceSupport>` |

本地时区不受影响，`TimeZoneInfo.Local` 与 `DateTimeOffset.Now` 使用系统时区。0.3.17 及之前的版本会变成 UTC，需要自行设置 `<InvariantTimezone>false</InvariantTimezone>`。

Windows 用 `win-x64` / `win-arm64`，Linux 用 `linux-x64` / `linux-arm64`。

指定 RID 时，`AwAUI.Desktop.App` 默认只保留该平台的后端程序集（例如 `-r linux-x64` 不会带 macOS 的 Metal 与 Cocoa 后端）。不带 RID 构建时按构建机 OS 选择。要发布一份在三个平台都能运行的框架依赖版本，加 `-p:AwAUIDesktopTargetOS=All` 保留全部后端。

应用通过 `PackageReference` 显式引用的渲染后端会保留在输出中。例如在 Windows 上引用 `AwAUI.Rhi.Vulkan`，可以保留 Vulkan 后端，同时只注入 Windows 的启动钩子。

## 9. 命令行与 `.awaui` 格式化

安装全局或本地 CLI 工具：

```sh
dotnet tool install -g AwAUI.Cli
```

`awaui format` 直接调用标记编译器内置的 `MarkupFormatter` 规范化 `.awaui` 文件（有语法错误时报告诊断且不改写原文件），适用于本地保存、pre-commit 钩子与 CI：

```sh
awaui format                        # 格式化当前目录下全部 *.awaui（自动跳过 bin / obj / .git / node_modules）
awaui format Pages/MainPage.awaui   # 格式化指定文件或目录
awaui format --check                # 仅检查不改写：全部规范返回 0，需格式化返回 2，语法或 IO 错误返回 1
awaui format --indent-size 2        # 自定义每级缩进空格数（默认 4）
awaui format --use-tabs             # 使用制表符缩进
awaui check Pages/                  # 仅运行 .awaui 编译诊断（含 AW4012）
```

> **提示**：Roslyn 的 `dotnet format` 仅处理 C# / VB 源码文件，不会格式化作为 `AdditionalFiles` 的 `.awaui` 文件；CI 流水线可同时运行 `dotnet format --verify-no-changes` 与 `awaui format --check`。编辑器内（VS Code、Rider、Visual Studio）安装对应 AwAUI 插件后，`awaui-lsp` 会自动提供 `textDocument/formatting`（跟随编辑器的 `tabSize` 与 `insertSpaces` 设置）。

## 10. 从旧写法迁移

AwAUI 0.4.0 已移除以下旧入口与快捷属性（包含 Controls、Shadcn、Resource、宿主构建器、UI 与编译器在内的完整变更见 [0.3 → 0.4 迁移指南](migration-0.4.md)）。升级时请按右列迁移：

| 旧写法 | 改为 |
|---|---|
| `UsePlatformDetect()` | 删除调用，平台检测是默认行为 |
| `UseDefaultTextEngine()` | 删除调用；追加字体用 `UseFont(...)` / `UseEmbeddedFont(...)` / `ConfigureFonts(...)` |
| `AwAppBuilder.Run(Node root)` | `Run<TRoot>(args)`，或 `Run(args, context => root)` |
| `AwApp.Run(...)` | `AwAppBuilder.Create().Run<TRoot>(args)`（或其他平台的构建器）；不需要消息循环时用 `AwApp.CreateHost(...)` |
| `Window.StorageProvider` / `Launcher` / `Notifications` / `MenuBar`、`UIRoot.StorageProvider` / `Launcher` | `Platform.Files` / `Platform.Launcher` / `Platform.Notifications` / `Platform.MenuBar`（见[平台服务参考](platform-services.md)） |
| `HotReloadFeature.LegacyEnvironmentVariableName` | `HotReloadFeature.EnvironmentVariableName` |
| 环境变量 `AwAUI_HOTRELOAD` | `AWAUI_HOTRELOAD`（旧名仍会读取） |

如果旧代码用前两个方法重置自定义平台或文本引擎，请改用新构建器，或省略之前的自定义配置。平台服务不再用 `null` 表示不可用，请检查服务的 `IsSupported`。

`UseGpuRenderer()` 与 `host.UseFluentTheme()` 没有过时，但和默认值相同，可以删掉；`--software` / `--devtools` 已由框架解析，应用不必自己处理。

## 下一步

- [从 0.3 迁移到 0.4](migration-0.4.md)：完整的 0.4.0 破坏性变更对照表与前后代码示例。
- [AwAUI.Markup 编译器与构建集成](markup.md)：组件实例 `@ref`、`Node` 辅助方法容器标签、`internal` 组件与跨项目链接 / `_Imports.awaui`。
- [平台服务参考](platform-services.md)：文件选择器、剪贴板、打开链接、通知、消息框、分享、托盘等跨平台 API 与各平台支持情况。
- [示例索引](../samples/README.md)。`samples/MobileServices` 是 iOS / Android 平台服务的验收页，`samples/_tools/RemoteDevTools` 是远程检查的桌面连接工具。
