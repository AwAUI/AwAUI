#!/bin/sh
# apt-get install，但先用 16 个并行的 apt-helper 下载 .deb（每个请求的往返延迟大时比 apt 自己逐个下载快很多），
# 再由 apt-get 校验并安装；并行下载失败的包由 apt-get 自己补下载。用法：apt-fast-install.sh 包名...
set -eu
mkdir -p /var/cache/apt/archives/partial
apt-get install -y --no-install-recommends --print-uris "$@" \
  | sed -n "s/^'\([^']*\)' \([^ ]*\) .*/\1 \2/p" \
  | xargs -r -P 16 -n 2 sh -c '/usr/lib/apt/apt-helper -o APT::Sandbox::User=root download-file "$0" "/var/cache/apt/archives/$1" >/dev/null 2>&1 || true'
apt-get install -y --no-install-recommends "$@"
apt-get clean
