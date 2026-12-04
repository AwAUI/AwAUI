#!/usr/bin/env bash
set -euo pipefail
NDK="${OHOS_NDK_HOME:-/Applications/DevEco-Studio.app/Contents/sdk/default/openharmony/native}"
CLANG="$NDK/llvm/bin/aarch64-unknown-linux-ohos-clang"
args=()
for arg in "$@"; do
  case "$arg" in
    --target=aarch64-linux-musl)
      args+=(--target=aarch64-linux-ohos)
      ;;
    *)
      args+=("$arg")
      ;;
  esac
done
exec "$CLANG" "${args[@]}"
