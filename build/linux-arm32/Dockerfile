# Match the original ARMv7 toolchain's glibc 2.28. This image is only a build/test host.
FROM debian:buster-slim@sha256:bb3dc79fddbca7e8903248ab916bb775c96ec61014b3d02b4f06043b604726dc
RUN printf '%s\n' \
       'deb http://archive.debian.org/debian buster main' \
       'deb http://archive.debian.org/debian-security buster/updates main' \
       > /etc/apt/sources.list \
    && apt-get -o Acquire::Check-Valid-Until=false update \
    && apt-get install -y --no-install-recommends binutils-arm-linux-gnueabihf \
       gcc-arm-linux-gnueabihf libc6-dev-armhf-cross qemu-user-static \
    && rm -rf /var/lib/apt/lists/*
