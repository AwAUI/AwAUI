# AwAUI.Performance

针对真实引擎 API 的 BenchmarkDotNet 基准（不是模拟代码）：

| 类 | 驱动的 API | 场景 |
|---|---|---|
| `AnimationBenchmarks` | `CssAnimator.Resolve` / `Tick` | 200 个元素的关键帧动画、整体重算、class 切换触发过渡 |
| `RenderBenchmarks` | `SoftwareRenderBackend` → `BitmapRenderTarget.Render`（单线程） | 1280×800 整帧：纯色形状、描边、渐变、混合仪表盘 |
| `LayoutBenchmarks` | `LayoutEngine.Compute` | 约 1 万节点完整重排；新建引擎布局小树 |

## 只测当前源码

```bash
cd tests/AwAUI.Performance
dotnet run -c Release -- --filter '*'
```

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
