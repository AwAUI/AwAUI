一周前，我们在社区首次介绍了 **[AwAUI](https://github.com/AwAUI/AwAUI)** —— 一个 100% 纯 C# 实现、零 Skia / 零 HarfBuzz / 零 XAML、7.12 MiB 单文件 NativeAOT 覆盖 7+1 平台（Windows / macOS / Linux / Android / iOS / HarmonyOS / WebAssembly + Headless）的现代自绘 UI 引擎。

过去 7 天（12 月 7 日 → 12 月 14 日），我们以极高节奏连续发布了 **13 个版本（`v0.1.2` → `v0.2.10`）**。除了在性能热路径上继续深挖之外，这 7 天最重要的里程碑是把“核心引擎”真正补全为一套**完整的 .NET 跨端客户端开发生态**：

- **全链路热路径性能重构**：千行列表修改 CSS 变量重算元素 **1,001 → 11（-98.9%）**；**10,101 节点全量重排 1.13 ms（约 1 B 分配）**；新增 `[State]` / `[Motion]` 源生成器与 56B `VisualSlotTable` 实现 **60–120Hz 动效零重建**；`KeyframeRecalc` 提速 **5.47×**；全平台触控板手势与原生回弹落地。
- **三大主流 IDE 官方插件全线齐发**：**VS Code（兼容 Cursor / Windsurf）、Visual Studio 2022/2026、JetBrains Rider** 共享一套统一纯 C# 后台引擎，提供 Roslyn + CSS4 + Tailwind v4 智能感知、无头实时交互预览，以及 **CSS ~10 ms / `.awaui` ~70 ms 状态零丢失 F5 热重载**。
- **AI Agent CLI 实时调试闭环**：新增 `awaui agent init`、`awaui dev --agent` 与 `awaui debug`（`snapshot` / `inspect` / `verify` / `screenshot`），让 Claude Code / Codex 能读取运行中应用的元素树与计算样式，在热更新后自动断言并截图验收，彻底告别“盲写 UI”。
- **AwAUI 生态全面成型**：官方项目模板扩充升级至 **10 套**（含一键按需勾选 5 端的 `awaui-cross` 与 `WorkspaceApp.NetWasm`）；旗舰组件库 **`AwA.Arc` 推出 62 个模块化 NativeAOT 包**（153 个页面 Block、51+ AI 交互组件、StreamMark 流式 Markdown、Monaco 级纯 .NET 代码编辑器 + LSP、终端、PDF、3D 等）；并已原生自举出桌面代码编辑器 **`AwA.Code`**。

![AwAUI 一周连发 13 版封面全景](./assets/00-cover.png)

下面按工程模块展开，给出具体的底层架构改动、可复现的实测数据与上手命令。

---

## 一、一周 13 版性能深潜：从样式增量失效到 120Hz 零重建合成槽

从 `v0.1.5` 到 `v0.2.10`，AwAUI 针对真实复杂应用中最常遇到的性能瓶颈——**局部主题/变量变更扩散、大规模布局重排 GC 抖动、高频动画触发组件重建、以及大列表滚动复用**——做了一轮全链路热路径改造。

![AwAUI 一周十三版全链路性能进化全景](./assets/01-performance-evolution.png)

### 1. CSS 自定义属性增量失效：千行改色重算 1,001 → 11（-98.9%）

在传统样式系统里，修改父容器上的一个 CSS 自定义属性（如主题强调色 `--accent`）往往会触发整棵子树重新级联。在 `v0.2.10` 中，我们为 CSS 引擎加入了**自定义属性依赖追踪、增量失效与稀疏脏路径**，并同步优化了 `CustomPropertyMap` 父链拍平、`MatchedCache` 扩容重哈希与零副作用短路的 `ComputedStyle.ValueEquals`。

我们在同一套单元测试用例（`AwAUI.UI.UnitTests`，Release / `net11.0`，1,000 行文本节点中每 100 行引用一次 `--a`，共 10 行）下，对 `v0.2.0` 与 `v0.2.10` 做了同机对照：

| 对比指标（千行列表修改 `--a` 颜色变量） | AwAUI 0.2.0 (`4f7e553`) | AwAUI 0.2.10 (`372df35`) | 变化 |
|---|---:|---:|---:|
| **样式重算元素数（`StyledElements`）** | 1,001 | **11** | **减少 98.9%** |
| **是否触发布局（`LayoutRan`）** | `false` | **`false`** | 零多余重排 |
| **1,000 行最终计算颜色逐行断言** | 1000 / 1000 通过 | **1000 / 1000 通过** | 渲染结果 100% 一致 |

11 个重算元素 = 定义变量的列表容器本身（1 个）+ 真正引用该变量的 10 行；中间 990 行全部精准跳过。

### 2. 布局引擎零拷贝与栈上分配：10,101 节点重排 1.13 ms、约 1 B 分配

当窗口尺寸变化、无法跳过布局重排时，`v0.2.10` 从三个方向压低布局计算与 GC 压力：

1. **`LayoutEngine.GetEffectiveChildren` 零拷贝快路径**：容器内无 `display: none/contents` 且无非零 `order` 时，直接沿用原有序子元素列表，跳过临时列表租借与二次排序扫描；
2. **2 次幂分桶池 + `stackalloc` 栈上计算**：Flex/Grid 消除 `NoWrap` 大列表 LOH 分配；CSS Grid 与 Table 改用 `stackalloc` 与 64 位打包无闭包排序，`GridAndTableRelayout` 总托管分配直降 **78.2%**，**Gen0 GC 归零**；
3. **`LayoutMapper.Map` 单次分配构造**：消除此前 2–4 次约 600 B 的 `with` 结构体复制，配合 512×2 布局样式共享表，将万节点全量重排托管分配压至约 **1 B**。

同机 BenchmarkDotNet 实测（Apple M5 / macOS / `.NET 11` / Release，3 轮预热 + 15 轮测量，模拟文本测量、仅计布局耗时）：

| 基准场景 | 节点规模 / 结构 | 窗口宽度切换 | 平均重排耗时 |
|---|---|---|---:|
| `FullRelayout10k` | 10,101 个 Flex 节点（50 分区 × 4 行 × 49 文本 + 容器） | 1400 ↔ 1500 px | **1.13 ms**（`1127.4 ± 50.09 μs`） |
| `GridAndTableRelayout` | 25 个 CSS Grid + 25 张 Table | 1200 ↔ 1480 px | **0.288 ms**（`288.0 ± 16.00 μs`） |

可在仓库 `tests/AwAUI.Performance` 中直接复现：

```bash
dotnet run -c Release -f net11.0 --project tests/AwAUI.Performance -- --filter '*FullRelayout10k*' '*GridAndTableRelayout*'
```

### 3. `[State]` / `[Motion]` 源生成器 + 56B `VisualSlotTable`：60–120Hz 动效零重建

在 `v0.2.5` 中，我们新增了 `ReactiveMembersGenerator` 源生成器与高频视觉管线（`design/39`）：

- **`[State]`**：同时支持 C# 13/14 `partial` 属性与传统字段，Props 载体零堆分配，依赖追踪槽位惰性分配，且即使为 `public` 也不会被组件胶水生成器误判为 Props；
- **`[Motion]`**：专用于 60–120Hz 高频视觉状态（位移、缩放、旋转、不透明度）。写入走极轻直连通道，原地更新 L1 Cache 友好的 **56 字节 blittable `VisualSlotTable` 间接合成槽**，渲染后端回放 `DrawOp.PushVisualSlot` 时按槽位下标 `O(1)` 读取——**整个动画过程绝不触发组件 `Build()`、CSS 级联与布局重算**；
- 内置 VSync `MotionEngine`，自动生成零分配伴生值类型控制器（如 `OffsetXMotion`），内置弹簧（`SpringConfig.Snappy / Smooth / Bouncy / Stiff / Gentle`）、衰减与缓动求解器。

```csharp
public partial class TaskDrawer : Component
{
    [State] private TaskItem? _selected;

    // 写入直连 56B VisualSlotTable，0 Build / 0 CSS / 0 Layout
    [Motion] private float _offsetX = 320f;

    public void Open(TaskItem item)
    {
        _selected = item;
        OffsetXMotion.SpringTo(0f, SpringConfig.Snappy);
    }
}
```

配合全新 **`VirtualizerRecyclingPool`**，`ItemsRepeater` 在长列表滚动换页时以 `SlotKey` 复用既有元素与组件实例，仅更新行数据与视觉偏移。

### 4. C# 15 零装箱、GPU/SIMD 热路径与跨平台触控板手势

- **动画与光栅零装箱（C# 15 `[Union]`）**：`AnimatedValue` 与 `Paint` / `PaintSource` 升级为寄存器友好型 `[Union] readonly struct`，`KeyframeRecalc` 提速 **5.47×**（分配减少 **79.1%**），`TransitionToggle` 提速 **39.0%**；`GradientsFrame` 每帧 56 KB 托管分配压降至 **~0 B**；
- **渲染器与 SIMD 优化**：根 `DisplayList` 双缓冲 + 实心不透明矩形快速路径；彻底消除 GPU 嵌套圆角裁剪 LOH 内存抖动；4 档 SIMD/标量混合内核统一预乘（每像素省 3 次乘法且逐位一致）；`DataGrid` 重做选区与排序热路径；
- **跨平台触控板手势（`v0.2.10`）**：新增捏合缩放（`@onpinch`）、旋转（`@onrotate`）、智能缩放（`@onsmartmagnify`），原生接入 **macOS 橡皮筋越界回弹**、**Win32 `DirectManipulation`**、Wayland、Browser、iOS 与鸿蒙输入映射。

---

## 二、三大主流 IDE 官方插件全线齐发：一套后台三引擎，能力 100% 对齐

从 `v0.2.0` 到 `v0.2.9`，AwAUI 完成了对 **VS Code（兼容 Cursor / Windsurf）、Visual Studio 2022/2026、JetBrains Rider** 三大主流 .NET IDE 的官方插件覆盖。

为了避免三端体验割裂，我们采用**「三端轻量壳 + 一套统一纯 C# 后台三引擎」**的架构：

![AwAUI 三大 IDE 官方插件与统一后台三引擎架构图](./assets/02-ide-tooling-architecture.png)

1. **`AwAUI.LanguageServer`（LSP 3.17）**：在 `.awaui` 单文件内同时融合 **Roslyn 增量 C# 语义分析**、**333 项标准 CSS4 补全与文档色盘**、**Tailwind v4 类名补全与悬停展开**，支持组件 `enum/bool` 属性值补全、本地 `<style>` `.class` 补全、跨文件 Go-to-Definition、双向重命名与实时诊断；
2. **`AwAUI.PreviewWorker`（无头交互式实时预览）**：直接由纯 C# SIMD `HeadlessPlatform` + `SoftwareRenderBackend` 驱动，**未保存缓冲即可即时热渲染**，支持真实鼠标点击/滚轮/键盘交互转发、Dark / High Contrast / RTL / DPR 一键切换、Inspect 盒模型溯源跳转代码行，以及 `[AwAuiPreview]` 多变体与 Live Props 调参；
3. **`AwAUI.HotReload.Agent`（F5 调试期热更新）**：通过 `DOTNET_STARTUP_HOOKS` 零依赖自动注入调试进程（兼容 `net10.0` / `net11.0`），基于 `[UnsafeAccessor]` 与可回收 `AssemblyLoadContext` 实现双通道热补丁——**纯 CSS 约 10 ms 直推替换，`.awaui` 组件约 70 ms 状态零丢失热替换**；在 Release / NativeAOT 下由 `HotReloadFeature.IsEnabled` 门控完整裁剪，发布包 0 字节残留。

| IDE | 获取渠道 / 标识符 | 特色集成 |
|---|---|---|
| **VS Code / Cursor / Windsurf** | VS Marketplace (`awaui.awaui-vscode`) / Open VSX | 侧边分屏交互预览、F5 一键热重载、完整语义高亮 |
| **Visual Studio 2022 / 2026** | VS Marketplace (`awaui.AwAUI-VisualStudio`) | 原生编辑器集成、独立可停靠预览窗（可拖至副屏） |
| **JetBrains Rider (2025.1+)** | JetBrains Marketplace (`com.awaui.rider`) | 原生 HTML/CSS/C# 词法高亮、Split Editor 预览、多目标导航 |

> 插件市场直达、跨平台独立 LSP 离线包与 SHA-256 校验统一发布在 **[AwAUI 生态中心（awaui.com/ecosystem）](https://awaui.com/ecosystem)**。

---

## 三、新增 Agent CLI 调试闭环：让 Claude Code / Codex 真正“看见并验收”桌面 UI

用 AI 编程助手写桌面客户端一直有个痛点：**AI 改完代码只能盲猜效果**，样式是否生效、字体是否对得上、布局有没有溢出，全靠开发者手动编译截图再贴回对话。

`v0.2.9` 起，AwAUI CLI 原生引入了 **Agent 实时调试闭环**，为编程助手提供结构化元素树、精确计算样式、热更新等待与截图验收能力：

![AwAUI AI Agent CLI 实时调试与自动验收闭环图](./assets/03-agent-debug-loop.png)

### 快速接入与完整工作流

```bash
# 1. 为 Codex / Claude Code 安装项目级 awaui-debug 技能，并注入性能护栏规则（AGENTS.md / CLAUDE.md）
awaui agent init

# 2. 启动带本地调试管道的热更新会话（仅当前用户命名管道，无外部暴露）
awaui dev --agent samples/TodoApp

# 3. Agent 在另一终端抓取结构化元素树快照与窗口 revision 版本号
awaui debug snapshot --project samples/TodoApp

# 4. 读取目标元素的逻辑像素尺寸与最终计算样式
awaui debug inspect '.title'

# 5. Agent 修改 .awaui / .awaui.css 触发热更新后，在同一窗口等待新帧并断言 + 截屏验收
awaui debug verify '.title' --since <revision> --expect 'font-size=30px' --screenshot
```

我们在 `TodoApp` 上做过对照验证：要求把 `.title` 改为 `30px` 但故意写成 `28px`，虽然热更新立即生效，但 `awaui debug verify` 实测计算样式不匹配直接返回非零退出码拦截；补回那 `2px` 改为 `30px` 后，同一窗口新帧落地立即返回 `0` 并产出最新 PNG 截图。

同时，`awaui agent init` 写入的 `AGENTS.md`（与站点 `/llms/rules.txt` 同步）内置了 AwAUI 官方性能护栏，主动引导 AI 优先使用 `[State]` / `[Motion]`、`ItemsRepeater` 虚拟化与样式共享，避免 AI 写出低效 UI 代码。

---

## 四、AwAUI 生态全面成型：10 套模板、62 包 AwA.Arc 与自举代码编辑器 AwA.Code

这 7 天里，AwAUI 的外围生态也同步补齐了从脚手架、组件设计体系到专业生产力应用的完整拼图：

![AwAUI 全栈开发生态全景图](./assets/04-ecosystem-panorama.png)

### 1. 10 套官方项目模板全升级（含 `awaui-cross` 一键多端）

`v0.2.10` 将全部模板升级至 GPU 优先渲染与 `[State]` / `[Computed]` 新范式，并通过统一 `TemplateProcessor` 使 `awaui new` 与 `dotnet new` 共享条件裁剪逻辑：

- **`awaui-cross`（全新）**：一套共享 UI 代码，按需通过 `--desktop` / `--browser` / `--ios` / `--android` / `--harmony` 与 `--ui` / `--mvvm` / `--tests` 组合生成多端头项目；
- **`awaui-shadcn` / `awaui-mvvm` / `awaui-csharp` / `awaui-lib`**：覆盖现代 Tailwind + Shadcn、传统 MVVM、纯 C# 无标记写法与团队组件库封装；
- **`WorkspaceApp.NetWasm` 同源验证**：官方工作台示例在桌面端零 WebView（连内建 F12 调试面板也是 AwAUI 自己写的），同时新增 `.NetWasm` 入口——同一套界面既能原生桌面交付，也能直接编译跑进浏览器。

### 2. 旗舰组件生态 `AwA.Arc`（62 个模块化 NativeAOT 包）

在框架内建的 **Fluent 经典桌面栈（含双层 `AwAUI.Canvas2D` / `AwAUI.Charts`）** 与 **1:1 Shadcn/ui v4 + 纯 C# Tailwind v4**（在线展馆：[awaui.com/shadcn/](https://awaui.com/shadcn/)）之上，旗舰生态组件库 **`AwA.Arc`**（在线展馆：[awaui.com/arc](https://awaui.com/arc)）已提供 **62 个独立模块包**（全部 `net10.0;net11.0`，`IsAotCompatible=true` & `IsTrimmable=true`，零运行时反射）：

- **色彩与动效底座**：OKLCH / OKLab 感知色彩与 10 阶动态调色板、物理弹簧求解器与手势物理（`RubberBand` / `MomentumProjector`）；
- **组件与整屏体系**：120+ 核心与 Pro 控件、70 个动效交互组件、36 个 44px 触控优先移动端组件、**153 个页面级 Block 与整屏模板**；
- **AI 原生与流式文档**：51+ AI Agent 交互组件（`ToolCall`、`AgentTimeline`、`ReasoningBlock`、`ModelArena` 等）、完整 **A2UI 1.0** 协议渲染器，以及零浏览器依赖的 **`StreamMark` 流式 Markdown 引擎**（原生支持 Mermaid 矢量图、LaTeX 数学公式与 TextMate 语法高亮）；
- **重型生产力控件**：基于 Piece-Tree 的纯 .NET **Monaco 级代码编辑器 + LSP 客户端**（含 89 种 Monarch 语言高亮）、IDE 级 **Dock 停靠布局**、**Ribbon**、**Workflow 节点画布**、电子表格级 **DataGrid**，以及 **Terminal 终端（含纯托管 VT100/ANSI）、PDF、音视频与纯托管 3D 引擎（glTF / PBR / Draco / KTX2）**。

下图为纯 C# AwAUI 引擎直接渲染的 **`WorkspaceApp`** 与 **`AwA.Arc` 组件实景**（数据表格、折线图、代码编辑器、终端，全程无 WebView）：

![纯 C# 原生渲染实景：WorkspaceApp 与 AwA.Arc 展馆](./assets/05-real-apps-showcase.png)

### 3. 原生自举验证：`AwA.Code` 桌面代码编辑器

为了在真实重负载下检验引擎与 `AwA.Arc`，我们已经基于 **AwAUI + AwA.Arc** 构建了原生桌面代码编辑器 **`AwA.Code`** —— 支持本地工作区目录树、`Cmd/Ctrl+P` 快速文件检索、命令面板、多标签左右/上下拖拽分屏（共享 `EditorDocument` 文本与撤销栈，光标与滚动独立），以及保存时外部修改的只读 Diff 冲突对比。

---

## 五、3 分钟上手体验 & 相关资源

安装 **.NET 11 SDK** 后，即可在本地快速体验最新 `0.2.10`：

```bash
# 1. 安装官方模板并一键创建桌面 + 浏览器跨端工程
dotnet new install AwAUI.Templates
dotnet new awaui-cross -n MyStudio --desktop --browser

# 2. 或克隆仓库，运行暗色工作台并体验内建 F12 DevTools
git clone https://github.com/AwAUI/AwAUI.git
cd AwAUI
dotnet run --project samples/WorkspaceApp/WorkspaceApp.Desktop -- --dark --devtools

# 3. 为 Codex / Claude Code 一键接入实时 UI 调试闭环
awaui agent init
```

### 官方链接汇总

- **AwAUI 官网与文档**：[https://awaui.com](https://awaui.com)
- **IDE 插件与生态中心**：[https://awaui.com/ecosystem](https://awaui.com/ecosystem)
- **Shadcn v4 在线展馆 & Tailwind Playground**：[https://awaui.com/shadcn/](https://awaui.com/shadcn/)
- **AwA.Arc 62 包组件展馆**：[https://awaui.com/arc](https://awaui.com/arc)
- **GitHub 开源仓库**：[https://github.com/AwAUI/AwAUI](https://github.com/AwAUI/AwAUI)

---

### 交流与共建

如果你对纯 C# 跨平台自绘 UI、.NET 11 / C# 15 底层性能优化、IDE 工具链或 AI 协同客户端开发感兴趣，欢迎到 GitHub 点个 Star、提 Issue，也欢迎扫码加入 **QQ 技术交流群（群号：`922379598`）** 一起交流讨论：

![加入技术交流群（群号 922379598）](./assets/qq-group-qr.jpg)
