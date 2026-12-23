# Ubuntu kiosk 部署

kiosk 由两部分组成：应用负责以全屏方式启动；开机直达、崩溃重启、限制退出和切换属于**系统会话配置**，由合成器 / X 服务器与
systemd 完成，不是 UI 框架的职责。只需要在普通桌面会话里全屏时，看第一节即可。

本文的命令与配置项来自各项目的官方文档，但整套部署流程**没有在真机或带虚拟终端的虚拟机上验证**，范围见[文末](#验证范围)。

## 应用侧：全屏启动

```csharp
using AwAUI;
using AwAUI.Desktop;
using AwAUI.Platform;

return AwAppBuilder.Create().Run<MainPage>(args, window =>
{
    window.State = WindowState.FullScreen;   // 首次映射窗口时就请求全屏
});
```

- 全屏时的标题栏与边框由合成器 / 窗口管理器隐藏。应用自绘的标题栏需要自己按全屏状态隐藏。
- 框架不拦截退出：应用里不要提供关闭入口。
- 缩放：Wayland 取合成器给出的缩放。X11 取 `Xft.dpi`，裸 X 会话里通常没有这一项，缩放为 1；高分屏用 `AWAUI_SCALE`（例如 `1.5`）指定。
- 后端：在会话配置里用 `AWAUI_LINUX_BACKEND=wayland` 或 `x11` 固定下来，避免自动选择（合成器没有服务端装饰且存在 `DISPLAY` 时会改用 XWayland）。
- 排查问题时设置 `AWAUI_LINUX_LOG=/tmp/awaui.log` 记录后端与渲染器的选择。

发布为自包含程序，目标机器不需要安装 .NET：

```sh
dotnet publish -c Release -r linux-x64 --self-contained -o publish   # ARM 设备用 linux-arm64
```

最小化安装的系统还需要图形与字体库。下面是本仓库运行时检查镜像（`build/linux-runtime/Dockerfile`）使用的包，另加中日韩字体：

```sh
sudo apt install libwayland-client0 libwayland-egl1 libwayland-cursor0 libxkbcommon0 \
    libx11-6 libxext6 libxi6 libxrandr2 libegl1 libgles2 libegl-mesa0 libgl1-mesa-dri \
    fontconfig fonts-dejavu-core fonts-noto-cjk
```

.NET 的全球化支持另需系统的 `libicu` 包。kiosk 环境通常没有通知服务、托盘或 `zenity` / `kdialog`，使用这些能力前检查
`IsSupported`（见[平台服务参考](platform-services.md)）。应用内确认框建议用应用自己的界面实现。

下文假定应用位于 `/opt/kiosk/MyApp`，以普通用户 `kiosk` 运行（`sudo adduser kiosk`）。

## 专用会话（Wayland）：cage

[cage](https://github.com/cage-kiosk/cage) 是只运行一个应用的合成器，Ubuntu 的 `universe` 仓库提供 `cage` 包。建议在没有图形桌面的
Ubuntu Server 上部署；桌面版需要先停用已有的显示管理器。

```sh
sudo apt install cage
```

`/etc/systemd/system/cage@.service`（基于 cage wiki 的
[Starting Cage on boot with systemd](https://github.com/cage-kiosk/cage/wiki/Starting-Cage-on-boot-with-systemd)，
改动了启动命令、用户与重启策略）：

```ini
[Unit]
Description=Cage kiosk on %I
After=systemd-user-sessions.service plymouth-quit-wait.service
Before=graphical.target
ConditionPathExists=/dev/tty0
Wants=dbus.socket systemd-logind.service
After=dbus.socket systemd-logind.service
Conflicts=getty@%i.service
After=getty@%i.service
# 关闭启动频率限制：应用连续崩溃时也一直重试
StartLimitIntervalSec=0

[Service]
Type=simple
Environment=AWAUI_LINUX_BACKEND=wayland
ExecStart=/usr/bin/cage -- /opt/kiosk/MyApp
ExecStartPost=+sh -c "tty_name='%i'; exec chvt $${tty_name#tty}"
# 用 always 而不是 on-failure：合成器断开时应用会以退出码 0 结束
Restart=always
RestartSec=2
User=kiosk
UtmpIdentifier=%I
UtmpMode=user
TTYPath=/dev/%I
TTYReset=yes
TTYVHangup=yes
TTYVTDisallocate=yes
StandardInput=tty-fail
PAMName=cage

[Install]
WantedBy=graphical.target
Alias=display-manager.service
DefaultInstance=tty7
```

`/etc/pam.d/cage`（cage wiki 原文）：

```
auth           required        pam_unix.so nullok
account        required        pam_unix.so
session        required        pam_unix.so
session        required        pam_systemd.so
```

```sh
sudo systemctl daemon-reload
sudo systemctl enable cage@tty1.service
sudo systemctl set-default graphical.target
sudo reboot
```

- 不要给 cage 加 `-s`：该参数用于**允许**切换虚拟终端。
- 多显示器时 cage 默认把窗口铺到所有输出上（`-m extend`）；只用一块屏幕时加 `-m last`。

## 专用会话（Wayland）：Ubuntu Frame

[Ubuntu Frame](https://ubuntu.com/frame/docs) 是 Canonical 以 snap 提供的单应用显示服务器，主要面向 Ubuntu Core 与设备场景：

```sh
sudo snap install ubuntu-frame --channel=24
sudo snap set ubuntu-frame daemon=true      # Ubuntu Core 默认已启用；启用后 Frame 接管显示器
```

官方教程要求在 Ubuntu Core 上把应用也打包成 snap（连接 `wayland` 接口），由 snapd 管理启动与重启，打包与调试步骤见
[官方教程](https://canonical-ubuntu-frame-documentation.readthedocs-hosted.com/24/tutorial/deploy-graphical-application-with-frame/)。
未打包成 snap 的应用能否连接系统服务方式运行的 Frame，官方文档没有明确说明。AwAUI 应用**没有在 Ubuntu Frame 上验证过**。

## 专用会话（X11）：裸 X 会话

只运行 X 服务器和应用，不需要窗口管理器：应用发现没有支持 EWMH 全屏的窗口管理器时会自行铺满显示器并取得键盘焦点。

```sh
sudo apt install xserver-xorg xinit x11-xserver-utils
```

`/opt/kiosk/session.sh`（`chmod +x`）：

```sh
#!/bin/sh
xset s off -dpms          # 关闭屏幕保护与节能熄屏
export AWAUI_LINUX_BACKEND=x11
exec /opt/kiosk/MyApp
```

`/etc/systemd/system/kiosk.service`：

```ini
[Unit]
Description=X11 kiosk
After=systemd-user-sessions.service
Conflicts=getty@tty1.service
After=getty@tty1.service
StartLimitIntervalSec=0

[Service]
User=kiosk
PAMName=login
TTYPath=/dev/tty1
StandardInput=tty-fail
# -keeptty：Xorg 使用 systemd-logind 时需要
ExecStart=/usr/bin/xinit /opt/kiosk/session.sh -- :0 vt1 -keeptty -nolisten tcp
Restart=always
RestartSec=2

[Install]
WantedBy=multi-user.target
```

```sh
sudo systemctl daemon-reload
sudo systemctl enable --now kiosk.service
```

- 应用退出后 `xinit` 结束 X 服务器，systemd 重启整个会话。
- 如果日志提示只有控制台用户可以启动 X，检查 `/etc/X11/Xwrapper.config` 的 `allowed_users`（`rootonly` / `console` / `anybody`，默认 `console`）。
- 没有窗口管理器时只适合单窗口应用：额外的窗口没有层叠与焦点管理。需要多窗口时在 `session.sh` 里先启动一个窗口管理器（例如 `openbox &`）。

## 限制退出与切换

这些都在系统一侧配置：

| 目标 | 做法 |
|---|---|
| 禁止切换虚拟终端 | cage 不加 `-s`；X11 见下方 `DontVTSwitch` |
| 禁止热键结束 X 服务器 | X11 见下方 `DontZap` |
| 禁止 Ctrl+Alt+Del 重启 | `sudo systemctl mask ctrl-alt-del.target` |
| 禁止切换到其他应用 | 专用会话里不装桌面面板、启动器和终端快捷键 |

`/etc/X11/xorg.conf.d/10-kiosk.conf`：

```
Section "ServerFlags"
    Option "DontVTSwitch" "true"
    Option "DontZap" "true"
EndSection
```

同时保留一条维护通道（例如 SSH）。物理接触、启动引导和外接 USB 设备的防护需要另行处理。`Restart=always` 只处理进程退出，
界面卡死但进程仍在的情况需要应用自己的健康检查。

## 验证范围

可以在已启动的单屏会话里运行仓库的探针（下面是 X11，Wayland 改为 `wayland`）：

```sh
AWAUI_LINUX_BACKEND=x11 dotnet run --project tests/AwAUI.Linux.Runtime.Smoke -f net11.0 -- --software --kiosk --timeout 20
```

检查三条 `PROBE kiosk` 输出：状态依次为 `FullScreen`、`Normal`、`FullScreen`，尺寸单位为逻辑像素。
裸 X11 和浮动窗口合成器下，前后两次应铺满显示器，中间恢复为 480×320；平铺合成器可以自行决定普通窗口尺寸。
强制全屏的专用合成器可能拒绝恢复，此时探针会超时，不能据此判断应用无法全屏启动。

在 Ubuntu 26.04（arm64）容器里验证过以全屏状态启动（软件渲染）：

- X11：Xvfb，无窗口管理器。100% 和 150% 缩放下首帧铺满屏幕，切回普通状态恢复原尺寸，再次全屏正常。焦点事件异步送达，首帧可能仍为 `active=False`。
- Wayland：无头 Weston（没有 `xdg-decoration`）与无头 sway（缩放 1.5）。全屏尺寸正确。
- 以上环境没有托盘宿主与桌面面板，查询与调用托盘、通知接口没有导致崩溃或卡住。

没有验证：真实硬件与 GPU 驱动、触摸屏、多显示器、上述 systemd / PAM / Xorg 配置、Ubuntu Frame。
