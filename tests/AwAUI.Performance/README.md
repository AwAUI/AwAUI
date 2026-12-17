# AwAUI.Performance

针对真实引擎 API 的 BenchmarkDotNet 基准（不是模拟代码）：

| 类 | 驱动的 API | 场景 |
|---|---|---|
| `AnimationBenchmarks` | `CssAnimator.Resolve` / `Tick` / `TickValues` | 200 个元素的完整样式、同步 / 错相值采样、整体重算、class 切换触发过渡 |
| `RetainedCompositorBenchmarks` | `SoftwareCompositor.Composite` | 800×500 保留层，1 / 81 层，整帧、8×8 损伤及不透明背景 |
| `ChartRecordingBenchmarks` | `ChartBase.Render` → `FinishReusing` | 4,096 个同色或交替色散点、直角与圆角柱、堆叠柱、静态与逐点更新折线、滚动数据。测量坐标映射和命令录制，不含布局与光栅化 |
| `ChartFrameBenchmarks` | `ChartBase.Render` → `FinishReusing` → `BitmapRenderTarget.Render` | 1200×480 复用软件位图，单线程和自动调度，含数据更新、录制及回放，不含布局、窗口呈现或读回 |
| `RenderBenchmarks` | `SoftwareRenderBackend` → `BitmapRenderTarget.Render`（单线程） | 1280×800 整帧：纯色形状、描边、渐变、混合仪表盘 |
| `LiquidGlassBenchmarks` | `SoftwareRenderBackend` → `BitmapRenderTarget.Render` | 1200×800 背景捕获、窄 / 宽折射带及不透明 / 半透明合成 |
| `SceneBenchmarks` | `LayerTreeBuilder.Build` / `SceneDiff.Compare` | 101 层：整树复用、单叶变化、全部叶子变化与视口调整，输入在测量前创建 |
| `LayoutBenchmarks` | `LayoutEngine.Compute` | 约 1 万节点完整重排；新建引擎布局小树 |

`KeyframeTick` 保留每个元素的完整 `ComputedStyle`。`KeyframeValues` 和 `KeyframeValuesStaggered` 在相同 CSS 下消费宽度、透明度、背景色和变换矩阵，后者每个元素错开 1 ms。两者都收集循环事件、清理帧缓存。只测 CSS 采样，不包含布局与绘制；读取 `CurrentStyle` 或调用 `ToComputedStyle()` 会按需构造完整快照。

## 图表批量绘制

[M4 复测：小遮罩直写、窄柱优先共享区间和圆批量整帧复用](ChartCircleSweepM4Results.md)：已提交版本的单线程直角柱回退及其修正、关闭分层编译与默认 JIT 两种口径、26 个场景、高负载加测和全线程累计分配。

[M4 复测：动态领取上限、ARM64 窄柱扫描线和线程 CPU 采样](ChartCpuM4Results.md)：FullBars 高负载逐轮差值、实测 FPS、26 个场景的耗时和全线程累计分配。

[ARM64 窄柱 SIMD 与动态领取上限（M5）](ChartCpuM5Results.md)：独立进程整帧耗时、CPU 采样、后台吞吐与累计分配。

[M4 通道公平准入与帧内任务回收](ChartFairM4Results.md)：常规和高负载独立进程的整帧均值、P50/P95/P99、实测 FPS、后台吞吐和全线程累计分配。

[M4 按实测速率动态分担直角柱](ChartSplitM4Results.md)：常规与高负载独立进程对照、逐轮分位数和 26 场景全线程累计分配。

[M4 直角柱领取时机和尾部等待](ChartClaimM4Results.md)：独立进程三方对照、调度线程时间线、调用栈和逐轮 P99。

[M4 共享边索引与首次分配排查](ChartEdgeM4Results.md)：三处 CLR 分配栈、常规与高负载独立进程 P50/P95/P99 和 26 场景复测。

[短帧调度与交替颜色列索引](ChartTailResults.md)：常规、高负载各自独立进程对照旧版自动、新版自动和固定四线程，含逐轮 P99 与 26 场景分配。

[跨帧散点索引、联合标记边表与条带等待反馈](ChartWaitResults.md)：`AWAUI_CHART_LOAD=3` 增加三个后台动态图表；`AWAUI_CHART_TRACE=1` 另测辅助线程排队、等待时间和散点索引复用数。

[共享折线轮廓、直角柱列索引与自适应调度](ChartAdaptiveResults.md)：`--chart-frames 0 101` 逐帧统计 26 个场景的 P50/P95/P99；`--chart-frames 0 501 Bars` 或 `FullBars` 单独复测普通直角柱。

[条带调度与全线程分配对照](ChartDispatchResults.md)：用 `--chart-frames 0`（自动）或 `--chart-frames 1`（单线程）输出 26 个场景的 CSV，含整帧耗时、调用线程与全进程累计分配、末帧哈希。

[半透明圆角柱和折线标记分配追踪](ChartAllocationResults.md)：包含 CLR 对象分配调用栈、26 个场景的整帧耗时、离屏 FPS 和全进程累计分配。静态帧可复用位图；`FullTranslucentBars`、`FullMarkers` 强制全幅回放，`AnimatedTranslucentBars`、`UpdatedMarkers` 持续改变数据。

[圆角柱、散点调度与边索引整帧对照](ChartBatchSchedulingResults.md)：对比单线程与自动并行的 23 个场景，包含 1024 根动态圆角柱、直角柱、16384 个逐帧更新的同色和混色散点，以及平滑面积图局部编辑。表中同时列出离屏 FPS 和 150 帧全进程累计托管分配。

面积图增量对照：`CachedArea` 重交相同内容，`UpdatedArea` 修改固定点，`MovingEditArea` 每帧移动编辑位置，`NeighborhoodArea` 修改连续 12 点，`AnimatedArea` 重算全部采样点。`ChartFrameBenchmarks` 会复用同一个 1200×480 位图目标，静态帧命中时跳过光栅化；如需强制全量对照，传入覆盖整张位图的显式 `RenderOptions.Damage`。

[整帧对照结果和测量口径](ChartFrameResults.md) 包含帧耗时、离屏 FPS 和累计托管分配。`StaticRing` 与 `Streaming` 对照静态和持续追加；`StackedBars`、`EditedStack`、`AnimatedStack` 分别重交相同内容、修改一列、更新全部列。`RasterThreads=0` 自动调度，`RasterThreads=1` 禁用并行。调度同时考虑区域尺寸、需扫描的横向前缀、边数和重复回放成本。

自动增量使用 1× 软件位图上次完整提交的像素，命令缓冲区可被复写，因此按字节和不可变描边资源身份核对内容。外部经 `Bitmap.GetRow` 或 `Address` 写入后须调用 `Bitmap.Invalidate()`。显式损伤、位移、视觉槽、复杂变换、图层或超出缓存条件时走常规回放。未完整绘制的帧不会提交为可复用内容。

- 实色平滑面积图：单曲线，最多 4096 个点、16384 个细分点。保留受影响曲线段和连接之外的几何。局部更新按 64 像素列和新旧几何的实际行范围定位，滚动保存填充及描边的逐行累加值。列出口不一致时补画右侧并暂时改用单次扫描；光栅原点或样式变化时全量重绘。
- 实色矩形与折线：命令流上限 128 KiB，长折线或大量矩形完全相同时跳过回放。矩形帧在不超过 4096×4096 的位图按 64×32 分块，标记新旧位置并合并相邻块，保持原有混色顺序。超过 128 个变更、8 个合并区域或半幅面积时整帧回放。首次建立缓存、缓冲扩容和新工作线程可能产生分配。

`DrawSmoothCurve(points, linePaint, stroke, baseline, areaPaint)` 只录制一份采样点，先向水平基线闭合并填充，再描边开放曲线。只描边可用三参数重载，只填充用 `FillArea(points, baseline, paint, smooth: true)`，默认 `smooth: false` 为直线面积。少于两个点或含非有限点时不录制。超过单条命令容量时改用完整路径以保持连接和虚线相位。

`UpdatedArea` 每帧修改一个内部点，`AnimatedArea` 每帧更新 1024 个点并固定 Y 轴，`CachedArea` 测静态重绘。对照 `RoundedBars`（1024 根）与 `TranslucentBars`（128 根）。单线程预热后复用帧槽、描边和光栅缓冲，刻度范围不变时复用刻度；首次扩容、刻度变化、虚线和超长路径可能分配。软件渲染对适合小遮罩的实色 SrcOver 圆角柱复用中段扫描行，背景变化时重新混色。

在本目录运行 `dotnet run -c Release -f net11.0 -- --filter '*Chart*Benchmarks*'`，比对录制与整帧两组耗时，避免把路径生成开销转移到回放。帧耗时的倒数仅代表离屏吞吐量。A/B 基线需包含 `DrawingContext.FrameBuffer` 和 `StreamingLineChart`。

- 同色同半径的长序列用 `FillCircles(centers, radius, paint)`；交替颜色或半径用 `FillCircles(ReadOnlySpan<CircleInstance>)`。两者都按输入顺序逐圆混合，后者仅支持抗锯齿实色 SrcOver。
- 折线标记要求重叠处只混合一次，用 `FillCircleUnion(centers, radius, paint)`。超出内联大小时退回单个复合路径，不能分块分别混色。无效中心会使整次调用被忽略。
- 同色圆角柱用 `FillRoundRects(rects, radius, paint)`。网格和坐标轴用 `DrawLines(segments, paint, stroke)`，线帽和虚线相位逐条独立；连续折线仍用 `DrawPolyline`。

所有输入 span 在录制时写入命令流，可立即复用。`FinishReusing` 返回的帧仅在对应槽位下次重置前有效，历史帧应使用独立快照。

## 只测当前源码

```bash
cd tests/AwAUI.Performance
dotnet run -c Release -- --filter '*'
```

单独运行液态玻璃基准：`dotnet run -c Release -f net11.0 -- --filter '*LiquidGlassBenchmarks*'`。
A/B 对比需要选一个已包含液态玻璃的基线。

## Metal 液态玻璃 GPU 计时

在 macOS 上，从仓库根目录运行：

```bash
AWAUI_BENCH_GPU_GLASS=1 dotnet test tests/AwAUI.Rhi.Metal.Tests -c Release -f net11.0 \
  --filter 'FullyQualifiedName~LiquidGlassGpuBenchmarks' --logger 'console;verbosity=detailed'
```

输出独立玻璃通道和整帧 GPU 时间戳（预热后 p50 / p90）。支持 Metal stage-boundary 计数器的设备上，`Measure_backdrop_frame_stages` 还会在同一命令缓冲中分别测量蒙版上传、背景绘制、背景捕获、折射和最终合成。只有需要上传蒙版时才有上传编码器；命中缓存时这项为零。色散增量用同一采样范围和几何下开/关色散的玻璃通道配对差值，不受捕获范围变化影响。

绘制阶段报告 fragment 时间，而非从顶点开始到片元结束（这些区间可以重叠）；各阶段的 p50 不应相加作为整帧时间。整帧计时不包括 CPU 等待、窗口呈现或像素回读，也不是 CI 耗时断言。A/B 测量应在同一设备上多轮交替跑，避免把系统负载波动当作收益。

## 与某个历史提交对比（A/B）

`AWAUI_BASELINE_SRC` 指向另一份源码的 `src/` 时，会多一个 `Baseline` 作业，表格里 `Ratio` 列 = Current / Baseline。

```bash
# 注意：macOS 上用 /private/tmp 这样的真实路径，经过符号链接的 /tmp 会让 MSBuild 把同一项目看成两个路径而编译失败
B=/private/tmp/awaui-baseline
rm -rf $B && mkdir -p $B && git archive <基线提交> | tar -x -C $B
cd tests/AwAUI.Performance
AWAUI_BASELINE_SRC=$B/src dotnet run -c Release -- --filter '*'
```

结果写入 `BenchmarkDotNet.Artifacts/results/`（已加入 .gitignore）。
