# 公众号发布说明（不进正文）

**标题**：写 CSS，按 F12，却没用 WebView：这就是 AwAUI

**封面**：AwAUI · 这不是网页

**摘要**：连调试器都是用自己写的。把 C# 桌面窗口收窄 1 像素，再给千行列表改个颜色，看看 AwAUI 怎么把 1001 个元素的工作减到 11 个。

**备用标题**

- 面向 .NET 开发者：我们给 C# 桌面应用做了个 F12，调试器也用 AwAUI 写
- 面向性能读者：改一个颜色，为什么要重算 1001 个元素？AwAUI 把它降到了 11 个
- 面向跨端团队：桌面版没用 WebView，网页版却能共用界面，AwAUI 怎么做到的？

## 编排与上传

用桌面版 WorkspaceApp 的 F12 和一条真实的媒体查询开头。第一张图回答「1 像素能改变什么」，第二张图说明「只改颜色该少算多少」，第三张是独立的布局基准，第四张才是工作台扩展方向。不要把桌面示例没有用 WebView 写成框架不能使用 WebView。标题和封面强调的都是这个桌面界面。

1. 打开 [预览](./wechat-preview.html)。横版封面用 [00-cover.png](./assets/00-cover.png)，方形分享图用 [00-square.png](./assets/00-square.png)。不要直接从横图居中裁切方图。
2. 复制标题下的正文。依次上传并替换四幅配图：`03-workspace.png`、`01-restyle.png`、`02-layout.png`、`04-arc.png`。同名 SVG 是可编辑母版，图片已内嵌。封面取自桌面工作台示例，F12 键帽是排版元素。
3. 「阅读原文」设为 [AwAUI 生态中心](https://awaui.com/ecosystem)。发布前检查 [Shadcn](https://awaui.com/shadcn/)、[AwA.Arc](https://awaui.com/arc) 和 [源码](https://github.com/AwAUI/AwAUI)。不支持正文外链时改为明文地址。手机预览确认图片已上传、链接和代码换行正确。

## 实测依据

时间为 2026 年 12 月 11 日至 14 日。参见 [变更日志](../../CHANGELOG.md)、[IDE 和 CLI](../../devtools-and-hotreload.md)、[官方示例](../../../samples/README.md)。三款插件分批加入，0.2.5 加入高频动画和虚拟化回收，0.2.6 优化圆角裁剪和绘制，0.2.9 加入 Agent CLI 和 WorkspaceApp.NetWasm，0.2.10 优化样式与布局，加入触控板手势并把模板扩充到 10 套。

### 颜色变量对照

两版都在独立副本的 `AwAUI.UI.UnitTests` 中运行同一测试，Release / net11.0。取新版 [VariableInvalidationTests.cs](../../../tests/AwAUI.UI.UnitTests/VariableInvalidationTests.cs) 中 `Strided_consumers_skip_gaps_and_keep_independent_dependencies_in_order` 的第一段。用 `PipelineHarness` 创建 1000 个 Text 节点；序号从 0 开始，100 的倍数引用 `--a`，其他偶数引用 `--b`，其余取固定色。仅调用 `list.SetStyleOverride("--a", "#abc")` 和 `h.Frame()`。记录 `LastTimings`，逐行断言解析颜色为 `#abc`、`#222` 或 `#333`。正文橙色与红色是业务情境举例，测试用的是上述色值。

| 版本 | StyledElements | LayoutRan | 颜色核对 |
| --- | ---: | --- | ---: |
| 0.2.0 · 4f7e553 | 1001 | false | 1000/1000 |
| 0.2.10 · 372df35 | 11 | false | 1000/1000 |

计数包括列表容器。不能将样式重算减少 990 个元素表述为耗时缩短 99%，也不能把颜色变化写成减少了 990 次布局。

### 布局基准

- 复现环境：Apple M5 / macOS 27.2.1 / .NET SDK 11.0.100 / .NET 11 Arm64 / BenchmarkDotNet 0.15.0，Release，3 次预热、15 次测量。旧版 `4f7e553`、新版 `372df35`。在新版的 `tests/AwAUI.Performance` 中运行下方命令，旧版目录指向独立源码。`Program.cs` 为适配 BenchmarkDotNet 使用 .NET 10 的枚举，报告中的实际两个子进程均为 .NET 11。进程未获高优先级。

```sh
AWAUI_BASELINE_SRC=/absolute/path/to/old/src dotnet run -c Release -f net11.0 -- --filter '*FullRelayout10k*' '*GridAndTableRelayout*'
```

| 同轮对照，均值 ± 标准差 | 0.2.0 | 0.2.10 |
| --- | ---: | ---: |
| FullRelayout10k | 1163.5 ± 58.25 μs | 1127.4 ± 50.09 μs |
| GridAndTableRelayout | 287.0 ± 7.66 μs | 288.0 ± 16.00 μs |

节点数来自 [LayoutBenchmarks.cs](../../../tests/AwAUI.Performance/LayoutBenchmarks.cs)：1 + 50 × (1 + 1 + 4 × (1 + 49)) = 10,101。独立复跑旧版时两项分别为 2302.1 ± 254.2 μs、589.4 ± 340.9 μs，波动大，不混用于对比。变更日志的约 1.17 ms 来自另一次测量。正文采用本次同轮测试的新版均值，不推导帧率、倍数或整机性能。

### 界面素材

- 在 0.2.10 的独立源码副本用 `samples/_tools/SamplePreview` 渲染 `--app WorkspaceApp --dark`，窗口 1221×840 和 1220×840，两次均返回 errors=0。图片是同一个示例的两种窗口尺寸，不是两个操作系统的对比。断点见 [workspace.css](../../../samples/WorkspaceApp/WorkspaceApp/Styles/workspace.css#L62)。调试工具见 [桌面入口](../../../samples/WorkspaceApp/WorkspaceApp.Desktop/Program.cs) 和 [PanelView.cs](../../../src/AwAUI.DevTools/View/PanelView.cs)。F12 需启用诊断的桌面 Debug 构建。
- AwA.Arc 实景取自项目已有的 `artifacts/awaui-film/arc-images` 组件展馆截图，裁切数据表、折线图、代码编辑器和终端的预览区域。
- TodoApp 的 2px 例子来自同一窗口实际热更新，`verify` 检查 `font-size=30px` 时，28px 返回 1，30px 返回 0。
