# 纯 C# 跨端 UI 进化太猛！AwAUI 一周连发 13 版：三大 IDE 插件齐发、AI 闭环调 UI，62 包生态全面落地

一周前，我们首次发布了 **AwAUI**——一个 100% 纯 C# 实现、零 Skia / 零 HarfBuzz / 零 XAML、7.12 MiB 单文件 NativeAOT 覆盖 7+1 平台的自绘 UI 引擎。

文章发出后，社区最集中的追问只有四个：

- **性能还能不能继续压榨？** 真实业务里的万节点重排、高频动画、局部改色和大数据列表扛得住吗？
- **IDE 工具链什么时候跟上？** 写 `.awaui` 和 CSS 能不能像现代前端一样有智能提示、实时预览和 F5 热重载？
- **都说对 AI 友好，能不能更进一步？** 让 Claude Code / Codex 写完界面后，自己看效果、自己改、自己验收？
- **生态组件够不够用？** 除了基础控件，做真实生产力桌面软件和 AI 应用有没有现成积木？

**过去 7 天（12 月 7 日 → 12 月 14 日），AwAUI 一口气连发 13 个版本（`v0.1.2` → `v0.2.10`），把这四个问题一次性交出了工程级答卷：**

> **7 天核心进化速览：**
> 1. **全链路性能暴走**：千行列表改色重算元素从 **1001 → 11（-98.9%）**；**10,101 节点全量重排 1.13 ms（约 1 B 分配）**；全新 `[State]` / `[Motion]` 源生成 + 56B 合成槽，实现 **60–120Hz 动效零重建**；动画重算提速 **5.47×**，跨平台触控板手势与橡皮筋回弹全面上线。
> 2. **三大主流 IDE 官方插件全线齐发**：**VS Code（含 Cursor/Windsurf）、Visual Studio 2022/2026、JetBrains Rider** 全部配齐——统一 Roslyn + CSS4 + Tailwind v4 语言服务、**无头交互式实时预览**、**CSS ~10 ms / 组件 ~70 ms 状态零丢失热重载**。
> 3. **业界领先的 AI Agent 调试闭环**：新增 `awaui agent init` 与 `awaui dev --agent` / `awaui debug` 命令行套件，让编程助手能够**启动活应用 → 读元素树与计算样式 → 热更新 → 自动截图与精准断言验收**，彻底告别“盲写 UI”。
> 4. **AwAUI 完整生态全景成型**：官方项目模板扩充至 **10 套**（含一键勾选 5 端的 `awaui-cross`）；旗舰组件生态 **`AwA.Arc` 推出 62 个 NativeAOT 模块包**（153 个页面 Block、51+ AI 交互组件、Monaco 级代码编辑器 + LSP、流式 Markdown、终端、3D）；并已原生自举出桌面代码编辑器 **`AwA.Code`**。

下面，我们用实测数据、架构图与真实运行画面，带你一次看透 AwAUI 这 7 天的硬核进化。

---

## 01｜七天十三版性能深潜：把“不必要的算力”砍到极致

衡量一套 UI 引擎是否成熟，不能只看静止画面，更要看**用户真正操作起来时，引擎少做了多少无用功**。从 `v0.1.5` 到 `v0.2.10`，我们对样式级联、布局、响应式状态、动画管线与光栅渲染做了一次彻头彻尾的热路径重构。

![AwAUI 一周十三版全链路性能进化全景](./assets/01-performance-evolution.png)

### 1. 千行列表改一个颜色，样式重算从 1001 降到 11（-98.9%）

设想一个真实的任务管理看板：列表里有 **1,000 行数据**，其中每隔 100 行有一条引用了 `--accent` 强调色变量（共 10 行）。现在你修改一次 `--accent` 的色值，引擎需要重算多少个元素？

我们把 12 月 11 日的 `v0.2.0` 与 12 月 14 日的 `v0.2.10` 放在同一套单元测试环境下对照实测：

| 对比指标（千行列表修改 `--accent` 变量） | AwAUI 0.2.0 | AwAUI 0.2.10 | 变化 |
|---|---:|---:|---:|
| **触发样式重算的元素数** | 1,001 个 | **11 个** | **减少 98.9%** |
| **是否触发额外布局（LayoutRan）** | 否 | **否** | 零多余重排 |
| **1,000 行最终颜色逐行核对** | 1000 / 1000 通过 | **1000 / 1000 通过** | 画面完全一致 |

为什么新版是 **11 个**？因为定义变量的列表容器本身算 1 个，其余 10 个恰好是真正引用了 `--accent` 的那 10 行。`v0.2.10` 引入了**CSS 自定义属性增量失效与稀疏脏路径**：引擎会精准追踪每个变量的消费者，直接从第 1 行跳到第 101 行，把中间 990 个无关节点全部跳过。

### 2. 万节点重排 1.13 ms、接近零分配，Flex/Grid 栈上加速

如果窗口宽度真的发生变化、躲不过全树重排呢？

在 **10,101 个布局节点**（50 个分区 × 4 行 × 49 个文本节点 + 容器）的极端场景下，反复切换窗口宽度（1400 ↔ 1500 px），`AwAUI 0.2.10` 单次全量重排平均耗时仅 **1.13 ms**（25 个网格 + 25 张表格复合重排仅 **0.288 ms**）：

- **`LayoutEngine` 零拷贝快路径**：无 `display: none/contents` 且无非零 `order` 时，直接沿用原有序子元素列表，跳过临时列表租借与二次排序扫描；
- **2 次幂分桶数组池 + `stackalloc` 栈上计算**：CSS Grid 与 Table 消除内部临时数组与闭包委托分配，`GridAndTableRelayout` 总托管分配直降 **78.2%**，**Gen0 GC 归零**；
- **`LayoutMapper` 单次构造 + 共享表扩容**：消除每次映射 2–4 次约 600 B 的 `with` 结构体复制，万节点重排托管分配压到约 **1 B** 级别。

> *测试边界说明：布局基准运行于 Apple M5 / macOS / .NET 11（BenchmarkDotNet 3 轮预热 + 15 轮测量），使用模拟文本测量，仅统计布局耗时，不含真实字体排版与屏幕呈现；千行改色对照为 Release 模式逐行颜色断言实测。*

### 3. 全新 `[State]` / `[Motion]` 源生成 + 56B 合成槽：60–120Hz 动效零重建

以往做客户端界面，最容易卡顿的场景是**高频动画与跟手交互**：比如侧边栏滑入、卡片拖拽、弹性缩放——里面的文字一个字都没变，却因为状态变化导致组件每帧重建、重算 CSS、重排布局。

`v0.2.5` 推出的全新响应式与高频视觉管线彻底改写了这一路径：

```csharp
public partial class TaskDrawer : Component
{
    // 普通业务状态：源生成器零堆分配 Props 载体 + 惰性依赖追踪
    [State] private TaskItem? _selected;

    // 高频视觉状态：写入直连 56B VisualSlotTable，0 Build / 0 CSS / 0 Layout！
    [Motion] private float _offsetX = 320f;

    public void Open(TaskItem item)
    {
        _selected = item;
        // 内置 VSync 弹簧引擎（预置 Snappy / Smooth / Bouncy / Stiff / Gentle）
        OffsetXMotion.SpringTo(0f, SpringConfig.Snappy);
    }
}
```

`[Motion]` 会在编译期自动生成零分配值类型控制器，写入时直接更新 L1 Cache 友好的 **56 字节 `VisualSlotTable` 间接合成槽**，渲染后端按槽位下标 `O(1)` 回放变换、裁剪与不透明度——**整个 120Hz 动画过程绝不触发 `Build()`、CSS 级联或布局重算**！配合全新 **`VirtualizerRecyclingPool`**，长列表滚动换页直接复用既有元素实例，只更新行数据与视觉偏移。

### 4. GPU、SIMD、动画与触控板手感全面打磨

- **CSS 动画与画笔零装箱**：借助 C# 15 `[Union]` 结构体，`KeyframeRecalc` 提速 **5.47×**（分配减少 **79.1%**），`TransitionToggle` 提速 **39.0%**；`GradientsFrame` 每帧 56 KB 托管分配压降至 **~0 B**；
- **渲染器硬核减负**：根 `DisplayList` 改为双缓冲 + 实心不透明矩形直通快路径；彻底消除 GPU 嵌套圆角裁剪的 LOH（大对象堆）内存抖动；4 档 SIMD 混合内核统一预乘，每像素再省 3 次乘法；
- **原生级触控板手势（`v0.2.10`）**：新增跨平台捏合缩放（`@onpinch`）、旋转（`@onrotate`）、智能缩放（`@onsmartmagnify`），深度接入 **macOS 橡皮筋越界回弹**、**Win32 `DirectManipulation`**、Wayland、Browser、iOS 与鸿蒙输入映射。

---

## 02｜三大主流 IDE 官方插件全线齐发：实时交互预览 + 毫秒级 F5 热重载

引擎再快，如果写代码没有趁手的 IDE 支持，开发体验依然会打折扣。这几天，**VS Code（兼容 Cursor / Windsurf）、Visual Studio 2022/2026、JetBrains Rider** 三大主流 .NET 开发工具的 AwAUI 官方插件已全线发布！

更重要的是，我们没有为三个编辑器写三套割裂的解析器，而是构建了**「一套统一纯 C# 后台三引擎，三端 IDE 能力 100% 对齐」**的架构：

![AwAUI 三大 IDE 官方插件与统一后台三引擎架构图](./assets/02-ide-tooling-architecture.png)

### 1. `AwAUI.LanguageServer`（统一 LSP 3.17）：C# + CSS4 + Tailwind v4 三合一智能感知

- 在同一个 `.awaui` 单文件里，同时驱动 **Roslyn 增量 C# 语义分析**、**333 项标准 CSS4 补全与文档色盘**，以及 **Tailwind v4 类名补全、悬停展开与冲突检查**；
- 支持组件标签与属性 `enum / bool` 值补全、本地 `<style>` `.class` 补全、跨文件转到定义（Go-to-Definition）、双向安全重命名与实时红线诊断。

### 2. `AwAUI.PreviewWorker`（无头实时交互预览）：不只是静态图，能直接点、能调参！

- 底层直接由 AwAUI 自己的纯 C# SIMD `HeadlessPlatform` + `SoftwareRenderBackend` 驱动，**不需要启动完整应用，也不需要等待重新编译**；
- 编辑 `.awaui` 或 `.awaui.css` 时，**连文件都不用保存**，侧边分屏预览就会即时热刷新；
- 支持**真实鼠标点击、滚轮滚动与键盘输入转发**，内置亮暗色 / 高对比 / RTL / 多档 DPR 切换、Inspect 盒模型点击溯源跳转代码行，以及 `[AwAuiPreview]` 多变体与 Live Props 实时调参。

### 3. `AwAUI.HotReload.Agent`（F5 调试期热更新）：纯 CSS ~10 ms，组件 ~70 ms 且状态不丢

- 通过 `DOTNET_STARTUP_HOOKS` 零侵入自动注入调试进程，配合 `[UnsafeAccessor]` 与可回收 `AssemblyLoadContext`；
- **双通道热替换**：改 CSS 走样式表直推，约 **10 ms** 生效；改 `.awaui` 结构或代码走热补丁编译，约 **70 ms** 生效，且**当前页面上的 `State<T>` 状态与输入内容全部保留不丢失**；
- 在 Release 与 NativeAOT 构建下受 `HotReloadFeature.IsEnabled` 门控，**发布产物 0 字节残留**。

| 开发工具 | 插件标识 / 获取渠道 | 特色集成能力 |
|---|---|---|
| **VS Code / Cursor / Windsurf** | VS Marketplace (`awaui.awaui-vscode`) / Open VSX | 内嵌实时交互预览分屏、F5 一键热重载、完整 LSP 诊断 |
| **Visual Studio 2022 / 2026** | VS Marketplace (`awaui.AwAUI-VisualStudio`) | 原生编辑器集成、独立停靠预览窗（可拖到副屏）、F5 热补丁 |
| **JetBrains Rider (2025.1+)** | JetBrains Marketplace (`com.awaui.rider`) | 原生词法/语义高亮、Split Editor 实时预览、跨目标精准导航 |

> 所有插件、跨平台独立 LSP 离线包与 SHA-256 校验均已在 **[awaui.com/ecosystem](https://awaui.com/ecosystem)** 一站提供。

---

## 03｜新增 Agent CLI 调试闭环：告别“盲写 UI”，让 AI 自己看、自己改、自己验收

如今越来越多开发者用 **Claude Code** 或 **Codex** 写客户端界面，但一直有个让人崩溃的死循环：

> AI 改完代码 → 只能“盲猜”页面长啥样 → 人类手动编译启动 → 发现字号不对、按钮挤出屏幕 → 人类截图贴回对话框 → AI 再盲猜一次……

AwAUI 天生采用标准 CSS + 声明式 `.awaui`，大模型一次写对的概率本就远高于 XAML；而从 `v0.2.9` 开始，我们更进一步推出了 **Agent CLI 实时调试闭环**——直接把“眼睛”和“卡尺”交到 AI 手里！

![AwAUI AI Agent CLI 实时调试与自动验收闭环图](./assets/03-agent-debug-loop.png)

### 一行命令，给 Claude Code / Codex 装上“AwAUI 调试大脑”

在项目根目录执行：

```sh
# 1. 自动安装项目级 awaui-debug 技能，并向 AGENTS.md / CLAUDE.md 注入性能护栏规则
awaui agent init

# 2. 启动带 Agent 调试通道的热更新本地会话（仅暴露当前用户本地命名管道）
awaui dev --agent samples/TodoApp
```

接上之后，编程助手会自动按标准闭环工作，全程无需重启应用窗口、无需人类手动截图：

```sh
# ① 抓取当前运行窗口的结构化元素树与 revision 版本号（附带 eN 稳定引用）
awaui debug snapshot --project samples/TodoApp

# ② 精准读取目标元素的逻辑像素尺寸与最终计算样式
awaui debug inspect '.title'

# ③ AI 直接修改 .awaui / .awaui.css，触发热更新；随后在同一窗口等待新帧并硬核验收！
awaui debug verify '.title' --since <revision> --expect 'font-size=30px' --screenshot
```

我们做过一次真实验收测试：要求 AI 将标题调成 `30px`，但故意在样式里写成 `28px`。保存后窗口确实瞬间热更新了，但 `awaui debug verify` 读取真实计算样式后**直接返回非零退出码拦截失败**；直到改成 `30px`、新帧落地，同一窗口才返回通过并附带最新 PNG 截图供视觉复核。

更贴心的是，`awaui agent init` 同时内置了 AwAUI 官方性能护栏（并与官网 `/llms/rules.txt` 同步），主动教会 AI 优先使用 `[State]` / `[Motion]`、`ItemsRepeater` 虚拟化与样式共享，**让 AI 从第一行代码开始就写得又准又快**。

---

## 04｜AwAUI 生态全面爆发：10 套跨端模板、62 包 AwA.Arc 与自举编辑器 AwA.Code

如果说第一周的 AwAUI 展示了“纯 C# 自绘引擎的上限”，那么这 7 天之后，**一个从模板脚手架、组件设计体系到专业级生产力应用的完整 AwAUI 生态已经真正立起来了**。

![AwAUI 全栈开发生态全景图](./assets/04-ecosystem-panorama.png)

### 1. 10 套官方模板全面升级：桌面零 WebView，需要时也能同源发给浏览器

`v0.2.10` 将全套官方模板升级至最新 GPU 优先与 `[State]` / `[Computed]` 范式，并一口气扩充到 **10 套**：

- **`awaui-cross`（全新跨端总模板）**：一套共享 UI 代码，通过 `--desktop` / `--browser` / `--ios` / `--android` / `--harmony` 与 `--ui` / `--mvvm` / `--tests` 按需勾选目标平台头项目；
- **`awaui-shadcn` / `awaui-mvvm` / `awaui-csharp` / `awaui-lib`**：无论你偏爱现代 Tailwind + Shadcn、传统 MVVM、纯 C# 无标记写法，还是封装团队私有控件库，都有开箱即用的标准工程；
- **`WorkspaceApp.NetWasm` 同源验证**：我们的官方工作台示例除了原生桌面入口（零 WebView、F12 调试面板也是 AwAUI 自己写的），这几天又新增了 **.NET WebAssembly 浏览器入口**——日常桌面交付极致轻量，同事要一个在线链接时，同一套界面直接跑进浏览器！

### 2. 重磅旗舰组件生态 `AwA.Arc`：62 个 NativeAOT 包，把 AI 与生产力工作台全配齐

除了框架内建的 **Fluent 经典桌面栈** 与 **1:1 Shadcn/ui v4 + Tailwind v4 在线展馆**（`awaui.com/shadcn/`），生态侧迎来了真正的重量级选手——**`AwA.Arc`**（基于 Tailwind v4 + CVA + OKLCH 感知色彩 + 物理弹簧引擎，**62 个模块全部支持 NativeAOT 零反射裁剪**）：

- **基础与 Pro 交互**：120+ 核心与进阶控件、70 个物理动效与交互特效组件、36 个 44px 触控优先移动端组件；
- **153 个整块 Block 与整屏模板**：涵盖分析看板、SaaS 营销、管理后台、甘特图、看板、收件箱、AI 聊天与评测工作台，拼页面像搭乐高；
- **AI 原生时代全套基建**：51+ AI 交互组件（`ToolCall`、`AgentTimeline`、`ReasoningBlock`、`ModelArena` 等）、完整 **A2UI 1.0** 协议渲染器，以及零浏览器依赖的 **`StreamMark` 流式 Markdown 引擎**（原生支持 Mermaid 矢量图、LaTeX 数学公式与 TextMate 语法高亮）；
- **重型生产力控件一步到位**：纯 .NET 实现的 **Monaco 级代码编辑器 + LSP 客户端**（支持多光标、折叠、Diff 与 89 种语言高亮）、IDE 级 **Dock 停靠布局**、**Ribbon**、**Workflow 节点画布**、电子表格级 **DataGrid**，以及 **Terminal 终端、PDF、音视频与纯托管 3D 引擎**！

下面是 **`AwA.Arc` 真实渲染画面**（数据表格、折线图、代码编辑器、终端）与 **`WorkspaceApp` 实景**——全部由纯 C# AwAUI 引擎原生绘制，没有嵌入任何网页内核：

![AwA.Arc 组件展馆实景：数据表格、折线图、代码编辑器与终端](./assets/05-real-apps-showcase.png)

### 3. 生态自举硬核实证：`AwA.Code` 原生桌面代码编辑器

检验一套 UI 引擎和组件库到底好不好用，最好的办法就是**拿它写一个自己天天用的重型软件**。

目前我们已经直接基于 **AwAUI + AwA.Arc** 构建出了原生桌面代码编辑器 **`AwA.Code`**——支持本地工作区文件树、极速文件名搜索（`Cmd/Ctrl+P`）、命令面板、多标签左右/上下拖拽分屏（双视图共享撤销栈与保存状态、独立光标滚动），以及保存前外部变更只读 Diff 冲突比对。

从 7 MB 级的轻量小工具，到多窗格、高频输入的专业代码编辑器，AwAUI 已经用真实工程跑通了全谱系场景。

---

## 05｜3 分钟亲自上手 AwAUI 0.2.10

装好 **.NET 11 SDK** 后，几行命令即可体验全新模板、工作台 F12 调试与 AI Agent 闭环：

```sh
# 1. 安装官方模板并一键创建跨端工程（按需勾选桌面 / Web / 移动 / 鸿蒙）
dotnet new install AwAUI.Templates
dotnet new awaui-cross -n MyStudio --desktop --browser

# 2. 或克隆 AwAUI 仓库，直接启动暗色工作台 + 内建 F12 调试器
git clone https://github.com/AwAUI/AwAUI.git
cd AwAUI
dotnet run --project samples/WorkspaceApp/WorkspaceApp.Desktop -- --dark --devtools

# 3. 给 Codex / Claude Code 一键接入实时 UI 调试闭环
awaui agent init
```

### AwAUI 生态核心入口一览

| 站点 / 仓库 | 地址 | 说明 |
|---|---|---|
| **AwAUI 官网与文档** | `https://awaui.com` | 架构文档、快速入门、API 指南与 `/llms/rules.txt` |
| **生态与 IDE 插件中心** | `https://awaui.com/ecosystem` | VS Code / Visual Studio / Rider 插件、LSP 离线包与校验 |
| **Shadcn v4 在线展馆** | `https://awaui.com/shadcn/` | 1:1 Shadcn 组件展示与 Tailwind v4 实时 Playground |
| **AwA.Arc 组件展馆** | `https://awaui.com/arc` | 62 包旗舰生态组件、AI 套件、编辑器与终端在线体验 |
| **AwAUI 开源仓库** | `https://github.com/AwAUI/AwAUI` | 引擎源码、基准测试、官方示例与 Release 产物 |

---

## 写在最后

从第一篇亮相到今天，仅仅过去 **7 天**。

这 7 天里，AwAUI 把“纯 C# 跨平台自绘引擎”向前推了一大步：底层用 **1001→11 的增量样式失效、1.13 ms 万节点重排和 120Hz 零重建 `[Motion]` 槽**守住性能底线；中层用 **VS Code / Visual Studio / Rider 三大插件 + Agent CLI 实时调试闭环**重塑人类与 AI 的协同开发体验；上层用 **10 套跨端模板、Shadcn v4、62 包 `AwA.Arc` 与自举的 `AwA.Code`** 撑起真正可落地的客户端生态。

如果你正在寻找一套**不绑架技术栈、不拖泥带水、既受 .NET 开发者喜爱又让 AI 写得极顺手**的跨平台客户端方案，现在就是上手 AwAUI 的最好时机！

**点个「赞」和「在看」，转发给身边的 .NET、桌面客户端与 AI 编程伙伴！**
你最想先上手体验哪一项——**三大 IDE 实时预览**、**Agent CLI 自动验 UI**，还是 **AwA.Arc 的 62 包组件库**？欢迎在评论区聊聊，也欢迎点击左下角「阅读原文」直达 **AwAUI 生态中心**！

---

### 加入 AwAUI 技术交流群

欢迎扫码加入 **QQ 交流群（群号：`922379598`）**，与 AwAUI 作者及更多 .NET 跨平台 UI 开发者一起交流架构、插件试用反馈与生态共建：

![加入技术交流群（群号 922379598）](./assets/qq-group-qr.jpg)
