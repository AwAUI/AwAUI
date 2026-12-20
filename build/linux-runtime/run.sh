#!/usr/bin/env bash
# AwAUI Linux 运行时检查（AT-SPI 无障碍、StatusNotifierItem 托盘 + DBusMenu）的宿主驱动。
#
#   1. 把 tests/AwAUI.Linux.Runtime.Smoke 发布为自包含的 linux-<arch> 可执行文件（不需要容器里装 .NET）；
#   2. 构建 build/linux-runtime/Dockerfile（Ubuntu + at-spi2-core + Xvfb/xdotool + 无头 sway/Weston + libatspi + Orca）；
#   3. 在容器里对每个后端运行 container-run.sh，日志写到 artifacts/linux-runtime/<backend>/。
#
# 用法：build/linux-runtime/run.sh [--tfm net10.0|net11.0] [--backends "x11 wayland"] [--no-orca]
#                                  [--apt-mirror URL] [--skip-publish] [--remove-image]
#                                  [--desktop "kde gnome"] [--probe-backend gtk|gtk3] [--flatpak] [--kmail] [--snap]
#
# --desktop：改为对真实桌面宿主检查（Dockerfile.desktop，Debian trixie）：KDE Plasma 的系统托盘 / GNOME Shell 的 AppIndicator
# 扩展显示托盘图标与菜单（xdotool 真实输入，截图为证），分享经真实 xdg-desktop-portal（-kde / -gtk）或 xdg-email 打开
# Thunderbird / Evolution 的撰写窗口（AT-SPI 读主题、正文与附件）。--backends 指定会话类型（x11 / wayland），
# 日志与截图写到 artifacts/linux-desktop/<desktop>-<session>/。apt 镜像参数换成 Debian 镜像（例如 http://mirrors.aliyun.com/debian）。
# --probe-backend gtk：探针改用 GTK 宿主后端（AwAUI.Linux.Gtk，GDK 按会话连 X11 或 Wayland），日志写到 <desktop>-<session>-gtk/。
# --probe-backend gtk3：同样是 GTK 宿主后端，但只对探针进程屏蔽 GTK 4（GNOME Shell 照常用 GTK 4），日志写到 <desktop>-<session>-gtk3/。
# --desktop kde-fedora：同样的检查在 Fedora 43 镜像（Dockerfile.desktop-fedora，Plasma 6.7、portal-kde 6.7）里运行，日志写到 kde-fedora-<session>/。
# --flatpak（与 --desktop 一起用）：在桌面镜像上加 Flatpak 与 freedesktop 运行时（Dockerfile.desktop-flatpak），
# 把探针打成 Flatpak 在沙箱里检查托盘与分享（flatpak-run.sh），日志写到 <desktop>-flatpak-<session>/。默认的容器里 bubblewrap
# 无法创建命名空间（"Creating new namespace failed: Operation not permitted"），所以放宽到 bwrap 能运行的最小集合：
# seccomp 与 systempaths 不受限（否则不能 unshare / 挂载 proc）、CAP_SYS_ADMIN（命名空间与挂载）、CAP_NET_ADMIN（新网络命名空间的 loopback）。
# --kmail（与 --desktop kde / kde-fedora 一起用）：在 KDE 镜像上加 KMail 与 Akonadi（Dockerfile.desktop-kmail），KMail 设为 mailto 默认程序，
# 检查经 portal-kde 与 xdg-email 的分享（主题、正文与附件经 AT-SPI 从 KMail 撰写窗口读出），日志写到 <desktop>-kmail-<session>/。
# --snap（与 --desktop 一起用，目前用 gnome / kde 的 Debian 镜像）：在桌面镜像上加 systemd 与 snapd（Dockerfile.desktop-snap），容器以 systemd
# 为 PID 1 运行（--privileged --cgroupns=host，挂载宿主 cgroup），把探针打成 core24 上严格约束的 snap（snap-build.sh），在 snap 沙箱里
# 检查托盘与分享（snap-run.sh），日志写到 <desktop>-snap-<session>/。基础快照 core24 在容器里从 Snap Store 安装，需要网络。
# 容器内核（Docker Desktop 的 LinuxKit）没有 AppArmor：snapd 报告 partial 约束，mount 命名空间、私有 /tmp、seccomp 与 cgroup 跟踪照常生效，
# 但 AppArmor 负责的 D-Bus 与文件访问规则不生效。
# 在 macOS（Apple 芯片）与 Linux 上都可运行；容器架构跟随宿主（arm64 → linux-arm64，x86_64 → linux-x64）。
set -euo pipefail

ROOT=$(cd "$(dirname "$0")/../.." && pwd)
HERE=$ROOT/build/linux-runtime
TFM=net10.0
BACKENDS="x11 wayland"
RUN_ORCA=1
APT_MIRROR=${APT_MIRROR:-}
PUBLISH=1
REMOVE_IMAGE=0
DESKTOPS=
PROBE_BACKEND=
FLATPAK=0
KMAIL=0
SNAP=0
IMAGE=${AWAUI_RUNTIME_IMAGE:-awaui-linux-runtime:local}

while [ $# -gt 0 ]; do
  case "$1" in
    --tfm) TFM=$2; shift 2 ;;
    --backends) BACKENDS=$2; shift 2 ;;
    --no-orca) RUN_ORCA=0; shift ;;
    --apt-mirror) APT_MIRROR=$2; shift 2 ;;
    --skip-publish) PUBLISH=0; shift ;;
    --remove-image) REMOVE_IMAGE=1; shift ;;
    --desktop) DESKTOPS=$2; shift 2 ;;
    --probe-backend) PROBE_BACKEND=$2; shift 2 ;;
    --flatpak) FLATPAK=1; shift ;;
    --kmail) KMAIL=1; shift ;;
    --snap) SNAP=1; shift ;;
    *) echo "unknown option $1" >&2; exit 2 ;;
  esac
done

case "$(uname -m)" in
  arm64|aarch64) RID=linux-arm64 ;;
  x86_64|amd64) RID=linux-x64 ;;
  *) echo "unsupported host architecture $(uname -m)" >&2; exit 2 ;;
esac

ART=$ROOT/artifacts/linux-runtime
PROBE_DIR=$ART/probe-$TFM-$RID
mkdir -p "$ART"

if [ $PUBLISH -eq 1 ]; then
  echo ">> publishing probe ($TFM, $RID)"
  dotnet publish "$ROOT/tests/AwAUI.Linux.Runtime.Smoke/AwAUI.Linux.Runtime.Smoke.csproj" \
    -c Release -f "$TFM" -r "$RID" --self-contained -o "$PROBE_DIR" -nologo -v:q
fi

if [ -n "$DESKTOPS" ]; then
  DART=$ROOT/artifacts/linux-desktop
  mkdir -p "$DART"
  rc=0
  for d in $DESKTOPS; do
    dimage=awaui-linux-desktop:$d
    echo ">> building image $dimage"
    if [ "$d" = "kde-fedora" ]; then
      docker build -f "$HERE/Dockerfile.desktop-fedora" -t "$dimage" "$HERE"
    else
      docker build ${APT_MIRROR:+--build-arg APT_MIRROR=$APT_MIRROR} --build-arg DESKTOP="$d" \
        -f "$HERE/Dockerfile.desktop" -t "$dimage" "$HERE"
    fi
    if [ $FLATPAK -eq 1 ]; then
      echo ">> building image $dimage-flatpak"
      docker build --build-arg DESKTOP="$d" -f "$HERE/Dockerfile.desktop-flatpak" -t "$dimage-flatpak" "$HERE"
      echo ">> running $d Flatpak checks: $BACKENDS"
      # shellcheck disable=SC2086
      docker run --rm --init --shm-size=1g --security-opt seccomp=unconfined --security-opt systempaths=unconfined \
        --cap-add SYS_ADMIN --cap-add NET_ADMIN \
        -v "$PROBE_DIR:/probe:ro" -v "$HERE:/checks:ro" -v "$DART:/out" \
        "$dimage-flatpak" bash /checks/flatpak-run.sh "$d" $BACKENDS || rc=$?
      if [ $REMOVE_IMAGE -eq 1 ]; then docker image rm "$dimage-flatpak" "$dimage" >/dev/null || true; fi
      continue
    fi
    if [ $SNAP -eq 1 ]; then
      echo ">> building image $dimage-snap"
      docker build --build-arg DESKTOP="$d" -f "$HERE/Dockerfile.desktop-snap" -t "$dimage-snap" "$HERE"
      cname=awaui-snap-$d-$$
      echo ">> running $d snap checks: $BACKENDS (container $cname, systemd as PID 1)"
      docker run -d --name "$cname" --privileged --cgroupns=host -v /sys/fs/cgroup:/sys/fs/cgroup:rw \
        --tmpfs /run --tmpfs /run/lock --shm-size=1g \
        -v "$PROBE_DIR:/probe:ro" -v "$HERE:/checks:ro" -v "$DART:/out" "$dimage-snap" >/dev/null
      # shellcheck disable=SC2086
      docker exec "$cname" bash /checks/snap-run.sh "$d" $BACKENDS || rc=$?
      docker rm -f "$cname" >/dev/null
      if [ $REMOVE_IMAGE -eq 1 ]; then docker image rm "$dimage-snap" "$dimage" >/dev/null || true; fi
      continue
    fi
    if [ $KMAIL -eq 1 ]; then
      echo ">> building image $dimage-kmail"
      docker build --build-arg DESKTOP="$d" -f "$HERE/Dockerfile.desktop-kmail" -t "$dimage-kmail" "$HERE"
      echo ">> running $d KMail checks: $BACKENDS"
      # shellcheck disable=SC2086
      docker run --rm --init --shm-size=1g -e MAILERS=kmail ${PROBE_BACKEND:+-e PROBE_BACKEND=$PROBE_BACKEND} \
        -v "$PROBE_DIR:/probe:ro" -v "$HERE:/checks:ro" -v "$DART:/out" \
        "$dimage-kmail" bash /checks/desktop-run.sh "$d-kmail" $BACKENDS || rc=$?
      if [ $REMOVE_IMAGE -eq 1 ]; then docker image rm "$dimage-kmail" "$dimage" >/dev/null || true; fi
      continue
    fi
    echo ">> running $d checks: $BACKENDS"
    # shellcheck disable=SC2086
    docker run --rm --init --shm-size=1g ${PROBE_BACKEND:+-e PROBE_BACKEND=$PROBE_BACKEND} \
      -v "$PROBE_DIR:/probe:ro" -v "$HERE:/checks:ro" -v "$DART:/out" \
      "$dimage" bash /checks/desktop-run.sh "$d" $BACKENDS || rc=$?
    if [ $REMOVE_IMAGE -eq 1 ]; then docker image rm "$dimage" >/dev/null || true; fi
  done
  echo ">> logs: $DART"
  exit $rc
fi

echo ">> building image $IMAGE"
docker build ${APT_MIRROR:+--build-arg APT_MIRROR=$APT_MIRROR} -t "$IMAGE" "$HERE"

echo ">> running checks: $BACKENDS"
rc=0
# shellcheck disable=SC2086
docker run --rm --init \
  -e RUN_ORCA=$RUN_ORCA \
  -v "$PROBE_DIR:/probe:ro" \
  -v "$HERE:/checks:ro" \
  -v "$ART:/out" \
  "$IMAGE" bash /checks/container-run.sh $BACKENDS || rc=$?

if [ $REMOVE_IMAGE -eq 1 ]; then docker image rm "$IMAGE" >/dev/null || true; fi
echo ">> logs: $ART"
exit $rc
