# Wayland 窗口与呈现冒烟测试

在独立的 Wayland 会话或嵌套合成器中运行。测试创建一个 640 × 136 逻辑像素的透明歌词窗口，预热 30 帧后采样 240 帧并关闭。退出码 0 表示满足所选断言。若窗口被完全遮挡，合成器可能暂停帧回调。

```sh
export AWAUI_LINUX_BACKEND=wayland
export AWAUI_RENDERER=vulkan
dotnet run --project tests/AwAUI.Wayland.Smoke -c Release -f net11.0 -- --expect-layer --expect-vulkan
```

Linux 桌面包默认沿用 OpenGL ES。应用启用 GPU 后可通过 `AWAUI_RENDERER=vulkan` 选择 Vulkan，通过 `AWAUI_RENDERER=software` 切换到共享内存绘制。使用 `--expect-vulkan` 时，回退到软件渲染会导致测试失败。

## 窗口行为

- `--interactive` 保持动画运行，供手动检查。锁定时只有右上角按钮接收点击，点击正文应透传到下层窗口。点击按钮解锁后正文应收到输入，再次点击按钮可重新锁定。默认分层窗口不获取键盘焦点。
- `--expect-layer` 要求合成器提供 `zwlr_layer_shell_v1`。可用 `AWAUI_TEST_OUTPUT` 指定显示器名称。省略时由合成器选择。
- `--cycle` 需要两个输出及支持动态换层的 layer-shell。依次检查跨屏、调整大小、隐藏再显示、定位、改变层级和再次跨屏。建议为两个显示器设置不同缩放比例。
- `--expect-xdg` 检查没有 layer-shell 时自动使用普通 Wayland 窗口。`--normal` 主动创建普通窗口。普通窗口由合成器定位，不能保证常驻最上层。解锁后可以用左上角标题区请求拖动或打开系统菜单。
- `--no-blur` 关闭背景模糊，方便与支持背景材质的合成器做对照。
- `--simulate-device-loss` 在采样中途模拟 Vulkan 设备丢失，检查后续软件重绘和降级原因。`--expect-fallback` 用于检查 Vulkan 初始化失败时的回退。

`--interactive` 用于观察窗口和日志，自动断言请使用默认的定帧运行方式。日志中的 FPS 用采样期内的绘制帧数与经过时间计算，受合成器节拍限制。`rasterP95` 是宿主光栅化及提交阶段的耗时，`bytes/frame` 只统计当前线程的托管分配。

## 在应用中使用

通过 `AwAppBuilder.UseWindow` 配置窗口角色。创建后用 `window.Capabilities` 查询实际获得的 `DesktopLayer` 和 `InputRegion` 能力。普通应用窗口保持 `DesktopLayer` 为 null。

```csharp
options.Decorations = WindowDecorations.None;
options.TransparentBackground = true;
options.CanActivate = false;
options.DesktopLayer = new DesktopLayerOptions
{
    Layer = DesktopLayer.Overlay,
    Anchor = DesktopAnchor.Bottom,
    Margin = new Thickness(0, 0, 0, 48),
};
options.InputRegion = new WindowInputRegion(new Rect(538, 18, 78, 34));
```

区域以客户区逻辑像素表示，多个矩形取并集。`window.SetInputRegion(null)` 恢复默认输入，`WindowInputRegion.Empty` 允许整窗穿透。需要在窗口内解锁时请保留按钮区域。以左上角为锚点的分层窗口可以通过 `SetPosition` 调整逻辑位置，也可以在 UI 线程调用 `WaylandWindow.TrySetLayerOutput` 保持边距切换输出。

## NativeAOT 与诊断

```sh
dotnet publish tests/AwAUI.Wayland.Smoke -c Release -f net11.0 -r linux-x64 -p:NativeAot=true
VK_INSTANCE_LAYERS=VK_LAYER_KHRONOS_validation VK_LAYER_VALIDATE_SYNC=1 \
  tests/AwAUI.Wayland.Smoke/bin/Release/net11.0/linux-x64/publish/AwAUI.Wayland.Smoke --cycle --expect-vulkan
```

第二条命令需要安装 Vulkan 校验层。设置 `WAYLAND_DEBUG=client` 可以观察 configure、ack、attach 和 commit 的顺序。测量性能时请关闭协议日志和校验层。
