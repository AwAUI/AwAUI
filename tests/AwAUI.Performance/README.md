# AwAUI.Performance

针对真实引擎 API 的 BenchmarkDotNet 基准（不是模拟代码）：

| 类 | 驱动的 API | 场景 |
|---|---|---|
| `AnimationBenchmarks` | `CssAnimator.Resolve` / `Tick` | 200 个元素的关键帧动画、整体重算、class 切换触发过渡 |
| `RenderBenchmarks` | `SoftwareRenderBackend` → `BitmapRenderTarget.Render`（单线程） | 1280×800 整帧：纯色形状、描边、渐变、混合仪表盘 |
| `LiquidGlassBenchmarks` | `SoftwareRenderBackend` → `BitmapRenderTarget.Render` | 1200×800 背景捕获、窄 / 宽折射带及不透明 / 半透明合成 |
| `LayoutBenchmarks` | `LayoutEngine.Compute` | 约 1 万节点完整重排；新建引擎布局小树 |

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

输出独立玻璃通道和含背景捕获、合成的整帧 GPU 时间戳（预热后 p50 / p90）。不包含 CPU 等待或像素回读；不是 CI 耗时断言。A/B 测量应在同一设备上多轮交替跑，避免把系统负载波动当作收益。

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
