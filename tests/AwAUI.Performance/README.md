# AwAUI.Performance

针对真实引擎 API 的 BenchmarkDotNet 基准（不是模拟代码）：

| 类 | 驱动的 API | 场景 |
|---|---|---|
| `AnimationBenchmarks` | `CssAnimator.Resolve` / `Tick` / `TickValues` | 200 个元素的完整样式、同步 / 错相值采样、整体重算、class 切换触发过渡 |
| `RetainedCompositorBenchmarks` | `SoftwareCompositor.Composite` | 800×500 保留层，1 / 81 层，整帧、8×8 损伤及不透明背景 |
| `ChartRecordingBenchmarks` | `ChartBase.Render` → `FinishReusing` | 4,096 个同色或交替色散点、直角与圆角柱、堆叠柱、静态与逐点更新折线、滚动数据。测量坐标映射和命令录制，不含布局与光栅化 |
| `ChartFrameBenchmarks` | `ChartBase.Render` → `FinishReusing` → `BitmapRenderTarget.Render` | 同一批数据，1200×480 单线程软件绘制，复用位图，每帧清屏，包含静态和动态标记，不含布局、窗口呈现或读回 |
| `RenderBenchmarks` | `SoftwareRenderBackend` → `BitmapRenderTarget.Render`（单线程） | 1280×800 整帧：纯色形状、描边、渐变、混合仪表盘 |
| `LiquidGlassBenchmarks` | `SoftwareRenderBackend` → `BitmapRenderTarget.Render` | 1200×800 背景捕获、窄 / 宽折射带及不透明 / 半透明合成 |
| `SceneBenchmarks` | `LayerTreeBuilder.Build` / `SceneDiff.Compare` | 101 层：整树复用、单叶变化、全部叶子变化与视口调整，输入在测量前创建 |
| `LayoutBenchmarks` | `LayoutEngine.Compute` | 约 1 万节点完整重排；新建引擎布局小树 |

`KeyframeTick` 保留每个元素的完整 `ComputedStyle`。`KeyframeValues` 和 `KeyframeValuesStaggered` 在相同 CSS 下消费宽度、透明度、背景色和变换矩阵，后者每个元素错开 1 ms。两者都收集循环事件、清理帧缓存。只测 CSS 采样，不包含布局与绘制；读取 `CurrentStyle` 或调用 `ToComputedStyle()` 会按需构造完整快照。

## 图表批量绘制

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
