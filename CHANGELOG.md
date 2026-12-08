# 版本日志

本文件记录 AwAUI 的已发布版本变更。版本号遵循语义化版本。

## [0.1.4] - 2026-12-08

### 修复

- 移动平台后端 `AwAUI.Android` 与 `AwAUI.iOS` 首次发布到 NuGet：两者面向 `net10.0-android` / `net10.0-ios` 且需要平台 workload（iOS 还只能在 macOS 上构建），因此故意不加入 `AwAUI.slnx`，改由发布工作流单独打包（ubuntu + android workload 打 Android，macOS runner + ios workload 打 iOS）。此前 `awaui-android-app` / `awaui-ios-app` 模板引用的包在 NuGet 上不存在，模板项目无法还原。
- 各模板中的 AwAUI 包版本更新到 0.1.4。

## [0.1.3] - 2026-12-08

### 修复

- 桌面平台元包 `AwAUI.Desktop.Windows` / `AwAUI.Desktop.macOS` / `AwAUI.Desktop.Linux` 通过 NuGet `buildTransitive` 在应用程序集注入启动注册钩子，修复仅使用 `PackageReference` 时 `UsePlatformDetect()` 仍报“没有为目标平台引用窗口后端”的问题；注册调用是静态硬引用，保持裁剪与 NativeAOT 兼容。
- `awaui-app` 桌面模板改用 `AwAUI.Desktop.*` 平台元包与 `AwAppBuilder`，不再要求手写平台工厂；各模板中的 AwAUI 包版本更新到 0.1.3。
- NuGet 发布流程只打包实际发布项目，避免浏览器示例宿主强制要求 `wasm-tools` workload，并把 `AwAUI.Templates` 纳入发布产物。

### 文档

- 入门文档补充桌面平台元包的 `PackageReference` 配置、跨平台引用方式与按 `RuntimeIdentifier` 裁剪依赖图的示例。

## [0.1.2] - 2026-12-08

### 新增

- Shadcn 组件库新增 AI Elements 与 Typography 组件，ShadcnGallery 扩充文档与示例。
- 新增 AwAUI 介绍博客文章与可视化资源。

### 修复

- NuGet 元包不再包含 symbols，依赖版本不再硬编码。
- CI 打包时跳过示例 AOT 编译。

### 性能

- 降低内存占用，优化 CSS、布局、文本、光栅化与 Metal 热路径。
- 缩小 CSS 匹配缓存键体积，索引父类桶，限制 GPU 阴影缓存上限，并支持批量样式覆盖。
- 优化浏览器 WASM 启动速度。

## [0.1.1] - 2026-12-07

### 新增

- 帧快照 API：`UIHost.CaptureSnapshot(...)` 可捕获当前窗口已呈现帧；`UIRoot.CaptureSnapshot(...)` 统一窗口与无窗口宿主入口，并新增 `UIRoot.SnapshotProvider` 供无头测试和自定义渲染集成注入。
- CSS 3D 透视变换、`preserve-3d`、背面剔除与 3D 命中测试。
- 3D 透视层与零拷贝外部 GPU 纹理互操作；Metal、Direct3D 11、Vulkan、OpenGL ES 3 和 WebGL2 后端支持 `PerspectiveQuad`、未预乘图片与外部纹理集成。
- `GpuViewport` 声明式元素、宿主互操作连接与无头 GPU 互操作能力。
- 原生视图宿主、WebView 后端、Vulkan RHI、HarmonyOS 平台与移动端平台后端。
- 导航栈与导航宿主、产品化热重载开发循环、CLI 工具、`dotnet new` 模板与语言服务器。
- 图表、TreeDataGrid、ColorPicker、复杂文本 shaping，以及控件表单上下文和验证契约。
- CSS Grid subgrid、Box Alignment safe/unsafe 与 baseline 修饰符、`interpolate-size`、`calc-size()` 内在尺寸动画、mask shorthand、`@container style()` 查询、内联格式与表格布局、`caret-color`、`background-blend-mode` 和 `background-attachment`。
- Windows、macOS、Linux、浏览器与无头平台的拖放、菜单、托盘、平台设置、输入、IME、无障碍和精确滚动能力。

### 修复

- 渲染后端回退路径中的 `GetFeature<T>()` 防护，并修正 `UIHost` 在创建渲染目标后的 GPU 互操作连接时机。
- Flex stretch 中无法解析的百分比或 `calc()` 交叉尺寸现在按 `auto` 处理。
- 窗口宿主光栅化使用规范化 DisplayList，避免不一致的呈现结果。
- 渲染与图片编码契约及缺失输出细节。
- HarmonyOS 真机 seccomp 导致 `syscall()` 触发 SIGSYS 的问题。
- 编辑器指令一致性、伪元素动画、输入提示和图表在实时 UI 树中的矢量几何渲染。

### 性能

- 优化 3D 透视剔除、GPU pass 提升、SWAR 软件光栅化、Metal/Direct3D 11 shader、`preserve-3d` 分配和 `GpuViewport` 零重绘呈现。
- 优化 CSS 选择器匹配、缓存、自定义属性存储与 Bloom 过滤。
- 采用 C# 15/preview 能力、SIMD 与指针优化，并移除 `netstandard2.0` 目标。
- 避免无障碍语义树在每个布局帧重建；优化不透明填充快速路径、阴影 mask 缓存、滚动 framebuffer blit、内存占用与整体流畅度。

## [0.1.0] - 2026-11-22

### 新增

- 首个公开发布：纯 C# 跨平台自绘 UI 引擎，包含声明式 `.awaui` 组件、标准 CSS、布局、渲染、文本、平台抽象与内建 DevTools。
- 核心运行时包、桌面与无头后端、浏览器支持、标准控件、DataGrid、MVVM、Fluent 主题、Shadcn 组件、Lucide 图标与标记编译器。
- NuGet Trusted Publishing 发布流程与包元数据。

[0.1.4]: https://github.com/AwAUI/AwAUI/compare/v0.1.3...v0.1.4
[0.1.3]: https://github.com/AwAUI/AwAUI/compare/v0.1.2...v0.1.3
[0.1.2]: https://github.com/AwAUI/AwAUI/compare/v0.1.1...v0.1.2
[0.1.1]: https://github.com/AwAUI/AwAUI/compare/v0.1.0...v0.1.1
[0.1.0]: https://github.com/AwAUI/AwAUI/releases/tag/v0.1.0
