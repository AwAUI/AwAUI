# P0–P3.1 优化：真实 A/B 基准结果（结论：已回滚）

> 替换本文件之前的版本。之前的版本基于不调用引擎代码的模拟基准，其中的"改善百分比"是与假设基线比较得出的，不可信。

## 方法

- 基准项目：`tests/AwAUI.Performance`（BenchmarkDotNet 0.15.0），直接调用公开引擎 API：
  `CssAnimator.Resolve/Tick`、`SoftwareRenderBackend → BitmapRenderTarget.Render`（单线程光栅）、`LayoutEngine.Compute`
- **Baseline** = 提交 `85913b4`（第一个优化提交之前），用 `git archive` 导出；**Current** = 工作区（含尚未提交的 GradientLut / SIMD 核修复）
- 同一基准在两份源码上各跑一次；整套跑了两遍以检查可重复性
- 环境：Apple M5，.NET 10.0.14，Arm64 RyuJIT AdvSIMD

## 结果（Current / Baseline 的耗时比；< 1 表示更快）

| 基准 | 相关优化 | 第 1 遍 | 第 2 遍 | 分配变化 |
|---|---|---:|---:|---|
| KeyframeTick（200 个动画推进 1 帧） | P1.3 | 0.96 | 1.74* | 无 |
| KeyframeRecalc（动画中整体重算样式） | P0.1, P1.3 | 0.70* | 1.19 | **+4%（+51.5 KB/帧）** |
| TransitionToggle（切换 class 触发过渡 + 5 帧） | P0.2 | 1.01 | 1.36* | 无 |
| FullRelayout10k（约 1 万节点重排） | P3.1 | 0.96 | 0.91 | 无（两边都约 0） |
| NewEngineSmallTree（新建引擎 + 小树） | P3.1 | 1.00 | 0.96 | 无 |
| SolidShapesFrame（1280×800 纯色形状） | P1.2, P2.3 | 1.01 | 1.19 | 无（两边都约 0） |
| StrokesFrame（贝塞尔与圆角矩形描边） | P1.1, P1.2 | 1.03 | 1.05 | 无（两边都约 0） |
| GradientsFrame（200 个三色标渐变） | P2.1 | 1.02 | 0.94 | 无（两边都是 54.7 KB） |
| DashboardFrame（以上全部） | 全部渲染相关 | 1.02 | 0.97 | 无 |

\* 标准差过大（某一方 > 15%），这一格不可信。

## 结论

1. **没有一个基准在两遍中都出现稳定的提升。** 大多数比值落在 0.9–1.1 的噪声范围内，两遍之间方向还不一致。预期的"性能提升 40–60%、内存减少 50–65%"**没有被测量支持**。
2. **渲染每帧分配在优化前就已经是 0**：基线的 `RasterContext` 已经复用唯一的 `_strokePoints` 列表和 FillSink 的 `_cov` 行缓冲。P1.1 / P1.2 是在已有复用之上再套一层池，只增加间接开销。
3. **唯一确定的变化是回退**：P1.3 在每次 `ApplyAnimation` 里 `new bool[CssProperties.LonghandCount]`，使 `KeyframeRecalc` 每帧多分配约 51.5 KB（两遍都一样，是确定性的）。

## 正确性问题

| 优化 | 问题 | 状态 |
|---|---|---|
| P0.1 关键帧缓存 | 只用 FontSize / LineHeight / Direction / Color 四个属性的哈希判断缓存是否有效，但帧样式依赖整个基础样式与父样式（`var()`、`inherit`、`currentColor`、百分比…）。动画中途改变自定义属性后仍显示旧值 | 已随回滚消除；`KeyframeCacheInvalidationTests` 作为回归测试保留 |
| P2.3 SIMD 核 | `has_coverage = !EqualsAll(skip_zero, Zero)` 写反：整组像素都有覆盖率时反而跳过不画 | 已随回滚消除 |
| P2.1 GradientLut | `ArrayPool.Rent` 返回的数组可能比请求的长，`Eval` 却用 `offsets.Length` 当色标数 | 已随回滚消除 |

## 处理：已回滚

由于没有可测量的收益且引入了上述问题，P0–P3.1 对引擎的改动已全部回滚到 `85913b4` 的版本：

- 恢复：`CssAnimationState.cs`、`CssAnimator.cs`、`LayoutEngine.cs`、`SoftwareCompositor.cs`、`GradientLut.cs`、`RasterContext.cs`、`VectorKernels.cs`、`Vector128Kernels.cs`、`Vector256Kernels.cs`
- 删除：`TransitionPlan.cs`、`TransitionPlanLru.cs`、`ObjectPool.cs`
- 保留：本基准项目；同期提交中与优化无关的元素快照功能（`DrawingContext.cs` 与 `AwAUI.UI` 下的文件）

回滚后 Css / Graphics / Layout / UI 单元测试全部通过。RenderTests 中 `ShadowCacheTests.Shadows_crossing_the_window_edge_are_computed_in_place` 失败，但它在 `85913b4` 上同样失败，与本次改动无关。

## 复现

见 `tests/AwAUI.Performance/README.md`。
