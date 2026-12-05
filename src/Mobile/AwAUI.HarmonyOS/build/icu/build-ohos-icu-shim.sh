#!/usr/bin/env bash
set -euo pipefail

usage() {
  echo "Usage: $0 <arch: arm64|x64> <output_dir> [ndk_home]" >&2
  exit 2
}

if [[ $# -lt 2 || $# -gt 3 ]]; then
  usage
fi

RAW_ARCH="$1"
OUT_DIR="${2%/}"
EXPLICIT_NDK="${3:-}"

case "$RAW_ARCH" in
  arm64|arm64-v8a|aarch64|linux-musl-arm64)
    TARGET_TRIPLE="aarch64-linux-ohos"
    ;;
  x64|x86_64|linux-musl-x64)
    TARGET_TRIPLE="x86_64-linux-ohos"
    ;;
  *)
    echo "error: unsupported arch '$RAW_ARCH' (expected arm64 or x64)" >&2
    exit 2
    ;;
esac

resolve_ohos_ndk() {
  local candidate
  for candidate in \
    "${EXPLICIT_NDK}" \
    "${EXPLICIT_NDK:+${EXPLICIT_NDK}/native}" \
    "${OHOS_NDK_HOME:-}" \
    "${OHOS_NDK_HOME:+${OHOS_NDK_HOME}/native}" \
    "${DEVECO_SDK_HOME:+${DEVECO_SDK_HOME}/default/openharmony/native}" \
    "/Applications/DevEco-Studio.app/Contents/sdk/default/openharmony/native"; do
    if [[ -n "$candidate" && -x "${candidate}/llvm/bin/clang" ]]; then
      printf '%s\n' "$candidate"
      return 0
    fi
  done
  return 1
}

if ! NDK="$(resolve_ohos_ndk)"; then
  echo "error: OpenHarmony NDK not found. Pass [ndk_home] or set OHOS_NDK_HOME / DEVECO_SDK_HOME." >&2
  exit 1
fi

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
SRC_FILE="${SCRIPT_DIR}/ohos_icu_shim.c"
CLANG="${NDK}/llvm/bin/clang"
SYSROOT="${NDK}/sysroot"

if [[ ! -f "$SRC_FILE" ]]; then
  echo "error: shim source not found: $SRC_FILE" >&2
  exit 1
fi

mkdir -p "$OUT_DIR"

COMMON_FLAGS=(
  "--target=${TARGET_TRIPLE}"
  "--sysroot=${SYSROOT}"
  "-O2"
  "-fPIC"
  "-fvisibility=hidden"
  "-shared"
  "-Wall"
  "-Wextra"
  "-Werror"
  "-fuse-ld=lld"
  "-Wl,-s"
  "-Wl,--no-as-needed"
  "-licu"
)

"$CLANG" "${COMMON_FLAGS[@]}" \
  "-Wl,-soname,libicuuc.so" \
  "$SRC_FILE" \
  -o "${OUT_DIR}/libicuuc.so"

"$CLANG" "${COMMON_FLAGS[@]}" \
  "-Wl,-soname,libicui18n.so" \
  "$SRC_FILE" \
  -o "${OUT_DIR}/libicui18n.so"
