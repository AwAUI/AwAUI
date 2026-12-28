# Buildroot ARM32 小屏测试

这条路径面向小端 ARMv7-A、Cortex-A7、NEON/VFPv4、硬浮点和 glibc 2.28。
主机使用 .NET 11 SDK 和 Linux 容器。运行测试需要 Docker、cgroup v2 及内存和交换空间控制器。
测试无需桌面、物理触摸屏、特权容器或主机 binfmt 注册。

## 编译和运行

在仓库根目录准备默认的 `awaui-armhf:buster` 镜像。Debian Buster 已归档，Dockerfile 按摘要固定基础镜像，仅用于交叉链接和离线模拟。已有此镜像时可跳过第一条命令。

```sh
docker build -t awaui-armhf:buster build/linux-arm32
dotnet build tests/AwAUI.Framebuffer.Smoke -c Release -r linux-arm -t:BuildrootSmoke
```

MSBuild 不会自动拉取镜像。使用其他兼容工具链时，给构建和回放命令都加上 `-p:BuildrootImage=镜像名:标签`。

独立的 [ARM32 framebuffer 工作流](../../.github/workflows/framebuffer-arm32.yml) 仅在相关源码、构建配置或工作流变更时自动运行，也可手动触发。它缓存工具链镜像层，在含空格的检出路径下构建，分别执行默认轮数和 1024 轮回放。

| MSBuild 目标 | 用途 |
| --- | --- |
| `BuildrootObject` | 从当前项目和 SDK 还原的 NativeAOT 包生成 `smoke.o` |
| `BuildrootLink` | 链接设备版和模拟版，检查两者所需的最高 GLIBC 符号版本不超过 2.28，再打包设备版 |
| `BuildrootSmoke` | 编译、链接，依次回放 Type B 和传统单点触摸 |
| `BuildrootReplay` | 只复用已有的 `simulator`，修改代码后应先重新构建 |

例如，复用已有产物，在 48 MiB 下每种协议各运行 256 轮。

```sh
dotnet build tests/AwAUI.Framebuffer.Smoke -c Release -r linux-arm -t:BuildrootReplay -p:MemoryKiB=49152 -p:TouchCycles=256
```

## 测试覆盖

- 原生编译器输出 ARM 目标文件，GNU armhf 工具链链接工作站 GC 和旧系统的时间兼容代码。使用软件渲染，光栅线程为 1，字形、图片和渐变行缓存上限分别为 512 KiB、256 KiB、1 MiB。
- QEMU 以 `-cpu cortex-a7 -L /usr/arm-linux-gnueabihf` 运行。模拟器只在链接时加入 `fixture.c`。它为普通文件提供屏幕参数，向非阻塞管道写入 16 字节的 Linux `input_event`。AwAUI 负责探测、poll、读取、解码、事件分发、软件光栅化和显存提交。
- 模拟屏幕为 1024×600、32 bpp、每行 4096 字节，虚拟高度 1200，起始偏移为零。像素从映射文件回读。每轮检查 11 个触摸事件，覆盖两次点击、边界拖动、丢包取消和恢复。Type B 还会插入第二指，确认不会抢占第一指。
- 默认每种协议各 64 轮，`TouchCycles` 可设为 1–1024。管道读空后才写入下一轮。逐事件检查指针 ID（Type B 为 8、9、10、12、13，传统单点始终为 1）、坐标、按键变化与当前按键状态。任一断言失败、超时或 OOM 都使测试失败。每个协议应打印一行 `PASS ARM32`。

## 如何看内存数据

Docker 硬限制默认为 62,212 KiB（约 60.8 MiB），禁用交换空间。脚本按宿主页大小向下对齐字节数后核对 `memory.max`，并要求 `memory.swap.max` 为 0。16 KiB 或 64 KiB 页的主机上，实际上限可能略低于请求值。仅在内核提供可读的 `memory.peak` 时打印峰值。容器峰值包括 QEMU、测试程序和模拟显存，不能直接当作板上进程的 RSS。

另用固定的 `MemAvailable` 读数复现板上业务进程占用内存后的行为。16 MiB 正常刷新，12 MiB 仍可刷新，7,270 KiB（约 7.1 MiB）触发一次完整 GC 并停止采样。最后一次按下和抬起必须到达窗口，暂停前的采样像素必须保留。调整 `MemoryKiB` 只改变容器上限，三个测试读数保持不变。保护逻辑属于测试应用，不会改变其他 AwAUI 应用的刷新策略。

## 设备版

`artifacts/buildroot-arm32/framebuffer-linux-arm.tar.gz` 只包含设备版 `AwAUI.Framebuffer.Smoke`。同目录的 `simulator` 带有测试夹具，只供 QEMU 使用。
在已准备好显示、输入权限且可以独占屏幕的测试板上，可解压后指定实际节点运行。

```sh
AWAUI_FRAMEBUFFER_DEVICE=/dev/fb0 AWAUI_TOUCH_DEVICE=/dev/input/event0 AWAUI_MOUSE_DEVICE=none ./AwAUI.Framebuffer.Smoke --device
```

设备模式读取真实的 `/proc/meminfo`，在 15 秒内至少需要一次触摸。运行会改写屏幕内容。模拟无法验证实际 Goodix 驱动、电气接线、内核保留显存或整机长期稳定性。

兼容文件 `time32.c` 只适用于本测试使用的 32 位 glibc ABI，时间范围受 2038 年限制。它不替换系统库，不能用于通用套接字时间戳或需要 64 位时间语义的程序。musl、uClibc、软浮点以及其他板型需要另行适配。
