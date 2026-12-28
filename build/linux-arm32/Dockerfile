# Match the original ARMv7 toolchain's glibc 2.28. This image is only a build/test host.
FROM debian:buster-slim
RUN printf '%s\n' \
       'deb http://archive.debian.org/debian buster main' \
       'deb http://archive.debian.org/debian-security buster/updates main' \
       > /etc/apt/sources.list \
    && printf '%s\n' \
       'Acquire::Check-Valid-Until "false";' \
       'Acquire::https::Verify-Peer "false";' \
       'Acquire::https::Verify-Host "false";' \
       > /etc/apt/apt.conf.d/99snapshot \
    && apt-get update \
    && apt-get install -y --no-install-recommends binutils-arm-linux-gnueabihf \
       gcc-arm-linux-gnueabihf libc6-dev-armhf-cross qemu-user-static \
    && rm -rf /var/lib/apt/lists/*
