# DrawingSurface 帧耗时对照

在 macOS 上使用真实 Metal 设备（不可用时跳过）和软件光栅器。固定 1536×1024、DPI 1。每个场景运行 32 帧预热，默认 120 帧采样。计时从更新输入数据开始，包含 InvalidatePaint、UIRoot.RunFrame、DisplayList 录制与回放、目标绘制；Metal 逐帧 WaitForGpu 等待完成。首、中、末帧在计时外回读，打印三帧的联合 SHA-256。FPS 是实际完成帧数除以累计帧时间，不包含窗口呈现、垂直同步、截图与采样器开销。B 是 GC.GetTotalAllocatedBytes(true) 的进程托管分配增量，不是 GPU 内存、RSS 或净存活内存。P95 为最近秩。

运行（仓库根目录）：

~~~sh
dotnet build tests/AwAUI.DrawingPerformance -c Release
DOTNET_TieredCompilation=0 dotnet tests/AwAUI.DrawingPerformance/bin/Release/net11.0/AwAUI.DrawingPerformance.dll 120 frames.txt
~~~

第二个参数可选，逐次追加每帧毫秒数。以下场景的实现见 [Program.cs](Program.cs)。

- scatter：每帧移动 16,384 个同色散点，半径 3，调用 FillCircles。
- bars：每帧改变 2,048 根柱子的高度，柱边落在亚像素位置，调用 FillRects。
- heatmap：每帧只改变 24,576 个热力单元中的 256 个。旧版通过 Draw 全量录制；新版通过 DrawTile 和 InvalidatePaint(Rect) 只更新 96 块中的一块。两者都将整帧渲染到同样的目标。

## 复现新旧版本对照

`f7ac21f` 已有批量绘制 API，可作为这轮优化的基线。`8c5da15` 加入分块缓存、软件批量覆盖率计算和 Metal 紧凑实例。下面从当前仓库根目录建立两个独立工作树，保证基线实际加载旧的渲染器；只给同一份框架设置 `DrawingBaseline=true` 仅能关闭示例的分块调用。

```sh
git worktree add --detach ../awa-drawing-old f7ac21f
git worktree add --detach ../awa-drawing-new 8c5da15
mkdir ../awa-drawing-old/tests/AwAUI.DrawingPerformance
cp ../awa-drawing-new/tests/AwAUI.DrawingPerformance/{Program.cs,AwAUI.DrawingPerformance.csproj} ../awa-drawing-old/tests/AwAUI.DrawingPerformance/
dotnet build ../awa-drawing-old/tests/AwAUI.DrawingPerformance -c Release -p:DrawingBaseline=true
dotnet build ../awa-drawing-new/tests/AwAUI.DrawingPerformance -c Release

results=$(mktemp -d)
for version in old new new old old new; do
  DOTNET_TieredCompilation=0 dotnet "../awa-drawing-$version/tests/AwAUI.DrawingPerformance/bin/Release/net11.0/AwAUI.DrawingPerformance.dll" 120 "$results/$version.frames" >> "$results/$version.log"
done
echo "$results"
```

使用 Bash 或 Zsh。`.frames` 每行以 `后端/场景` 开头，后面是逐帧耗时（ms）。先按后端和场景核对 `.log` 里的 `sha`，再合并每组 360 个样本。P95 取升序第 342 个值，FPS 用 `1000 / 平均毫秒数`，不要直接平均各轮的 FPS 或 P95。`upload` 统计 GPU 上传字节，`B` 统计托管分配，两者应分开比较。

## Apple M5 / .NET 11 Release 实测

每版本每场景 3 轮、合并 360 帧，顺序为旧新、新旧、旧新。两版 5 组抽样哈希均相同。

| 后端 / 场景 | 平均 ms | P95 ms | FPS | 托管 B/帧 |
|---|---:|---:|---:|---:|
| Metal 散点 | 2.8684 → 1.9490 | 9.9430 → 7.3462 | 348.6 → 513.1 | 133183 → 133120 |
| Metal 热力图 | 3.4553 → 2.7824 | 11.2851 → 11.0161 | 289.4 → 359.4 | 1083534 → 15056 |
| 软件柱图 | 0.9601 → 0.7594 | 1.3066 → 0.9611 | 1041.6 → 1316.8 | 34424 → 34382 |
| 软件散点 | 3.9312 → 1.6803 | 5.2055 → 1.9719 | 254.4 → 595.1 | 132757 → 132674 |
| 软件热力图 | 3.2717 → 0.8744 | 5.2199 → 1.0135 | 305.7 → 1143.6 | 1083094 → 14547 |

早期仅批量生成通用实例时 Metal 散点均值从 2.77 增至 3.33 ms。最终版本改为紧凑实例流，整帧上传从 2,883,760 降到 262,368 B。Metal 热力图上传仍为 4,325,552 B，分块节省的是 CPU 重录和托管分配，不是局部 GPU 刷新。Metal 调度波动较大，应同时观察多轮和 P95。保留式列表仍需跨帧存储，切勿将热循环的零分配外推到整帧。
