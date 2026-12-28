#!/bin/sh
set -eu
cd /out
link() {
    output=$1
    shift
    arm-linux-gnueabihf-gcc -std=c11 -Wall -Wextra -Werror -Os -fPIE -marm \
        -ffunction-sections -fdata-sections -march=armv7-a -mfpu=neon-vfpv4 -mfloat-abi=hard \
        -pie -Wl,-z,relro,-z,now,-z,noexecstack -Wl,--build-id=sha1,--as-needed,--discard-all,--gc-sections,--eh-frame-hdr \
        -s -o "$output" "$@" /tools/time32.c smoke.o -Wl,--start-group \
        /runtime/libbootstrapper.o /runtime/libRuntime.WorkstationGC.a \
        /runtime/libeventpipe-disabled.a /runtime/libstandalonegc-disabled.a \
        /runtime/libaotminipal.a /runtime/libstdc++compat.a /runtime/libSystem.Native.a \
        /runtime/libSystem.IO.Compression.Native.a /runtime/libSystem.Net.Security.Native.a \
        /runtime/libSystem.Security.Cryptography.Native.OpenSsl.a /runtime/libz.a \
        /runtime/libbrotlienc.a /runtime/libbrotlidec.a /runtime/libbrotlicommon.a /runtime/libzstd.a \
        -Wl,--end-group -pthread -ldl -lrt -lm

    # Compare numeric version components, including patch levels such as GLIBC_2.2.5.
    versions=$(LC_ALL=C arm-linux-gnueabihf-readelf --wide --version-info "$output")
    required=$(printf '%s\n' "$versions" | sed -n 's/.*Name: GLIBC_\([^ ]*\).*/\1/p' | sort -V | tail -n 1)
    echo "$output requires GLIBC_$required (target GLIBC_2.28)"
    test -n "$required" && test "$(printf '%s\n' 2.28 "$required" | sort -V | tail -n 1)" = 2.28 || exit 1
}

# Keep the kernel fixture out of the device executable.
link AwAUI.Framebuffer.Smoke
link simulator /tools/fixture.c -Wl,--wrap=ioctl,--wrap=poll
arm-linux-gnueabihf-readelf -h AwAUI.Framebuffer.Smoke
tar --format=ustar --owner=0 --group=0 --mode=0755 -czf framebuffer-linux-arm.tar.gz AwAUI.Framebuffer.Smoke
