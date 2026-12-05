#!/usr/bin/env bash
set -euo pipefail

resolve_ohos_ndk() {
  if [[ -n "${OHOS_NDK_HOME:-}" ]]; then
    if [[ -x "${OHOS_NDK_HOME}/llvm/bin/clang" ]]; then
      printf '%s\n' "${OHOS_NDK_HOME}"
      return 0
    fi
    if [[ -x "${OHOS_NDK_HOME}/native/llvm/bin/clang" ]]; then
      printf '%s\n' "${OHOS_NDK_HOME}/native"
      return 0
    fi
  fi

  if [[ -n "${DEVECO_SDK_HOME:-}" && -x "${DEVECO_SDK_HOME}/default/openharmony/native/llvm/bin/clang" ]]; then
    printf '%s\n' "${DEVECO_SDK_HOME}/default/openharmony/native"
    return 0
  fi

  local default_mac_ndk="/Applications/DevEco-Studio.app/Contents/sdk/default/openharmony/native"
  if [[ -x "${default_mac_ndk}/llvm/bin/clang" ]]; then
    printf '%s\n' "${default_mac_ndk}"
    return 0
  fi

  return 1
}

if ! NDK="$(resolve_ohos_ndk)"; then
  echo "error: OpenHarmony NDK not found. Set OHOS_NDK_HOME or DEVECO_SDK_HOME, or install DevEco Studio." >&2
  exit 1
fi

CLANG="${NDK}/llvm/bin/clang"
SYSROOT="${NDK}/sysroot"

has_sysroot=0
args=()
while [[ $# -gt 0 ]]; do
  arg="$1"
  shift
  case "$arg" in
    --target=aarch64-linux-musl|--target=aarch64-unknown-linux-musl)
      args+=(--target=aarch64-linux-ohos)
      ;;
    --target=x86_64-linux-musl|--target=x86_64-unknown-linux-musl)
      args+=(--target=x86_64-linux-ohos)
      ;;
    -target|--target)
      if [[ $# -gt 0 ]]; then
        next="$1"
        shift
        case "$next" in
          aarch64-linux-musl|aarch64-unknown-linux-musl)
            args+=(--target=aarch64-linux-ohos)
            ;;
          x86_64-linux-musl|x86_64-unknown-linux-musl)
            args+=(--target=x86_64-linux-ohos)
            ;;
          *)
            args+=("$arg" "$next")
            ;;
        esac
      else
        args+=("$arg")
      fi
      ;;
    -fuse-ld=bfd)
      args+=(-fuse-ld=lld)
      ;;
    --sysroot=*)
      has_sysroot=1
      args+=("$arg")
      ;;
    --sysroot)
      has_sysroot=1
      args+=("$arg")
      if [[ $# -gt 0 ]]; then
        args+=("$1")
        shift
      fi
      ;;
    *)
      args+=("$arg")
      ;;
  esac
done

if [[ "$has_sysroot" -eq 0 ]]; then
  args=("--sysroot=${SYSROOT}" "${args[@]}")
fi

exec "$CLANG" "${args[@]}"
