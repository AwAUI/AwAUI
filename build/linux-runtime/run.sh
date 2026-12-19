#!/usr/bin/env bash
# AwAUI Linux 运行时检查（AT-SPI 无障碍、StatusNotifierItem 托盘 + DBusMenu）的宿主驱动。
#
#   1. 把 tests/AwAUI.Linux.Runtime.Smoke 发布为自包含的 linux-<arch> 可执行文件（不需要容器里装 .NET）；
#   2. 构建 build/linux-runtime/Dockerfile（Ubuntu + at-spi2-core + Xvfb/xdotool + 无头 sway/Weston + libatspi + Orca）；
#   3. 在容器里对每个后端运行 container-run.sh，日志写到 artifacts/linux-runtime/<backend>/。
#
# 用法：build/linux-runtime/run.sh [--tfm net10.0|net11.0] [--backends "x11 wayland"] [--no-orca]
#                                  [--apt-mirror URL] [--skip-publish] [--remove-image]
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
IMAGE=${AWAUI_RUNTIME_IMAGE:-awaui-linux-runtime:local}

while [ $# -gt 0 ]; do
  case "$1" in
    --tfm) TFM=$2; shift 2 ;;
    --backends) BACKENDS=$2; shift 2 ;;
    --no-orca) RUN_ORCA=0; shift ;;
    --apt-mirror) APT_MIRROR=$2; shift 2 ;;
    --skip-publish) PUBLISH=0; shift ;;
    --remove-image) REMOVE_IMAGE=1; shift ;;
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
