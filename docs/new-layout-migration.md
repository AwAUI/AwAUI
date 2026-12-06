# 迁移说明：行内格式化与表格布局

本文说明开启两个布局开关之后界面会有哪些变化、如何保持旧的写法，以及如何按不同布局模式运行测试。两个开关现已**默认开启**（旧行为仍可通过 `AWAUI_NEW_LAYOUT=0` 或显式将属性设为 `false` 回退，用于排查与对比测试）。

| 开关 | 宿主 | 管线 |
|---|---|---|
| 行内格式化上下文 | `AwAppBuilder.UseInlineFormatting()` | `RenderPipeline.InlineFormattingEnabled` |
| 表格布局 | `AwAppBuilder.UseTableLayout()` | `RenderPipeline.TableLayoutEnabled` |

开关应在挂载内容之前设置（`AwAppBuilder` 就是这样做的）；运行中切换会整树重算样式与布局，但已经构建好的组件不会因此重新 `Build()`（见下文的 Shadcn `Table`）。

## 1. 开启后的行为变化

### 1.1 没有声明 `display` 的元素变成真正的行内元素

CSS 中 `display` 的初始值是 `inline`。关闭时，`display: inline` 的元素被当作**收缩适应的盒、在块流里纵向堆叠**；开启后它们按规范**与文字同行排列**、跨行断开，背景 / 边框 / 内边距按行片段绘制（`box-decoration-break: slice`），可以单独悬停与点击。

受影响最大的是**自定义标签**（没有任何 UA 样式）：

```html
<!-- 关闭：三行（每个 my-chip 一个盒）。开启：一行文字，my-chip 的内边距与背景画在文字片段上 -->
<div>状态：<my-chip>新</my-chip><my-chip>热门</my-chip></div>
```

`span` 也不再按标签特判：关闭时 `span` 是独立的段落（盒），开启后它只是所在段落里的一个样式片段，与 `Text` 中的 `Span` 一样（`<div>a <span>b</span> c</div>` 与 `<Text>a <Span>b</Span> c</Text>` 逐像素相同）。

`inline-block / inline-flex / inline-grid / inline-table`、图片、`svg`、按钮、行内级的 `text / input` 是**原子行内盒**：作为一个不可分的"字"参与断行，按 `vertical-align` 与文字基线对齐。

块容器里块级与行内级子元素混排时生成匿名块（CSS 2.1 §9.2.1.1），块中行内（`<span>…<div/>…</span>`）按规范拆成前后两段。flex / grid 容器的子元素已块级化，不受影响——用 flex / grid 写成的界面（Controls、Shadcn、DataGrid、DevTools 面板）在两种模式下几何与像素相同（有对照测试）。

### 1.2 新增的 UA 样式（只在行内格式化开启时加入）

开启行内格式化时，管线随默认样式表加入 `InlineStyleSheet`（`src/AwAUI.UI/Rendering/RenderPipeline.Inline.cs`），内容是 HTML 渲染一节 UA 样式中的常用部分：

| 元素 | 外观 |
|---|---|
| `address, article, aside, blockquote, body, dd, details, dl, dt, fieldset, figcaption, figure, footer, form, h1–h6, header, hgroup, hr, html, legend, main, nav, p, pre, search, section, summary` | `display: block` |
| `b, strong` | `font-weight: bolder` |
| `i, em, cite, var, dfn, address` | `font-style: italic` |
| `code, kbd, samp, pre, tt` | `font-family: monospace`（不做浏览器"monospace 默认 13px"的字号怪癖，与周围文字同字号） |
| `pre` | `white-space: pre` |
| `small` | `font-size: smaller` |
| `sub / sup` | `vertical-align: sub / super; font-size: smaller; line-height: normal` |
| `u, ins` / `s, del, strike` | 下划线 / 删除线 |
| `abbr[title]` | 点状下划线 |
| `mark` | 系统颜色 `Mark / MarkText` 的背景与文字色 |
| `q` | `::before / ::after` 生成弯引号 |
| 带 `href` 的 `a` | 系统颜色 `LinkText`（按下时 `ActiveText`）、下划线、`cursor: pointer`；系统颜色随元素的 `color-scheme` 取浅色 / 深色值 |
| `h1–h6` | 字号 2 / 1.5 / 1.17 / 1 / 0.83 / 0.67em，粗体 |
| `hr` | 灰色 1px `inset` 边框，上下 0.5em 外边距 |
| `blockquote, figure` / `dd` | 两侧 / 起始侧 40px 外边距（水平方向，不受外边距折叠影响） |

**没有加入**的：`p / h1–h6 / ul / ol / blockquote / figure / dl` 的**上下**外边距。块流不折叠外边距，加上后相邻块之间的距离会是浏览器的两倍；是否在开启模式下实现外边距折叠尚待决定（设计文档 §7 决策点 2）。需要文档式间距时请自己写外边距。`br` 目前没有特殊处理（不产生强制换行）。

使用 Tailwind preflight 的界面（Shadcn）基本不受影响：preflight 以作者样式重置了标题、链接、`b / small / sub / sup / code` 等；`i / em` 的斜体、`u / s / del` 的装饰线、`mark` 与 `q` 不在 preflight 的重置范围内（与浏览器中的 Tailwind 页面相同）。

### 1.3 不含默认样式表的管线（`defaultSheet: false`）

`new RenderPipeline(textEngine, includeDefaultStyleSheet: false)` 不加入默认样式表，也**不加入** `InlineStyleSheet`。此时连 `div` 都没有 `display: block`，开启行内格式化后整棵树的元素都是行内元素，会在根元素里排成一段文字（关闭时它们仍各自是纵向堆叠的盒）。这类管线需要自己提供 `display`：

```csharp
var pipeline = new RenderPipeline(textEngine, includeDefaultStyleSheet: false) { InlineFormattingEnabled = true };
pipeline.AddStyleSheet("div, section, p { display: block }");   // 或者加入 InlineStyleSheet.Sheet / DefaultStyleSheet.Sheet
```

表格样式表（`TableStyleSheet`）与默认样式表无关：表格布局开启时总会加入。

### 1.4 表格

关闭时 `table` 等标签没有 UA 样式（`display: inline`），`display: table*` 按块近似、`table-row` 近似为横向 flex，**列宽不跨行对齐**。开启表格布局后：

- 加入 `TableStyleSheet`：`table / caption / colgroup / col / thead / tbody / tfoot / tr / td / th` 的 HTML UA 样式（`border-spacing: 2px`、`th` 粗体居中、单元格 `vertical-align: middle` 等）。
- 按 CSS 表格算法布局：列宽跨行对齐（`auto` 按内容、`fixed` 按第一行与 `<col>`）、`colspan / rowspan`、`border-spacing`、`border-collapse`、`caption-side`、`empty-cells`、`visibility: collapse`，以及匿名表格对象（缺失的行 / 单元格自动补齐）。
- 以前用 `display: table-row` 得到"横向 flex"效果的写法不再是 flex：`gap`、`justify-content` 等 flex 属性不再生效，子元素按单元格排列。

**Shadcn `Table`**：表格布局开启时自动改用原生表格——各部件的类名与 shadcn new-york-v4 逐字相同（不再带 `block / grid / flex`），列宽跨行对齐，`ColSpan / RowSpan` 真正跨列跨行，`caption-bottom` 把标题放到表格下方，行的 `border-b` 是折叠格线（preflight 的 `border-collapse: collapse`）。`Table.Columns` 换成 `<colgroup>` + `table-layout: fixed`：长度轨道成为列宽，`fr / minmax / auto` 轨道平分剩余宽度（不区分 fr 权重）。开关在组件构建时读取。RTL 下表头沿用官方的 `text-left`（与浏览器一致，表头文字靠左）。

## 2. 保持旧的语义

需要旧行为的地方写出显式的 `display`，两种模式下结果相同：

| 旧行为 | 写法 |
|---|---|
| 自定义标签是收缩适应的盒、纵向堆叠 | `display: inline-block`（与文字同行的盒）或 `display: block`（独占一行） |
| 自定义标签横向排列子元素 | `display: inline-flex` / `display: flex` |
| `span` 是独立的段落盒 | `display: inline-block` |
| `table-row` 的横向 flex 近似 | `display: flex`（或 grid） |
| 不要短语元素的外观 | 作者样式覆盖，例如 `b, strong { font-weight: inherit }`、`a { color: inherit; text-decoration: none }` |

组件库（Controls、Shadcn、DataGrid、DevTools 面板）都已经用 flex / grid 与显式 `display` 写成，开启后无需修改（Shadcn `Table` 见上）。

## 3. 兼容回退与测试

两个开关现在默认开启。若需排查差异或对比旧行为，可通过环境变量 `AWAUI_NEW_LAYOUT=0`（或 `false`）让新建的 `RenderPipeline` 默认关闭两个开关（单个实例上显式设置的 `true / false` 仍然生效）：

```sh
# 默认（新布局开启）
dotnet test tests/AwAUI.UI.UnitTests -f net10.0
dotnet test tests/AwAUI.Controls.UnitTests -f net10.0

# 兼容回退（旧布局模式）
AWAUI_NEW_LAYOUT=0 dotnet test tests/AwAUI.UI.UnitTests -f net10.0
AWAUI_NEW_LAYOUT=0 dotnet test tests/AwAUI.Controls.UnitTests -f net10.0
```

CI 在默认（开启）模式之外另跑一遍 `AWAUI_NEW_LAYOUT=0` 兼容模式。黄金图：开启模式下先找 `Golden/new-layout/名称.png`，没有就与关闭模式共用 `Golden/名称.png`；以 `AWAUI_UPDATE_GOLDEN=1` 更新时，结果与关闭模式的图相同就不保存变体（并删除过时的变体），不会覆盖关闭模式的图（如需更新关闭模式的基准图，使用 `AWAUI_NEW_LAYOUT=0 AWAUI_UPDATE_GOLDEN=1`）。只验证某一种模式的用例在测试工具里显式传入开关（`PipelineHarness(..., inlineFormatting: true, tableLayout: true)`、`UIHarness(..., newLayout: true)`）。

开销对比：`AWAUI_LAYOUT_PERF=1 AWAUI_LAYOUT_PERF_OUT=结果文件 dotnet test tests/AwAUI.Controls.UnitTests -f net10.0 --filter Frame_cost_in_both_layout_modes` 输出两种模式下画廊的悬停帧、整树重排与全量重算样式的耗时与分配。
