# AwAUI Linux 运行时检查镜像：会话总线 + AT-SPI 注册表 + Xvfb + xdotool / 无头 sway（Weston 后备） + libatspi 客户端 + Orca。
# 被测应用（tests/AwAUI.Linux.Runtime.Smoke 的自包含 linux 发布产物）与检查脚本在运行时挂载，镜像本身不含 .NET。
# 由 build/linux-runtime/run.sh 构建与驱动；单独构建：docker build -t awaui-linux-runtime build/linux-runtime
ARG BASE_IMAGE=ubuntu:26.04
FROM ${BASE_IMAGE}

ENV DEBIAN_FRONTEND=noninteractive \
    LANG=C.UTF-8 \
    LC_ALL=C.UTF-8

# 可选的 apt 镜像（例如 http://mirrors.aliyun.com/ubuntu），只替换基础镜像 deb822 源里的主机部分
ARG APT_MIRROR=
RUN echo 'Acquire::Retries "10";' > /etc/apt/apt.conf.d/80-retries \
 && if [ -n "$APT_MIRROR" ]; then \
      sed -i -E "s#^URIs: http://(archive|ports|security)\.ubuntu\.com/ubuntu(-ports)?/?#URIs: ${APT_MIRROR%/}/#" \
        /etc/apt/sources.list.d/ubuntu.sources; \
    fi

# - dbus / dbus-x11：会话总线（dbus-run-session）
# - at-spi2-core：at-spi-bus-launcher、at-spi2-registryd；gir1.2-atspi-2.0 + python3-gi：Atspi 客户端
# - xvfb + xdotool：X11 显示，xdotool 把输入焦点交给被测窗口（没有窗口管理器时窗口不会自己变成活动窗口）
# - sway（wlroots 无头后端）：Wayland 显示，新窗口自动获得焦点（xdg_toplevel activated）；weston 作为没有 sway 时的后备
# - mesa：EGL / GLES 软件渲染（应用失败时自动回退软件）
# - libglib2.0-bin：gdbus 命令行；python3-dbus 不需要，检查脚本只用 Gio
# - libicu / fontconfig / 字体：.NET 全球化与文本排版
RUN apt-get update \
 && apt-get install -y --no-install-recommends \
      ca-certificates dbus dbus-x11 at-spi2-core \
      python3 python3-gi gir1.2-atspi-2.0 gir1.2-glib-2.0 libglib2.0-bin \
      xvfb xauth x11-utils xdotool sway weston \
      libegl1 libgles2 libegl-mesa0 libgl1-mesa-dri libglvnd0 libvulkan1 \
      libx11-6 libxext6 libxi6 libxrandr2 libxtst6 libxkbcommon0 \
      libwayland-client0 libwayland-egl1 libwayland-cursor0 \
      fontconfig fonts-dejavu-core fonts-noto-color-emoji \
 && (apt-get install -y --no-install-recommends '^libicu[0-9]+$' || true) \
 && rm -rf /var/lib/apt/lists/* \
 && rm -f /etc/machine-id && dbus-uuidgen --ensure=/etc/machine-id

# 可选的屏幕阅读器冒烟（orca_smoke.sh）：Orca + speech-dispatcher。单独一层，体积大、与上面的检查无关；
# 构建时传 --build-arg WITH_ORCA=0 可以省掉。
ARG WITH_ORCA=1
RUN if [ "$WITH_ORCA" = "1" ]; then \
      apt-get update \
      && apt-get install -y --no-install-recommends orca speech-dispatcher \
      && rm -rf /var/lib/apt/lists/*; \
    fi

WORKDIR /work
