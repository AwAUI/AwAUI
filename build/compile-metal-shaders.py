#!/usr/bin/env python3
"""
Maintainer script: precompiles MetalShaders.cs into src/Rhi/AwAUI.Rhi.Metal/MetalShaders.Bytecode.g.cs.
Requires macOS Xcode MetalToolchain (`xcodebuild -downloadComponent MetalToolchain`).
Normal .NET builds consume the checked-in MetalShaders.Bytecode.g.cs and do not require Xcode/MetalToolchain.
"""
from bisect import bisect_left
from collections import defaultdict
import ctypes
from pathlib import Path
import re
import struct
import subprocess
import tempfile
import zlib

REPO_ROOT = Path(__file__).resolve().parent.parent
SHADERS_CS = REPO_ROOT / "src" / "Rhi" / "AwAUI.Rhi.Metal" / "MetalShaders.cs"
OUT_CS = REPO_ROOT / "src" / "Rhi" / "AwAUI.Rhi.Metal" / "MetalShaders.Bytecode.g.cs"


def fnv1a(s: bytes, seed: int = 2166136261) -> int:
    h = seed
    for ch in s:
        h ^= ch
        h = (h * 16777619) & 0xFFFFFFFF
    return h


def compile_metallib(src: str, std: str, sdk: str = "macosx", extra_args: list[str] | None = None) -> bytes:
    with tempfile.TemporaryDirectory() as tmp:
        tmp_dir = Path(tmp)
        msl_path = tmp_dir / "AwAUI.metal"
        air_path = tmp_dir / "AwAUI.air"
        lib_path = tmp_dir / "AwAUI.metallib"
        msl_path.write_text(src, encoding="utf-8")
        cmd = [
            "xcrun", "-sdk", sdk, "metal",
            f"-std={std}",
            *(extra_args or []),
            "-O2", "-fno-record-sources", "-g0", "-Wall", "-Wextra", "-Werror",
            "-c", str(msl_path), "-o", str(air_path),
        ]
        subprocess.run(cmd, check=True)
        subprocess.run(
            ["xcrun", "-sdk", sdk, "metallib", str(air_path), "-o", str(lib_path)],
            check=True,
        )
        return lib_path.read_bytes()


def extract_msl_const(cs: str, name: str) -> str:
    m = re.search(rf'\bconst\s+string\s+{re.escape(name)}\s*=\s*"""\n(.*?)\n\s*""";', cs, flags=re.S)
    if not m:
        raise RuntimeError(f"Could not find MSL raw string constant '{name}' in {SHADERS_CS}")
    return m.group(1)


def compress_deflate(data: bytes) -> bytes:
    """4-byte little-endian uncompressed length + raw DEFLATE (level 9), compatible with DeflateStream."""
    comp = zlib.compressobj(level=9, method=zlib.DEFLATED, wbits=-15)
    payload = comp.compress(data) + comp.flush()
    out = struct.pack("<I", len(data)) + payload
    # Round-trip integrity check
    if zlib.decompress(out[4:], -15) != data:
        raise RuntimeError("Deflate round-trip verification failed")
    return out


def lzfse(data: bytes) -> bytes:
    # libcompression is part of macOS. Use the same codec and ABI as the runtime decoder.
    lib = ctypes.CDLL("/usr/lib/libcompression.dylib")
    enc = lib.compression_encode_buffer
    dec = lib.compression_decode_buffer
    for fn in (enc, dec):
        fn.restype = ctypes.c_size_t
        fn.argtypes = (ctypes.c_void_p, ctypes.c_size_t, ctypes.c_void_p, ctypes.c_size_t,
                       ctypes.c_void_p, ctypes.c_uint32)
    buf = ctypes.create_string_buffer(len(data) + 4096)
    size = enc(buf, len(buf), data, len(data), None, 0x801)
    check = ctypes.create_string_buffer(len(data) + 1)
    if not size or dec(check, len(check), buf, size, None, 0x801) != len(data) or check.raw[:-1] != data:
        raise RuntimeError("LZFSE round-trip verification failed")
    return buf.raw[:size]


DELTA_BLOCK = 8192


def generic_delta(apple: bytes, generic: bytes) -> bytes:
    """Forward patch over the Apple prefix: source >= destination, so no base copy is needed."""
    k = 10
    base = apple[:len(generic)]
    positions = defaultdict(list)
    for j in range(len(base) - k + 1):
        positions[base[j:j + k]].append(j)
    packed = bytearray()
    block = bytearray()
    check = bytearray(base)
    check.extend(bytes(len(generic) - len(base)))

    def flush():
        if block:
            payload = lzfse(bytes(block))
            packed.extend(struct.pack("<HH", len(payload), len(block)))
            packed.extend(payload)
            block.clear()

    def emit(start, end, source, count):
        # Complete records only. Even a future large literal run fits the fixed stack buffer.
        while end - start > DELTA_BLOCK - 8:
            emit(start, start + DELTA_BLOCK - 8, 0, 0)
            start += DELTA_BLOCK - 8
        if len(block) + 8 + end - start > DELTA_BLOCK:
            flush()
        # A relative distance is often constant across many records and compresses better.
        block.extend(struct.pack("<HHI", end - start, count, source - end if count else 0))
        block.extend(generic[start:end])
        check[start:end] = generic[start:end]
        check[end:end + count] = check[source:source + count]

    i = start = 0
    while i <= len(generic) - k:
        offsets = positions.get(generic[i:i + k], ())
        index = bisect_left(offsets, i)
        if index == len(offsets):
            i += 1
            continue
        source = offsets[index]
        count = k
        while (count < 65535 and source + count < len(base)
               and base[source + count] == generic[i + count]):
            count += 1
        emit(start, i, source, count)
        i += count
        start = i
    if start < len(generic):
        emit(start, len(generic), 0, 0)
    flush()
    if check != generic:
        raise RuntimeError("Generic metallib patch verification failed")
    return bytes(packed)


def format_bytes(name: str, data: bytes, mac=False) -> str:
    packed = data if mac else compress_deflate(data)
    lines = [
        f"    // LZFSE ({len(packed)} B)" if mac else
        f"    // Raw DEFLATE (4-byte LE uncompressed length = {len(data)} B, compressed = {len(packed)} B)",
        f"    internal static ReadOnlySpan<byte> {name} =>",
        "    [",
    ]
    for i in range(0, len(packed), 24):
        chunk = ", ".join(f"0x{b:02X}" for b in packed[i : i + 24])
        lines.append(f"        {chunk},")
    lines.append("    ];")
    return "\n".join(lines)


def main() -> None:
    cs = SHADERS_CS.read_text(encoding="utf-8")
    generic_src = extract_msl_const(cs, "Source")
    apple_src = generic_src + extract_msl_const(cs, "FbFetchExtension")

    apple_bytes = compile_metallib(
        apple_src + "\n", "metal3.0", sdk="macosx", extra_args=["-mmacosx-version-min=13.0"]
    )
    generic_bytes = compile_metallib(
        generic_src + "\n", "macos-metal2.0", sdk="macosx", extra_args=["-mmacosx-version-min=11.0"]
    )
    ios_apple_bytes = compile_metallib(
        apple_src + "\n", "metal3.0", sdk="iphoneos", extra_args=["-mios-version-min=15.0"]
    )
    ios_sim_apple_bytes = compile_metallib(
        apple_src + "\n", "metal3.0", sdk="iphonesimulator", extra_args=["-mios-simulator-version-min=15.0"]
    )
    ios_sim_generic_bytes = compile_metallib(
        generic_src + "\n", "metal3.0", sdk="iphonesimulator", extra_args=["-mios-simulator-version-min=15.0"]
    )

    out = "\n".join([
        "// <auto-generated />",
        "// Precompiled Metal libraries (xcrun metal -O2 -fno-record-sources -g0 + metallib) from MetalShaders.cs.",
        "// Regenerate via: python3 build/compile-metal-shaders.py",
        "using System;",
        "",
        "namespace AwAUI.Rhi.Metal;",
        "",
        "internal static partial class MetalShaders",
        "{",
        "    // Binary archive keys use the original DEFLATE representation, not the storage codec.",
        f"    internal const uint AppleFingerprint = {fnv1a(compress_deflate(apple_bytes))}u;",
        f"    internal const uint GenericFingerprint = {fnv1a(compress_deflate(generic_bytes))}u;",
        f"    internal const int AppleLength = {len(apple_bytes)};",
        f"    internal const int GenericLength = {len(generic_bytes)};",
        f"    internal const int PatchBlockSize = {DELTA_BLOCK};",
        format_bytes("AppleMetallib", lzfse(apple_bytes), mac=True),
        "",
        format_bytes("GenericPatch", generic_delta(apple_bytes, generic_bytes), mac=True),
        "",
        format_bytes("IosAppleMetallib", ios_apple_bytes),
        "",
        format_bytes("IosSimulatorAppleMetallib", ios_sim_apple_bytes),
        "",
        format_bytes("IosSimulatorMetallib", ios_sim_generic_bytes),
        "}",
        "",
    ])
    OUT_CS.write_text(out, encoding="utf-8")
    print(
        f"Generated {OUT_CS}: "
        f"AppleMetallib={len(apple_bytes)} B, "
        f"GenericMetallib={len(generic_bytes)} B, "
        f"IosAppleMetallib={len(ios_apple_bytes)} B, "
        f"IosSimulatorAppleMetallib={len(ios_sim_apple_bytes)} B, "
        f"IosSimulatorMetallib={len(ios_sim_generic_bytes)} B"
    )


if __name__ == "__main__":
    main()
