<!--
============================================================
微信公众号首发稿配置建议（发布前请删去此注释块）
============================================================

【备选标题（任选其一）】
1. （硬核技术 + 数据震撼 · 推荐）纯 C# 自绘 UI 新物种！AwAUI 首次亮相：7.12 MB 单文件覆盖 7 大平台，原生支持标准 CSS 与 Tailwind v4
2. （架构深度向）零 Skia、零 HarfBuzz、零 XAML：我们如何用 100% 纯 C# 从头写出一个覆盖 7 大平台的现代自绘 UI 引擎？
3. （全端生态向）Windows / macOS / Linux / Android / iOS / 鸿蒙 / Web 全打通！这个纯 C# 跨平台 UI 框架，把渲染器、OpenType 和 Tailwind v4 全自研了
4. （痛点共鸣向）告别 20MB 原生动态库与 XAML 样板！AwAUI 来了：NativeAOT 体积直降 78%，纯 C# 渲染与文本整形实测跑赢 Skia + HarfBuzz

【公众号摘要（建议 50 字内）】
100% 纯 C# 自绘 UI 引擎 AwAUI 正式亮相：7+1 平台含鸿蒙、333 项标准 CSS 与 Tailwind v4、AOT 仅 7.12 MB，深度揭秘其架构与实测性能。

【封面图建议】
比例 2.35:1（900×383），深靛蓝渐变背景，左侧大字“AwAUI · 纯 C# 全平台自绘 UI 引擎”，右侧 3 枚高亮标签：“7+1 全平台含鸿蒙”“标准 CSS + Tailwind v4”“7.12 MB 单文件 AOT”。
============================================================
-->

# 纯 C# 自绘 UI 新物种！AwAUI 首次亮相：7.12 MB 单文件覆盖 7 大平台，原生支持标准 CSS 与 Tailwind v4

如果你用 .NET 做过跨平台桌面或移动客户端，大概率踩过这些经典的坑：

- 只是写一个 **Hello World**，发布出来却动辄 **30 MB 起步**——光 `libSkiaSharp`、`libHarfBuzzSharp` 等 C++ 原生动态库就先吃掉了将近 **20 MB**，还伴随跨平台 ABI、符号冲突与 NativeAOT 裁剪难题；
- 面对冗长的 XAML、`<Style>`、`<Setter>`、`ControlTheme`，不但手写心累，连大语言模型（LLM）写出来的界面也经常因为命名空间和绑定语法报错；
- 想把一套代码同时交付给桌面端、移动端、浏览器（WASM），甚至原生登陆**鸿蒙（HarmonyOS）**，不同平台间的 workload、渲染后端与原生互操作链路割裂严重。

在 **.NET 10 / 11** 已经具备成熟 NativeAOT、`Vector128/256` 硬件 SIMD 内建、`Span<T>` 连续内存与增量源生成器的今天，我们问了自己一个问题：

**能不能彻底抛弃 Skia、HarfBuzz、FreeType 与 XAML，用 100% 纯 C# 从零构建一套更轻、更快、覆盖全平台的现代自绘 UI 引擎？**

今天，**AwAUI** 正式和大家见面。

> **一句话定位 AwAUI**：
> 一个 **100% 纯 C# 实现** 的跨平台自绘 UI 引擎 —— **声明式单文件组件（`.awaui`） + 标准 CSS / Tailwind v4 + 纯 C# 光栅与 GPU 混合渲染器 + 纯 C# OpenType 文本栈 + 内建 F12 DevTools**。

这不是一个只停留在概念 PPT 的玩具，而是一套经过严格架构分层、CI 架构规则守护与真机基准验证的完整工程体系。下面，我们从**全平台零依赖互操作、内核架构与帧管线、标准 CSS 与 Tailwind v4 引擎、纯 C# 渲染与 OpenType 文本栈性能、以及极致轻量化设计**五个硬核维度，一次讲透 AwAUI。

---

## 01｜全平台矩阵与底层“零第三方依赖”互操作

跨平台框架最容易流于表面：桌面端靠第三方壳子、移动端体验将就、鸿蒙与 Web 缺席。AwAUI 从立项第一天起就确定了**「纯 C#」的硬边界**：

- **允许**：直接 P/Invoke 操作系统**原生自带**的底层库（如 `user32`、`d3d11`、`Metal.framework`、`libwayland-client`、`libX11`、`libEGL` 等），以及 Web 侧极简 `JSImport/JSExport` 胶水；
- **禁止**：随框架分发任何自己编译的第三方 C/C++ 原生动态库，禁止运行时依赖外部着色器编译工具链。

![AwAUI 全平台与渲染后端架构全景图](./assets/01-platform-matrix.svg)

基于这一原则，AwAUI 构建了覆盖 **7 大终端平台 + 1 个无头测试平台** 的完整矩阵，且每个平台都做了深度的零冗余底层互操作：

| 平台 | 窗口与系统互操作 | 渲染后端 | 工程亮点 |
|---|---|---|---|
| **Windows** | `AwAUI.Win32`（原生 Win32） | Direct3D 11 / Vulkan / SIMD 软光栅 | 纯 C# **COM 裸 vtable** 直连系统 D3D11、WebView2 Runtime（**不打包 `WebView2Loader.dll`**）与 Media Foundation（`mfplay.dll`） |
| **macOS** | `AwAUI.MacOS`（裸 `objc_msgSend`） | Metal / SIMD 软光栅 | 直接用纯 C# 裸调 AppKit / Metal / WKWebView / AVFoundation，**无需安装 `net-macos` workload**，通用 TFM 直接打出 NativeAOT 单文件 |
| **Linux** | `AwAUI.Wayland` + `AwAUI.X11` | Vulkan / OpenGL ES 3 / SIMD 软光栅 | 内置 **Wayland 协议代码生成器**直连 `libwayland-client` + `wl_shm/EGL`，桌面运行时自动在 Wayland 与 X11 间回退；音视频运行时 `dlopen` 系统 GStreamer 1.0 |
| **Android** | `AwAUI.Android`（`net10.0-android36.0`） | OpenGL ES 3 / Vulkan / SIMD 软光栅 | 基于 `SurfaceView` / EGL，原生打通触摸手势竞技场、惯性滚动、软键盘 IME、拖放与无障碍语义树 |
| **iOS** | `AwAUI.iOS`（`net10.0-ios18.0`） | Metal（`CAMetalLayer`）/ SIMD 软光栅 | 全链路零反射、AOT 优先，深度适配 `UIView`、`AVPlayerLayer` 与 iOS 文本输入法 |
| **HarmonyOS（鸿蒙）** | `AwAUI.HarmonyOS`（NativeAOT + NDK） | OpenGL ES 3 / SIMD 软光栅 | 面向纯血鸿蒙深度适配：ArkTS `Stack { XComponent + Overlay }` 宿主与 **C# NativeAOT 直连 NDK**（`libohweb.so`、`libavplayer.so`）混合架构，纯音频零 NAPI 往返 |
| **WebAssembly** | `AwAUI.Browser`（`net10.0-browser`） | WebGL 2 / SIMD 软光栅 | 全引擎原生支持**单线程完整运行**（无阻塞同步点），缺字时通过 `FontManager.MissingGlyphs` 按需拉取 Web 字体 |
| **Headless（无头）** | `AwAUI.Headless` | SIMD 软光栅 / 离屏目标 | 无需窗口系统即可驱动完整帧管线与像素级黄金图比对，CI 自动化回归测试开箱即用 |

### 按需裁剪的商业级扩展底座（WebView / 音视频 / 零拷贝 3D）

针对真实生产应用的高频刚需，AwAUI 没有把重功能硬塞进核心包，而是在平台层建立了统一的 **`NativeViewHost`** 承载底座，以**独立可选包**的形式提供三大扩展（未引用时 NativeAOT 零残留）：

- **全平台 WebView（`AwAUI.WebView.*`）**：覆盖 Win / macOS / Linux / Android / iOS / 鸿蒙，统一自定义协议拦截、JS 桥接与双工消息；
- **全平台原生音视频（`AwAUI.Media.*`）**：提供 `<Video>` / `<Audio>` 声明式组件与无界面 `AudioPlayer`，内置防 Airspace 遮挡的底部停靠自绘控制条；
- **CSS 3D 透视 & 零拷贝外部 GPU 互操作（`<GpuViewport>` / `AwAUI.GpuInterop.*`）**：通过 `DisplayList` 透视投影图层与跨 API 零拷贝外部表面契约——Windows 走 **DXGI NT Handle + `IDXGIKeyedMutex`**（同时零拷贝接入外部 D3D11 / D3D12 / Vulkan 引擎）、macOS/iOS 走 **`IOSurfaceRef`**、Linux/Android/鸿蒙走 **`dmabuf` / `AHardwareBuffer`**、Web 走同源 Canvas/WebGL 共享，轻松将现有 3D 引擎或游戏视口无缝嵌进 AwAUI 界面。

---

## 02｜架构内核：三道解耦接缝、10 阶段帧管线与 `.awaui` 编译器

把一套 UI 引擎写大很容易，难的是**让它既解耦可替换，又在热路径上保持零冗余开销**。AwAUI 在核心架构中设置了**三道由 CI 架构测试强制守护的硬接缝**：

![AwAUI 三道解耦接缝、帧管线与 CPU/GPU 混合渲染架构图](./assets/05-frame-and-render-pipeline.svg)

### 1. 三道解耦接缝（UI 层永不接触渲染后端）

1. **接缝 ① 录制抽象（`AwAUI.Graphics`）**：`AwAUI.UI`、`AwAUI.Css` 及以上程序集**严禁引用 `AwAUI.Render`**（CI 架构测试直接拦截），UI 层和排版引擎只向 `DrawingContext` 录制与后端无关的逻辑命令；
2. **接缝 ② 二进制 `DisplayList`**：这是 UI 与渲染后端之间唯一的序列化契约。它采用紧凑的二进制流格式（`Header · CommandStream · DataBlob · ResourceTable`），**高频 UI 图元**（`FillRoundRect`、`DrawBorder`、`DrawBoxShadow`、`DrawGlyphRun`、`DrawImage`）**全部独立成码**，后端无需从通用矢量路径里“猜测”这是不是一个圆角矩形即可直接走 GPU SDF 快路径；最常见的纯色画刷直接内联在命令载荷中，零资源表开销；且 `DisplayList` 不编码 DPI 缩放比例，同一份列表可在不同缩放比下无损重放；
3. **接缝 ③ 极简 RHI（`AwAUI.Render.Rhi`）**：刻意做小的 2D 专用图形设备抽象——甚至**不暴露通用 `CreatePipeline` 和 `CreateBuffer`**，管线直接用强类型枚举 + 混合状态表达，实例数据布局作为契约固化，每帧数据统一写入上传环（`Upload(ReadOnlySpan<byte>)`），与平台层仅通过不透明的 `NativeSurface` 衔接。

### 2. 10 阶段增量帧管线 & 空闲零功耗

每一帧由平台 vsync / `CADisplayLink` / `Choreographer` / `requestAnimationFrame` 驱动，顺序流过 10 个阶段：

```text
UI 线程：  ① Input → ② Animate → ③ Build → ④ Style → ⑤ Layout → ⑥ Paint → ⑦ Commit(不可变 SceneFrame)
────────────────────────────────────────── 线程交接边界（WASM 单线程直通） ──────────────────────────────────────────
渲染线程： ⑧ Composite（合成器动画/剔除）→ ⑨ Raster（GPU 合批 / SIMD 光栅）→ ⑩ Present（交换链呈现）
```

每个 CSS 属性都在元数据中显式标注了自己的影响域（`structure / layout / paint / composite / none`）：改一个 `background-color` 不会触发 `Layout`，只滚动列表的帧不会触发布局重算；画面静止且无活动动画时，引擎**完全不请求下一帧，做到空闲 0.00 ms 零功耗**。

### 3. `.awaui` 单文件组件：独立编译器 + 增量 Roslyn 源生成器

AwAUI 默认采用类 Razor 风格的 `.awaui` 单文件组件（标记 + `@code` C# 逻辑 + `<style scoped>` 作用域 CSS），同时也支持 100% 纯 C# 对象初始化器 API，二者产出完全一致的 `Component` 类型，可自由混用：

- **构建期彻底编译为强类型 C#**：独立的 `AwAUI.Markup.Compiler` 搭配增量 Roslyn 源生成器（`AwAUI.Markup.Generator`），在编译期直接生成 `partial class`、作用域 CSS 选择器改写（类似 CSS Modules，支持 `::deep` 穿透）以及组件级的 **`PropsEqual` 记忆化比对代码**；
- **声明式写法，保留树实现**：组件基于 `State<T>` / `Computed<T>`（也提供 `AwAUI.Mvvm` 兼容常规 MVVM）产出轻量描述，由协调器（`Reconciler`，支持 `@key` 稳定复原与查找字典按深度池化复用）增量同步到持久元素树上——调试、过渡动画、焦点管理与无障碍语义全部稳固建立在保留元素树之上；
- **编译期诊断守护**：未知 CSS 属性、非法值、未定义类名均带精准行列号在构建期报错，对人类和 AI 自我纠错都极为友好。

---

## 03｜真·标准 CSS 兼容内核 + 纯 C# Tailwind v4 编译器

为什么 AwAUI 宁愿从头写一套纯 C# CSS 引擎，也不做 XAML 或“类 CSS 魔改语法”？

因为 **W3C 标准 CSS 是全行业开发者和所有大模型最精通的布局与样式语言**。沿用 CSS 样式、ARIA 无障碍语义和 Pointer Events 输入模型，意味着零额外心智负担，以及极高的 AI 代码一次生成通过率。

![AwAUI 标准 CSS 引擎与现代双轨组件生态图](./assets/02-css-architecture.svg)

### 不是“玩具子集”，而是工程化的纯 C# CSS 引擎（`AwAUI.Css` + `AwAUI.Layout`）

- **333 个标准 CSS 属性，唯一事实来源代码生成**：所有属性集中定义在 `Properties.json`（**12 大属性组、71 个枚举、237 个长属性 + 96 个简写属性**），构建期自动生成强类型解析器与计算值结构。`ComputedStyle` 内部按属性组做**写时复制（Copy-on-Write）共享**，布局与绘制阶段全程操作强类型结构体，**彻底零字符串访问**。
- **完整 CSS Cascade 5 级联语义**：严格实现 `UA 普通 < 作者普通 < 内联 < [动画槽] < 作者 !important < 内联 !important < UA !important < [过渡槽] < DevTools 覆盖` 的完整优先级链；跨样式表支持匿名/嵌套 `@layer`、`revert / revert-layer`、带循环依赖检测的 `var(--token, fallback)` 与 `env()`，以及 `:not() / :is() / :where()`、`&` CSS 嵌套和 `::before / ::after / ::marker / ::part()` 伪元素。
- **现代颜色空间与数学函数**：除 `calc / min / max / clamp` 外，已原生支持 `round / mod / rem / abs / sign`、三角与反三角函数、`pow / sqrt / log / exp`，以及 **`oklch / oklab / lab / lch / hwb / color() / color-mix() / light-dark()`** 等现代色彩函数与 `image-set()` 多倍图选择。
- **四重级联性能优化**：
  1. `SelectorIndex` 按最右侧选择器的 class / id / tag 分桶索引，避免全表扫描；
  2. 祖先布隆过滤器（Bloom Filter）快速剪枝后代选择器；
  3. `MatchedCache` 让命中相同规则且父样式一致的元素直接共享同一份 `ComputedStyle`；
  4. `InputGeneration` 全局输入代际号——只要样式表集合与 `@media` 环境未变，全量失效重绘时直接跳过全树级联（Style 耗时降至 **0.00 ms**）。
- **独立布局引擎（`AwAUI.Layout`）**：只依赖 `AwAUI.Foundation`，原生支持 **Flexbox**、**CSS Grid**（`fr`、`auto`、`minmax()`、`repeat()`、显式/隐式轨道，且内置线号 ±10000 与轨道上限防恶意输入爆炸）、**Block / Inline / Table** 与 **`absolute / fixed / sticky`** 定位；同时在控件层提供 `StackPanel`、`Grid`、`DockPanel`、`Canvas` 轻量包装，照顾老桌面开发者习惯。

### 纯 C# 内置 Tailwind v4 编译器 + 双轨组件生态

更进一步，AwAUI 直接用纯 C# 逐函数移植了 **`AwAUI.Tailwind`**（对标 **Tailwind v4.3.5** 输出逐字节一致，且不依赖任何 AwAUI 运行时程序集）：

- 原生支持 `@theme`、`@utility`、`@custom-variant`、`@apply` 与任意值语法；
- 构建期静态扫描 `.awaui` / `.cs` 预编译样式表，Debug 模式可选开启运行时按规则实时补全（官方 `ShadcnGallery` 已内置 Tailwind v4 运行时 Playground）；
- 内建 **`Cn`**（含 `tailwind-merge` 类名冲突消解）与 **`Cva`**（组件变体工厂）。

在此之上，AwAUI 坚持 **「行为原语只写一次」** 的三层架构：底层无样式原语 `AwAUI.Controls.Primitives`（定位算法 Popper 以 **Floating UI 1.7** 为语义基准并做差分测试，内置关闭层栈、焦点作用域、虚拟化与 ARIA 语义），向上衍生出两套干净解耦的成品 UI 栈：

- **Stack A · 经典桌面栈**：`AwAUI.Controls` + `AwAUI.Themes.Fluent`（明/暗/高对比 + 强调色令牌）+ `DataGrid`，沿用 `Content / ItemsSource / SelectedItem / ICommand` 习惯，Avalonia / WPF 团队可平滑迁移；
- **Stack B · 现代 Web 栈（官方推荐）**：`AwAUI.Shadcn`（New York v4，现已覆盖 Dialog、Sheet、Drawer、Command、Combobox、Calendar、Carousel、DataTable、Sonner 等 100+ 源码文件）+ `AwAUI.Tailwind`，**NuGet 包引用与 `awaui add` 源码复制并存**。

感受一下 `.awaui` 单文件组件与 Shadcn + Tailwind v4 的开发手感：

```razor
@* 1. 声明式 .awaui + 作用域 CSS（编译期强类型校验） *@
<div class="card">
    <text class="title">当前计数：@_count.Value</text>
    <Button IsAccent="true" @onclick="() => _count.Value++">点我 +1</Button>
</div>

@code {
    readonly State<int> _count = new(0);
}

<style scoped>
    .card { display: flex; flex-direction: column; gap: 12px; padding: 20px; border-radius: 12px; }
    .title { font-size: 20px; font-weight: 600; }
</style>
```

```razor
@* 2. Shadcn + Tailwind v4 现代表单（与前端和 AI 无缝同频） *@
@using AwAUI.Shadcn

<div class="flex flex-col gap-4 p-6 rounded-xl border bg-card text-card-foreground">
    <Label For="workspace">工作区名称</Label>
    <Input Id="workspace" @bind-Value="_name" />
    <Button Variant="ButtonVariant.Outline" Class="self-end">保存设置</Button>
</div>
```

---

## 04｜纯 C# 自研渲染器与 OpenType 文本栈：凭什么跑赢 Skia + HarfBuzz？

这是技术社区最关心、也最常质疑的问题：**全套光栅化、GPU 管线与 OpenType 复杂文字整形都用纯 C# 写，真能打得过深耕多年的 C++ Skia 和 HarfBuzz 吗？**

我们先揭秘底层算法与工程实现，再亮出同机实测成绩单。

### 1. 纯 C# CPU 光栅器：解析抗锯齿、三档 SIMD 与 0 容差并行条带

- **一码三用，像素级一致**：采用类似 `font-rs / tiny-skia` 的**有符号面积累积解析抗锯齿**（无需超采样，支持 non-zero / even-odd），同一份 CPU 光栅代码同时服务于**纯软件后端、GPU 路径掩码生成、以及字形光栅化**；
- **三档 SIMD 向量化内核**：标量基线 → `System.Numerics.Vector<T>` → `Vector128 / Vector256` 硬件内建（自动命中 x86 SSE/AVX、ARM NEON 与 WASM SIMD），且单元测试强制校验各档输出逐像素一致；
- **不透明渐变快路径 + 16 MiB 行 LRU 缓存**：像素对齐、无遮罩的线性渐变跳过通用混合与面积累加器直接装箱写入，并按色标+逆变换做行级 LRU 缓存——整屏线性渐变填充直接提速 **10.7×**（3.78 ms → **0.35 ms**）；
- **与裁剪无关的光栅坐标系 + 多核条带并行**：光栅累积原点、渐变列下标、盒阴影降采样网格均严格锚定根渲染目标绝对坐标，实现**局部损伤重绘与整帧重绘逐字节 0 容差一致**。基于这一性质，大面积重绘自动按 16 行对齐切成水平条带，由多核线程池并行光栅——1440×920 整帧渲染从串行 0.65 ms 进一步压到 **0.26 ms**，结果与串行逐字节相同！

### 2. GPU 混合渲染管线：单一 Quad 超级着色器 + 解析 SDF，静态帧仅 1~3 次 Draw Call

AwAUI 没有盲目追求依赖 Compute Shader 的全 GPU 路径（那会直接放弃 WebGL 2 与 GLES 3.0 平台），而是针对 UI 场景 95% 以上都是矩形/圆角/边框/阴影/图片/文字的统计特征，打造了极致的**混合渲染管线**：

- **零顶点缓冲的超级着色器**：四边形直接在顶点着色器里通过 `vertex_id` 生成，一套 `Quad` 管线通过逐实例参数覆盖矩形、圆角矩形、描边环、外阴影、内阴影、A8 掩码、图片与四种渐变（纯色/线性/径向/双点锥形）；
- **解析 SDF 抗锯齿与 `erf` 精确盒阴影**：圆角矩形与边框在片元着色器中解析求值；盒阴影直边用 **`erf` 高斯误差函数精确积分**、角带分 12 段积分，**无需任何离屏模糊 Pass**！
- **2048×2048 Skyline 图集 + 极限合批**：任意矢量路径（按内容哈希跨帧缓存）与字形复用 CPU 光栅器生成掩码，装入 2048×2048 A8 Skyline 图集页；只有绑定纹理切换时才断批，**静态应用帧仅需 1~3 次 Draw Call**！

### 3. 纯 C# OpenType + Unicode 18 文本栈：零 HarfBuzz，按页内存映射

- **完整 Unicode 18 基础库（`AwAUI.Unicode`）**：构建期由 UCD 生成紧凑属性表，内置 **UAX #29**（字素簇/单词分段）、**UAX #14**（断行）与 **UAX #9**（双向文本 Bidi），文本排版、CSS 与输入编辑共用；
- **全格式字体解析 + 只读 `MemoryMappedFile`**：`OpenTypeFace` 原生解析 TrueType `glyf`、PostScript **`CFF`**（含中日韩 CID 字体的 `FDArray / FDSelect`）以及 **`CFF2`** 轮廓；系统字体通过 **`MemoryMappedFile` 只读内存映射** 打开，索引阶段只读 `sfnt` 头与 `name` 表，**只有真正用到的字形所在内存页才会驻留物理内存**；
- **纯 C# `OpenTypeShaper`**：参照 HarfBuzz 的 `hb-ot` 模型实现完整 `GSUB / GPOS / GDEF` 查找执行（覆盖阿拉伯文联接上下文、希伯来文、变音标记重排），叠加**逐词整形缓存 + 词边界字距补偿（`GetBoundaryKerning`）**。

### 4. 安全与抗 DoS 工程加固

渲染器同时对不可信输入建立了完整的硬预算（超出不抛异常，统一经 `RenderBackend.Degraded` 按帧去重降级上报）：限制 `DisplayList` 嵌套深度（256）、单帧重放命令数（2²²）、单帧像素工作量（`MaxWorkPerFrame = 2³⁰`）、离屏图层深度（32）、阴影 σ 上限（4096 px，超大模糊自动 1/k 降采样），且所有缓存键采用 **NaN 自等比较 + 每进程随机种子非线性哈希（`KeyHash.Seed`）**，杜绝离线构造哈希碰撞攻击。

---

### 5. 同机真机实测：AwAUI vs Avalonia 12.2.1（SkiaSharp + HarfBuzzSharp）

测试环境：**Apple M5（10 核 / 32 GB）/ macOS / .NET 11.0（TieredPGO）/ Release**，5 轮同机交错运行取中位数：

![AwAUI 与 Avalonia 12.2.1 实测性能对比图](./assets/03-performance-benchmark.svg)

| 测试维度 | 基准场景 | AwAUI | Avalonia 12.2.1 | 对比结果 |
|---|---|---:|---:|---:|
| **交互响应** | Counter 悬停切换 | **0.22 ms** | 1.55 ms | **快 7.1×** |
| **交互响应** | Counter 点击 +1 | **0.48 ms** | 1.25 ms | **快 2.6×** |
| **千行列表** | 编辑单行文本（Memo） | **0.36 ms** | 1.09 ms | **快 3.0×** |
| **千行列表** | 清空并全量重建 1000 行 | **21.22 ms** | 107.78 ms | **快 5.1×** |
| **超大列表** | 10 万行虚拟列表首次挂载 | **1.66 ms** | 3.31 ms | **快 2.0×** |
| **超大列表** | 10 万行虚拟列表单步滚动 | **0.41 ms** | 1.60 ms | **快 4.0×** |
| **键盘导航** | 50 次 Tab 焦点切换 | **2.49 ms** | 34.20 ms | **快 13.7×** |
| **主题切换** | 250 控件明暗主题切换 | **3.77 ms** | 7.73 ms | **快 2.1×** |
| **图形光栅** | 200 个圆角矩形 | **0.23 ms**（SIMD） | 2.00 ms（Skia） | **快 8.9×** |
| **图形光栅** | 整屏线性渐变填充 | **0.17 ms**（SIMD） | 2.52 ms（Skia） | **快 15.2×** |
| **图形光栅** | 50 个盒阴影 | **0.49 ms**（Metal）/ **0.91 ms**（SIMD） | 5.85 ms（Skia） | **快 6.4× ~ 11.8×** |
| **并发动画** | 500 个并发 CSS `@keyframes` | **1.52 ms**（Metal）/ **2.73 ms**（SIMD） | 2.64 ms（Skia） | **Metal 快 1.7×** |
| **文本整形** | 100 段中日韩 CJK 冷整形 | **1.20 ms**（纯 C# OT） | 4.51 ms（HarfBuzz） | **快 3.8×** |
| **文本整形** | 100 段拉丁文冷整形 | **0.68 ms**（纯 C# OT） | 2.25 ms（HarfBuzz） | **快 3.3×** |
| **文本整形** | 50 段双向文本 + Emoji | **0.85 ms**（纯 C# OT） | 1.99 ms（HarfBuzz） | **快 2.3×** |
| **大规模挂载** | 5000 节点首次挂载 | **166.2 ms** | 605.3 ms | **快 3.6×** |
| **MVVM 绑定** | 1000 次属性变更通知 | **0.33 ms** | 0.65 ms | **快 2.0×** |

**为什么纯 C# 能在这么多项目里反超原生 C++ 库绑定？**
本质上，传统托管包装库在 UI 高频小对象操作（画单个圆角、查单个字形、整形短文本、设置裁剪）时，要承受**密集的 P/Invoke 跨边界封送、GC Pin 与 C++ 对象生命周期同步开销**；而 AwAUI 在连续的托管 `Span<T>` 内存里端到端跑通布局、整形、合批与 SIMD 光栅，配合现代 .NET 11 的 TieredPGO 跨层内联与专用 UI 快路径，把硬件算力真正吃在了刀刃上。

> *坦诚说明当前边界：在极简冷启动首个 GPU 上下文初始化（Metal 254 ms vs 软光栅 204 ms）以及未开启组件级 `Memo` 时的全树声明式重建分配上，我们仍有明确优化空间（独立合成器线程与结构体化 Node 池化正在推进中）。完整基准代码与原始 JSON 均可在仓库复现。*

---

## 05｜极致轻量的框架：0 字节原生动态库、全链路 AOT 裁剪与低内存占用

跨平台客户端除了快，更要**轻**——轻到能发一个 7 MB 的绿色单文件，轻到移动端、鸿蒙与 WebAssembly 不为框架本体买单。

![AwAUI 与 Avalonia 发布体积及运行时内存占用对比图](./assets/04-lightweight-footprint.svg)

AwAUI 的“轻”不是靠后期压缩壳，而是从每一行依赖设计抠出来的：

1. **第三方原生动态库直接归零（省下 19.28 MiB）**：不再捆绑 `libSkiaSharp`（14.5 MiB）、`libHarfBuzzSharp`（2.8 MiB）与 `libAvaloniaNative`（2.0 MiB），全部逻辑归入可被 ILC 深度静态裁剪的纯 C# 程序集；
2. **核心零第三方 NuGet 依赖，连 XML 和 WebSocket 都精简自研**：
   - `AwAUI.Svg` **自写安全 XML 子集解析器而不引入 `System.Xml`**（既避免 XXE/实体膨胀漏洞，又砍掉大块 BCL 裁剪体积）；
   - `AwAUI.Diagnostics` 自带轻量 JSON 与 WebSocket 实现，不拉入重型序列化框架；
   - `AwAUI.Desktop` 在**构建期按 `RuntimeIdentifier` 只引用当前目标平台程序集**，Windows 构建产物里压根不会出现 macOS 或 Linux 代码；
3. **CI 强制 `IsAotCompatible=true` & `IsTrimmable=true`**：所有核心程序集零运行时反射，Trim / AOT 警告在 CI 中直接当错误处理；运行时 CSS 解析器与 DevTools 诊断层均受特性开关控制，发布包可一键整块裁掉。

最终落地到实测数据（`osx-arm64`，.NET 11.0）：

- **NativeAOT 体积优化（HelloWorld）**：AwAUI 仅 **7.12 MiB**（单一可执行文件，0 外部 dylib）vs Avalonia **32.28 MiB** —— **体积缩小 78%**；
- **NativeAOT 默认发布（HelloWorld）**：AwAUI **8.12 MiB** vs Avalonia **33.78 MiB** —— **缩小 76%**；
- **框架依赖部署 FDD（HelloWorld）**：AwAUI **4.43 MiB** vs Avalonia **28.43 MiB** —— **缩小 84%**（不到 1/6）；
- **完整控件总览（ControlCatalog）**：哪怕打包全套 Fluent 控件、`DataGrid`、`Charts` 和 `MVVM`，NativeAOT 单文件依然只有 **9.0 MiB**；
- **千行列表稳态内存（S3）**：工作集（Working Set）**105.3 MB** vs Avalonia **187.8 MB**（**省 44%**）；托管常驻堆（Retained Heap）**16.7 MB** vs **45.8 MB**（**省 63%**）。

---

## 06｜内建 F12 DevTools：诊断即数据，本地与远程一套通吃

在传统桌面 UI 框架里，排查“为什么这个按钮歪了 2 像素”或“哪个样式把颜色覆盖了”往往非常痛苦。AwAUI 在设计第一天就把 **「诊断即数据」** 写进了内核：

- `AwAUI.Diagnostics` 只依赖 `AwAUI.Foundation`，定义了 `InspectableTree / StyleInspector / OverlayHost` 抽象接缝；
- CSS 引擎按需产出结构化的 **`StyleMatchRecord`**，精确记录每个元素命中的所有规则（来源、`@layer` 层名、特异性、命中选择器、`@media` 链、样式表与源码行列号）以及每条属性是**生效、被覆盖、无效还是不支持**；
- 调试前端 **`AwAUI.DevTools` 完全用 AwAUI 自己编写**，且只通过 `DevToolsClient`（进程内通道或自带 WebSocket JSON-RPC 协议）与被调试应用通信——意味着**同一套 F12 面板，既能在桌面端弹出独立窗口实时改 CSS、拾取高亮元素，也能跨网络远程调试真机 Android / iOS / 鸿蒙或浏览器里的应用**！

### 3 行命令亲自体验 AwAUI

安装 .NET 11 SDK 后，拉取代码即可在本地体验所有示例与 NativeAOT 单文件打包：

```sh
# 1. 运行最小桌面示例（HelloWorld）
dotnet run --project samples/HelloWorld

# 2. 开启 GPU 加速，体验 Shadcn + Tailwind v4 组件总览与实时 Playground
dotnet run --project samples/ShadcnGallery/ShadcnGallery.Desktop -- --gpu

# 3. 打包 7 MB 级 NativeAOT 体积优化单文件（以 macOS arm64 为例）
dotnet publish samples/HelloWorld -c Release -r osx-arm64 -p:NativeAot=true -p:SizeOptimized=true -o artifacts/hello-aot
```

---

## 写在最后

用 100% 纯 C# 从零打通 **7+1 全平台（含鸿蒙）、333 项标准 CSS 与 Tailwind v4、自研 CPU SIMD + GPU SDF 混合渲染器、纯 C# OpenType + Unicode 18 文本栈、以及全平台 WebView / 音视频 / 零拷贝 3D 互操作**，是一条极具挑战但也极具长期价值的硬核路线。

AwAUI 目前已跑通核心全链路并进入持续打磨组件库、多端真机验证与工具链完善的快车道。

**接下来的硬核技术连载预告，本公众号将逐篇拆解源码细节：**
1. 《零 Skia 的底气：纯 C# 解析抗锯齿、三档 SIMD 与 0 容差并行条带光栅揭秘》
2. 《单 Quad 超级着色器 + `erf` 精确阴影：AwAUI 如何做到静态帧 1~3 次 Draw Call？》
3. 《用纯 C# 写完 OpenType `GSUB/GPOS` + `CFF2`：我们如何跑赢 HarfBuzz？》
4. 《当 .NET 遇上纯血鸿蒙：NativeAOT + NDK + `XComponent` 混合架构实践》
5. 《告别 XAML：如何在 C# 里实现 CSS Cascade 5 与 Tailwind v4 编译器？》

如果你也是 .NET 跨平台开发者、对图形渲染与 UI 引擎底层感兴趣，或者正在寻找更轻、更快、对 AI 友好的客户端方案——

**欢迎点个「赞」和「在看」，转发给身边的 .NET 与图形学伙伴！**
你最想先看哪一篇底层源码拆解？或者最关心哪个平台的落地进度？**欢迎在评论区留言告诉我们！**

---

### 加入技术交流群

欢迎扫码加入 **QQ 交流群（群号：`922379598`）**，与 AwAUI 作者及更多 .NET 跨平台 UI 开发者一起交流架构设计、试用反馈与生态共建：

![加入技术交流群（群号 922379598）](./assets/qq-group-qr.jpg)
