# MobileBench：移动端滚动与高刷测试

用 **Release 包**测试，先确认 JSON 里的 `actualBackend`（GPU 初始化失败可能回退到软件）和实测帧间隔。Android / iOS 默认每个场景预热 20 帧、测量 360 帧，可把测量帧数改为 30–36000。`hz` 只决定统计预算和合成触摸的时间轴，**不能强行改变屏幕刷新率**。对比时保持设备、后端、尺寸、系统刷新设置与每场帧数相同，避免在采样时编译。建议每种配置重复运行，另测一次长时间持续负载。

| 场景 | 负载 |
| --- | --- |
| `counter_incremental` | 每帧更新计数、进度条 |
| `feed_scroll_200` / `feed_fast_200` | 200 项列表，每帧分别移动 24 / 120 逻辑像素，到边界反向 |
| `feed_touch_200` | 每帧两个合成触摸采样，经过窗口输入、命中测试和手势仲裁；不含 Android / UIKit 采集成本 |
| `grid_anim_60` / `grid_bound_60` | 同样的 60 张卡片，每帧改变文字、背景和进度，分别用重建和直接绑定实现 |

## Android

在仓库根目录执行。需要匹配的 .NET Android 工作负载、Android SDK、JDK，当前 APK 面向 ARM64。

```sh
dotnet build samples/MobileBench/Android -c Release -p:AndroidPackageFormats=apk
adb install -r samples/MobileBench/Android/bin/Release/net10.0-android/com.awaui.mobilebench-Signed.apk
python3 samples/MobileBench/Android/capture.py --backend gpu --frames 720
python3 samples/MobileBench/Android/capture.py --backend software --frames 720
python3 samples/MobileBench/Android/capture.py --backend gpu --fast-only --frames 1200
python3 samples/MobileBench/Android/capture.py --backend gpu --counter-only --frames 2400 --samples
```

`--fast-only`（直接启动时用 `--ez fastOnly true`）只跑 `feed_fast_200`，预热 120 帧再采样，滚动步长与完整套件相同。单项冷启动与六场连续运行的预热、资源驻留和滚动起点不同，基线和候选版必须使用相同模式。120 Hz 时每帧预算约 8.33 ms；`workP99Ms` 是应用工作时间的 P99，不是呈现间隔，也不是纯 GPU 时间。

`--counter-only`（`--ez counterOnly true`）只跑计数器场景，预热 120 帧，与 `--fast-only` 互斥。`--samples`（`--ez includeSamples true`）在场景测完后复制已采集的样本，应用 JSON 中的 `workSamplesUs` 按时间顺序记录每帧工作耗时（微秒）。`workP999Ms`、`intervalP999Ms`、合成器 `p999Ms` 分别表示工作、帧钟间隔和呈现间隔的 P99.9（毫秒），按最近秩取值。少于 1000 个样本时 P99.9 就是最大值；建议多轮长测，合并原始样本重新计算，并单列最大值。不要拼接不同场景或轮次之间的时间间隔。

采样脚本使用 PATH 上的 `adb`，多设备时加 `--serial 设备号`，并给安装命令加 `adb -s 设备号`。每次重启基准应用，清除设备上该后端的旧结果，将应用 JSON 与独立的 `.sf.json` 保存到 `artifacts/mobile-perf`，可用 `--out` 更改。脚本用 `dumpsys SurfaceFlinger --latency` 的 SurfaceView BLAST 图层呈现时间去重，按场景帧钟区间匹配，首尾各留 6 个周期用于缓冲排队。`longIntervals` 是大于 1.5 个合成周期的间隔数，不是精确丢帧数。部分系统不提供这些时间戳。脚本按记录环容量调整轮询间隔，忽略尚未呈现时的空记录；采集中断后只使用最后一段连续数据。若该段无法覆盖完整测量窗口，或有效采集期间刷新周期变化，只保留应用结果。采集本身也有开销。

`targetHz` 和合成器 `periodNs` 不代表应用的实际回调频率。脚本在帧钟间隔中位数超过 1.5 个目标周期时提示复核，不丢弃这些慢帧。例如，目标 120 Hz、合成周期约 8.33 ms，但帧钟中位数约 16.67 ms 时，可在场景运行中用 `adb shell dumpsys display` 检查对应显示器的 `renderFrameRate`，结合系统负载区分刷新率变化与应用超预算。

`.sf.json` 的 `readyNs` 与 `presentNs` 同索引，缺失、未完成或晚于呈现的 ready 记为 `null`，不删掉对应呈现。`readyToPresentP50Ms` / `readyToPresentP99Ms` 是该场景中从帧就绪到呈现的间隔（有效量 `readySamples`），包含合成与调度，**不等同于** `eglSwapBuffers` 调用时长、BufferQueue 深度或触摸延迟。对比时同时看 `presentFps`、`intervals`、`longIntervals`、`overTwoAndHalfPeriods`（超过 2.5 个周期）与 `underHalfPeriod`（不足半周期），防止仅缩短应用等待却减少显示帧数。`invalidIntervals` 非零时先检查帧钟是否有重复回调。

仅测应用、不轮询合成器时（单设备）：

```sh
pkg=com.awaui.mobilebench
activity=$(adb shell cmd package resolve-activity --brief "$pkg" | tail -1 | tr -d '\r')
adb shell am start -S -n "$activity" --es backend gpu --ei frames 720 --ei hz 120
adb logcat -s AwAUIBench  # 等本次 DONE 后按 Ctrl+C
adb pull /sdcard/Android/data/$pkg/files/bench-gpu.json
```

省略 `hz` 时按当前分辨率的最高刷新模式定预算。另用 `adb shell dumpsys display` 对照运行中的 `renderFrameRate`，空闲降频不代表持续滚动时的频率。

## iOS

```sh
dotnet build samples/MobileBench/iOS -c Release
udid=booted  # 有多个模拟器时改为目标 UDID
pkg=com.awaui.mobilebench
xcrun simctl install "$udid" samples/MobileBench/iOS/bin/Release/net11.0-ios/iossimulator-arm64/MobileBench.iOS.app
SIMCTL_CHILD_AWAUI_BENCH_BACKEND=gpu SIMCTL_CHILD_AWAUI_BENCH_FRAMES=720 \
  xcrun simctl launch --terminate-running-process --console "$udid" "$pkg"
# 等本次 DONE 后在另一个终端读取（或退出控制台后读取）
cat "$(xcrun simctl get_app_container "$udid" "$pkg" data)/Documents/bench-gpu.json"
```

软件路径将 `gpu` 改为 `software`。默认按窗口所在屏幕的 `MaximumFramesPerSecond` 计算预算；可用 `AWAUI_BENCH_HZ` 覆盖（`simctl` 启动时加 `SIMCTL_CHILD_` 前缀）。真机需用 `ios-arm64` 和开发签名部署，启动环境变量不加前缀。已有 iPhone 项目请检查最终应用 `Info.plist` 中 `CADisableMinimumFrameDurationOnPhone` 为 `true`，并通过 Instruments 对照呈现时间。模拟器的 60 Hz 结果不能证明 ProMotion 真机稳 120 Hz。

## 如何判断掉帧

- `wallFps` / `renderedFps`：测量回调数 / 宿主标记为渲染的帧数，分别除以实测墙钟秒数。最后一次预热回调为起点，N 帧对应 N 个间隔。`pipelineFps` 是 `1000 / p50Ms`，仅表示管线吞吐估算。以上都不是屏幕实显帧率。
- `intervalP50Ms`、`intervalP95Ms`、`intervalP99Ms`、`intervalMaxMs`：平台帧钟相邻时间戳间隔。`startTickNs` / `endTickNs` 为该场景的帧钟边界（单调时间，不是 Unix 时间）。`missedTicks` 对每个正间隔按目标周期数四舍五入，累加超出 1 的部分；系统降频、调度延迟、切后台也会增加它。`invalidIntervals` 记录未计入分布的重复或倒退时间戳。
- `p50Ms` / `p95Ms` / `p99Ms` 是宿主工作耗时；`workP99Ms` 还包含逐帧驱动（如触摸派发），`overBudget` 统计该合计超过预算的帧数，120 Hz 预算为 8.33 ms。`targetDrops` 是渲染目标向宿主报告的失败次数，零次不代表帧间隔稳定。
- `scrollPx` 为实际累计位移（逻辑像素），滚动场景应明显大于 0。`allocKb` 是当前线程每帧托管分配中位数，`gen0` 是场景期间的 Gen 0 回收次数。`coldFirstFrameMs` 从基准运行器初始化开始，不是进程启动时间。
