# 动态卡片整树更新与保留更新

此项目独立于解决方案。使用外部 `ui-toy-benchmark/bench-awaui/Program.cs`，不改写该仓库。
`prepare.py` 只接受复测时固定的原版和带 `DETAIL` 计数的扩容版（文件 SHA-256 见脚本）。
在仓库根目录执行，输出文件必须不存在：

```sh
mkdir -p artifacts/card-stress
python3 tests/CardStress/prepare.py ../ui-toy-benchmark/bench-awaui/Program.cs artifacts/card-stress/Program.cs
dotnet publish tests/CardStress -c Release -r osx-arm64 -p:NativeAot=true -p:SizeOptimized=true \
  -p:OptimizationPreference=Speed -p:AwAUILowMemory=false -o artifacts/card-stress/pub
TOY_CARDS=3200 artifacts/card-stress/pub/toy-bench --mode=stress --warmup=1.5 --duration=30
```

`TOY_CARDS` 默认 200，范围 4–6400，步长 4。若输入已是扩容版，可通过
`-p:CardSource=/absolute/path/to/original-scaled.cs` 单独发布整树对照；只有扩容版有分配与分阶段计数。
不要将两种更新策略的差值归因于框架本身。

`Cards.cs.in` 仅替换卡片构建方法。每帧仍计算全部数值，所有卡片都保留在元素树上；
状态点、色阶、宽度、读数各自订阅帧状态。选中项改变时重建描述以同步选中样式，未改变时复用描述。
宽视口下四列有足够空间，显式 `min-width:0` 避免随柱宽反复计算自动最小尺寸；窄视口保留原规则。
基准的 `FrameCompleted` 回调不是屏幕实际呈现时间。

## 读数缓存

`MeterWidth` 按原始 `float` 结果的 0.1 px 桶复用 CSS 文本，`ValueLabel` 独立计算百分比和 dB 的 0.1 桶。
不能只用百分比索引：例如低电平处，同一个百分比显示值会对应多个 dB 读数。
每个百分比保留 8 个槽，冲突时核验完整 dB 桶并使用原来的 invariant `F1` 格式生成字符串。
这些数组在首次进入卡片视图时创建，大小由原始样例输入区间及单位决定，不随时间或卡片数增长。
若更改输入范围、格式、小数位或进度条尺寸，请同步修改索引和容量，并重新检查舍入边界。
