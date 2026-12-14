# 公众号发布说明（不进正文）

## 标题建议（5 选 1）

1. **【主推 · 全维度爆款向】**
   `纯 C# 跨端 UI 进化太猛！AwAUI 一周连发 13 版：三大 IDE 插件齐发、AI 闭环调 UI，62 包生态全面落地`
2. **【AI + 工具链吸睛向】**
   `告别 AI 盲写客户端！AwAUI 上线三大 IDE 实时预览插件与 Agent 调试 CLI，千行改色少算 98.9%`
3. **【硬核性能 + 生态向】**
   `千行改色重算 1001→11、万节点重排 1.13ms！AwAUI 一周狂飙 13 版：IDE 全家桶与 62 包生态全线就位`
4. **【痛点反差向】**
   `三大 IDE 实时预览 + 让 AI 自己验收 UI！纯 C# 跨端引擎 AwAUI 这七天干了什么？`
5. **【简洁系列续篇向】**
   `AwAUI 一周连发 13 版：万节点 1.13ms、三大 IDE 插件、AI 闭环调 UI 与 62 包生态全面就位`

## 公众号摘要（建议 50–70 字）

> 亮相 7 天连发 13 版（v0.1.2→v0.2.10）：千行改色重算 1001→11、万节点重排 1.13ms、三大 IDE 实时预览插件齐发、Agent CLI 自动验收 UI，更有 62 包 AwA.Arc 与自举代码编辑器 AwA.Code。

## 封面与配图清单

| 文件名 | 尺寸 | 用途 |
|---|---:|---|
| `assets/00-cover.png` | 1800×766 (2.35:1) | 公众号头条横版封面（深靛蓝系列视觉，与第一篇统一品牌） |
| `assets/00-square.png` | 1000×1000 (1:1) | 朋友圈/次条方形分享封面（独立构图，勿直接裁切横图） |
| `assets/01-performance-evolution.png` | 1080×980 | 第 01 节：七天十版性能进化全景（千行改色 1001→11 矩阵 + 4 大实测指标 + `[Motion]` 零重建路径） |
| `assets/02-ide-tooling-architecture.png` | 1080×760 | 第 02 节：三大 IDE 插件与统一后台三引擎架构（LSP + PreviewWorker + HotReload） |
| `assets/03-agent-debug-loop.png` | 1080×780 | 第 03 节：Agent CLI 实时调试闭环（`agent init` → `dev --agent` → `snapshot/inspect/verify` + 28px/30px 实测验收） |
| `assets/04-ecosystem-panorama.png` | 1080×860 | 第 04 节：AwAUI 完整生态全景图（10 套模板、双轨栈、AwA.Arc 62 包、AwA.Code 自举） |
| `assets/05-real-apps-showcase.png` | 1080×1380 | 第 04 节：真实渲染实景拼图（WorkspaceApp + AwA.Arc 数据表、折线图、代码编辑器、终端） |
| `assets/qq-group-qr.jpg` | 原图 | 文末：QQ 技术交流群二维码（群号 `922379598`） |

> 所有图表均同步保留同名 `.svg` 矢量母版在 `assets/` 目录中，便于后续二次微调。

## 上传与发布步骤

1. 打开 [wechat-preview.html](./wechat-preview.html)，可切换「桌面 / 手机 375px」视图检查换行与排版，点击顶部「一键复制公众号富文本」直接粘贴到微信公众号后台。
2. 封面上传 `assets/00-cover.png`（主封面）和 `assets/00-square.png`（分享方图）。
3. 正文图片按顺序上传替换 6 张图：`01-performance-evolution.png` → `02-ide-tooling-architecture.png` → `03-agent-debug-loop.png` → `04-ecosystem-panorama.png` → `05-real-apps-showcase.png` → `qq-group-qr.jpg`。
4. 底部「阅读原文」设为 `https://awaui.com/ecosystem`。发布前核验 `https://awaui.com/shadcn/`、`https://awaui.com/arc` 与 `https://github.com/AwAUI/AwAUI` 可正常访问。

## 数据与事实核验依据

- **版本范围**：`v0.1.2`（2026-12-08）→ `v0.2.10`（2026-12-14），共 13 个已发布 git tag（0.1.2 / 0.1.3 / 0.1.4 / 0.1.5 / 0.1.6 / 0.2.0 / 0.2.4 / 0.2.5 / 0.2.6 / 0.2.7 / 0.2.8 / 0.2.9 / 0.2.10）。详见 `CHANGELOG.md`。
- **千行改色对照（1001 → 11）**：`AwAUI.UI.UnitTests` 同测试 Release / net11.0，0.2.0 (`4f7e553`) `StyledElements=1001` vs 0.2.10 (`372df35`) `StyledElements=11`，`LayoutRan=false`，1000/1000 行颜色全部核对通过。
- **布局基准（1.13 ms / 0.288 ms）**：Apple M5 / macOS / .NET 11，BenchmarkDotNet 3 轮预热 + 15 轮测量；10,101 节点 `FullRelayout10k` 均值 `1.13 ms`（`1127.4 ± 50.09 μs`），`GridAndTableRelayout` 均值 `0.288 ms`（`288.0 ± 16.00 μs`）。
- **其他性能数据**：均来自 `CHANGELOG.md`（`v0.1.5` `KeyframeRecalc` 5.47× / -79.1% 分配、`TransitionToggle` +39.0%、`GradientsFrame` 56 KB → ~0 B、`GridAndTableRelayout` 分配 -78.2% Gen0 归零；`v0.2.0` CSS ~10ms / `.awaui` ~70ms 热替换；`v0.2.5` 56B `VisualSlotTable`、`VirtualizerRecyclingPool`；`v0.2.10` 10 套模板、触控板手势）。
- **生态核验**：`templates/` 共 10 套官方模板；`AwA.Arc/src/` 共 62 个模块化 NativeAOT 包；`AwA.Code` 为基于 AwAUI + AwA.Arc 构建的原生桌面代码编辑器。
