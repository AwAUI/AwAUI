#!/usr/bin/env python3
"""
AwAUI HarmonyOS NEXT / OpenHarmony ICU Data Trimming & Filter Generator.

Supports:
  1. Generating an official ICU4C `icu-filter.json` (--locales ... --out-filter ...)
     for `icupkg` / ICU data builder keeping only requested locales + `root` +
     essential CLDR trees (`coll`, `brkitr`, `curr`, `lang`, `region`, `zone`).
  2. Filtering an existing ICU `.dat` binary package (--input-dat ... --output-dat ...)
     by parsing its standard `DataHeader` (magic 0xDA 0x27) and `UDataOffsetTOC`,
     dropping unrequested locale resources, and writing a valid 16-byte-aligned
     trimmed `.dat` archive with recalculated offsets.
"""

from __future__ import annotations

import argparse
import json
import os
import re
import struct
import sys
from pathlib import Path
from typing import Dict, Iterable, List, Set, Tuple


ESSENTIAL_EXACT_STEMS: Set[str] = {
    "root",
    "pool",
    "res_index",
    "supplementaldata",
    "zoneinfo64",
    "metazones",
    "windowszones",
    "timezonetypes",
    "numberingsystems",
    "likelysubtags",
    "currencynumericcodes",
    "dayperiods",
    "genderlist",
    "keytypedata",
    "metadata",
    "plurals",
    "postalcodedata",
    "subdivisions",
    "units",
    "ucadata",
    "unames",
    "uprops",
    "ubidi",
    "ucase",
    "ulayout",
    "uemoji",
    "pnames",
    "cnvalias",
    "invuca",
    "confusables",
}

ESSENTIAL_PREFIXES: Tuple[str, ...] = (
    "nfkc",
    "nfc",
    "uts46",
    "ucadata",
    "unames",
    "zoneinfo",
    "metazones",
    "windowszones",
    "numberingsystems",
    "likelysubtags",
    "supplementaldata",
)

BRKITR_CORE_PREFIXES: Tuple[str, ...] = (
    "char",
    "line",
    "sent",
    "title",
    "word",
)

DEFAULT_SCRIPT_FOR_LOCALE: Dict[str, str] = {
    "zh_CN": "Hans",
    "zh_SG": "Hans",
    "zh_MY": "Hans",
    "zh_TW": "Hant",
    "zh_HK": "Hant",
    "zh_MO": "Hant",
}


def parse_locales(raw: str) -> List[str]:
    """Split semicolon/comma/whitespace-delimited BCP-47 or ICU locale tags."""
    if not raw or not raw.strip():
        return ["zh-CN", "en-US"]
    tokens = [t.strip() for t in re.split(r"[;,\s]+", raw.strip()) if t.strip()]
    seen: Set[str] = set()
    ordered: List[str] = []
    for tok in tokens:
        icu_tag = normalize_to_icu_locale(tok)
        if icu_tag and icu_tag not in seen:
            seen.add(icu_tag)
            ordered.append(icu_tag)
    return ordered or ["zh_CN", "en_US"]


def normalize_to_icu_locale(tag: str) -> str:
    """Normalize a locale tag (e.g. 'zh-CN' or 'zh_Hans_CN') to ICU underscore form."""
    cleaned = tag.strip().replace("-", "_")
    parts = [p for p in cleaned.split("_") if p]
    if not parts:
        return ""
    out: List[str] = [parts[0].lower()]
    for part in parts[1:]:
        if len(part) == 4 and part.isalpha():
            out.append(part.capitalize())
        elif len(part) == 2 and part.isalpha():
            out.append(part.upper())
        elif len(part) == 3 and part.isdigit():
            out.append(part)
        else:
            out.append(part)
    return "_".join(out)


def expand_locale_ancestors(locales: Iterable[str]) -> List[str]:
    """Expand requested ICU locales with parent chains (e.g. zh_CN -> zh, zh_Hans, zh_Hans_CN)."""
    expanded: Set[str] = {"root"}
    for loc in locales:
        norm = normalize_to_icu_locale(loc)
        if not norm:
            continue
        expanded.add(norm)
        parts = norm.split("_")
        # Add every prefix parent (e.g. zh_Hans_CN -> zh_Hans -> zh)
        for i in range(1, len(parts)):
            expanded.add("_".join(parts[:i]))
        # Add inferred script variants for CJK locales (e.g. zh_CN -> zh_Hans, zh_Hans_CN)
        if norm in DEFAULT_SCRIPT_FOR_LOCALE:
            script = DEFAULT_SCRIPT_FOR_LOCALE[norm]
            lang, region = parts[0], parts[-1]
            expanded.add(f"{lang}_{script}")
            expanded.add(f"{lang}_{script}_{region}")
        # Add common English international fallback for en_* locales
        if parts[0] == "en":
            expanded.add("en_001")
    return sorted(expanded)


def build_icu_filter_dict(locales: List[str]) -> Dict[str, object]:
    """Build an official ICU4C data filter JSON structure."""
    expanded = expand_locale_ancestors(locales)
    whitelist = [loc for loc in expanded if loc != "root"]
    include_list = ["root"] + whitelist

    return {
        "localeFilter": {
            "filterType": "locale",
            "includelist": include_list,
        },
        "featureFilters": {
            "locales_tree": {
                "filterType": "locale",
                "includelist": include_list,
            },
            "curr_tree": {
                "filterType": "locale",
                "includelist": include_list,
            },
            "lang_tree": {
                "filterType": "locale",
                "includelist": include_list,
            },
            "region_tree": {
                "filterType": "locale",
                "includelist": include_list,
            },
            "zone_tree": {
                "filterType": "locale",
                "includelist": include_list,
            },
            "coll_tree": {
                "filterType": "locale",
                "includelist": include_list,
            },
            "brkitr_tree": {
                "filterType": "locale",
                "includelist": include_list,
            },
            "conversion_mappings": "exclude",
            "translit": "exclude",
            "rbnf_tree": "exclude",
        },
    }


def _strip_package_prefix(entry_name: str) -> str:
    """Remove leading 'icudtNNl/' package prefix if present."""
    normalized = entry_name.replace("\\", "/").lstrip("/")
    if "/" in normalized:
        first, rest = normalized.split("/", 1)
        if first.lower().startswith("icudt"):
            return rest
    return normalized


def should_keep_dat_entry(entry_name: str, allowed_locales_lower: Set[str], requested_langs_lower: Set[str]) -> bool:
    """Decide whether a ToC entry inside an ICU .dat archive should be preserved."""
    rel = _strip_package_prefix(entry_name)
    rel_lower = rel.lower()

    if "/" in rel_lower:
        subdir, filename = rel_lower.rsplit("/", 1)
    else:
        subdir, filename = "", rel_lower

    stem = filename.rsplit(".", 1)[0] if "." in filename else filename

    # Always keep essential root/supplemental/unicode tables
    if stem in ESSENTIAL_EXACT_STEMS:
        return True
    if any(stem.startswith(pref) for pref in ESSENTIAL_PREFIXES):
        return True

    # Break-iterator core rules & CJK dictionary if requested
    if subdir == "brkitr" or subdir.endswith("/brkitr"):
        if any(stem.startswith(pref) for pref in BRKITR_CORE_PREFIXES):
            return True
        if stem == "cjdict" and ("zh" in requested_langs_lower or "ja" in requested_langs_lower):
            return True

    # Collation tailoring entries (e.g. coll/zh.res, coll/zh_pinyin.res)
    if stem in allowed_locales_lower:
        return True

    # Check collation or locale variants like zh_pinyin / en_us_posix
    if subdir == "coll" or subdir.endswith("/coll"):
        for lang in requested_langs_lower:
            if stem == lang or stem.startswith(lang + "_"):
                return True

    return False


def _align16(value: int) -> int:
    return (value + 15) & ~15


def trim_icu_dat(input_path: Path, output_path: Path, locales: List[str]) -> Tuple[int, int, int, int]:
    """
    Parse an ICU `.dat` binary archive, filter its UDataOffsetTOC entries to the
    requested locales + essential system tables, and write a valid trimmed `.dat`.

    Returns: (orig_size, trimmed_size, orig_count, kept_count)
    """
    raw = input_path.read_bytes()
    if len(raw) < 28:
        raise ValueError(f"Input file too small to be a valid ICU .dat archive: {len(raw)} bytes")

    # Inspect endianness from UDataInfo (offset 8) and magic bytes (offset 2..3)
    magic1, magic2 = raw[2], raw[3]
    if magic1 != 0xDA or magic2 != 0x27:
        raise ValueError(
            f"Invalid ICU .dat magic bytes: 0x{magic1:02X} 0x{magic2:02X} (expected 0xDA 0x27)"
        )

    is_big_endian = raw[8] != 0
    endian = ">" if is_big_endian else "<"

    header_size = struct.unpack_from(f"{endian}H", raw, 0)[0]
    info_size = struct.unpack_from(f"{endian}H", raw, 4)[0]
    data_format = raw[12:16]
    if header_size < 24 or header_size > len(raw):
        raise ValueError(f"Invalid ICU .dat headerSize: {header_size}")
    if info_size < 20:
        raise ValueError(f"Invalid ICU UDataInfo size: {info_size}")
    if data_format != b"CmnD":
        raise ValueError(f"Unsupported ICU data format {data_format!r} (expected b'CmnD')")

    body = memoryview(raw)[header_size:]
    if len(body) < 4:
        raise ValueError("ICU .dat body truncated before TOC count")

    entry_count = struct.unpack_from(f"{endian}I", body, 0)[0]
    toc_end = 4 + entry_count * 8
    if toc_end > len(body):
        raise ValueError(f"ICU .dat TOC truncated: {entry_count} entries exceed body length {len(body)}")

    entries: List[Tuple[str, int]] = []
    for i in range(entry_count):
        name_off, data_off = struct.unpack_from(f"{endian}II", body, 4 + i * 8)
        if name_off >= len(body):
            raise ValueError(f"TOC entry {i} nameOffset {name_off} out of bounds")
        if data_off > len(body):
            raise ValueError(f"TOC entry {i} dataOffset {data_off} out of bounds")
        # Extract NUL-terminated entry name
        nul_pos = raw.find(b"\x00", header_size + name_off)
        if nul_pos == -1:
            raise ValueError(f"TOC entry {i} name is not NUL-terminated")
        name = raw[header_size + name_off : nul_pos].decode("utf-8", errors="replace")
        entries.append((name, data_off))

    # Determine each entry's payload slice using sorted unique data offsets
    sorted_offsets = sorted({off for _, off in entries})
    next_offset_map: Dict[int, int] = {}
    for idx, off in enumerate(sorted_offsets):
        next_offset_map[off] = sorted_offsets[idx + 1] if idx + 1 < len(sorted_offsets) else len(body)

    expanded = expand_locale_ancestors(locales)
    allowed_lower = {loc.lower() for loc in expanded}
    requested_langs_lower = {loc.split("_")[0].lower() for loc in locales if loc}

    kept_entries: List[Tuple[str, int, int]] = []
    for name, data_off in entries:
        if should_keep_dat_entry(name, allowed_lower, requested_langs_lower):
            end_off = next_offset_map[data_off]
            kept_entries.append((name, data_off, end_off))

    # ICU binary search over TOC requires entries sorted by ASCII/UTF-8 byte order of name
    kept_entries.sort(key=lambda item: item[0].encode("utf-8"))

    # Rebuild TOC + string table + 16-byte aligned payloads (preserving shared-offset dedup)
    kept_count = len(kept_entries)
    new_toc_table_size = 4 + kept_count * 8

    string_table = bytearray()
    name_offsets: List[int] = []
    for name, _, _ in kept_entries:
        name_offsets.append(new_toc_table_size + len(string_table))
        string_table.extend(name.encode("utf-8"))
        string_table.append(0)

    strings_end = new_toc_table_size + len(string_table)
    data_start = _align16(strings_end)
    string_pad = b"\x00" * (data_start - strings_end)

    # First pass: assign deduplicated 16-byte-aligned output offsets without copying payloads yet
    emitted_src_offsets: Dict[Tuple[int, int], int] = {}
    payload_slices: List[Tuple[int, int, int]] = []  # (pad_before, src_start, src_end)
    data_offsets: List[int] = []
    cur_payload_len = 0
    for _, src_start, src_end in kept_entries:
        key = (src_start, src_end)
        existing = emitted_src_offsets.get(key)
        if existing is not None:
            data_offsets.append(existing)
            continue
        cur_rel = data_start + cur_payload_len
        aligned_rel = _align16(cur_rel)
        pad_before = aligned_rel - cur_rel
        emitted_src_offsets[key] = aligned_rel
        data_offsets.append(aligned_rel)
        payload_slices.append((pad_before, src_start, src_end))
        cur_payload_len += pad_before + (src_end - src_start)

    final_pad_len = _align16(cur_payload_len) - cur_payload_len
    total_size = header_size + data_start + cur_payload_len + final_pad_len

    # Single-pass assembly into a single buffer (zero per-entry intermediate bytes copies)
    out_buf = bytearray(total_size)
    pos = 0
    out_buf[pos : pos + header_size] = raw[:header_size]
    pos += header_size
    struct.pack_into(f"{endian}I", out_buf, pos, kept_count)
    pos += 4
    for n_off, d_off in zip(name_offsets, data_offsets):
        struct.pack_into(f"{endian}II", out_buf, pos, n_off, d_off)
        pos += 8
    out_buf[pos : pos + len(string_table)] = string_table
    pos += len(string_table) + len(string_pad)
    for pad_before, src_start, src_end in payload_slices:
        pos += pad_before
        slice_len = src_end - src_start
        out_buf[pos : pos + slice_len] = body[src_start:src_end]
        pos += slice_len

    output_path.parent.mkdir(parents=True, exist_ok=True)
    output_path.write_bytes(out_buf)

    return len(raw), len(out_buf), entry_count, kept_count


def main(argv: List[str] | None = None) -> int:
    parser = argparse.ArgumentParser(
        description="Generate ICU4C filter JSON and/or trim an ICU .dat package for HarmonyOS."
    )
    parser.add_argument(
        "--locales",
        default="zh-CN;en-US",
        help="Semicolon- or comma-separated locale tags to retain (default: 'zh-CN;en-US').",
    )
    parser.add_argument(
        "--out-filter",
        type=Path,
        default=None,
        help="Output path for generated ICU4C filter JSON.",
    )
    parser.add_argument(
        "--input-dat",
        type=Path,
        default=None,
        help="Optional input ICU .dat archive to trim in-place into --output-dat.",
    )
    parser.add_argument(
        "--output-dat",
        type=Path,
        default=None,
        help="Output path for trimmed ICU .dat archive (required when --input-dat is set).",
    )

    args = parser.parse_args(argv)
    if args.out_filter is None and args.input_dat is None:
        parser.error("At least one of --out-filter or --input-dat must be specified.")
    if args.input_dat is not None and args.output_dat is None:
        parser.error("--output-dat is required when --input-dat is specified.")

    locales = parse_locales(args.locales)

    if args.out_filter is not None:
        filter_obj = build_icu_filter_dict(locales)
        args.out_filter.parent.mkdir(parents=True, exist_ok=True)
        args.out_filter.write_text(
            json.dumps(filter_obj, indent=2, ensure_ascii=False) + "\n",
            encoding="utf-8",
        )
        locale_count = len(filter_obj["localeFilter"]["includelist"])  # type: ignore[index]
        print(
            f"[AwAUI ICU] Wrote ICU4C filter JSON ({locale_count} locales) -> {args.out_filter}"
        )

    if args.input_dat is not None:
        orig_size, trimmed_size, orig_count, kept_count = trim_icu_dat(
            args.input_dat, args.output_dat, locales
        )
        saved_pct = (100.0 * (orig_size - trimmed_size) / orig_size) if orig_size > 0 else 0.0
        print(
            f"[AwAUI ICU] Trimmed {args.input_dat.name} -> {args.output_dat}: "
            f"{orig_count} -> {kept_count} entries, "
            f"{orig_size:,} -> {trimmed_size:,} bytes ({saved_pct:.1f}% reduction)"
        )

    return 0


if __name__ == "__main__":
    sys.exit(main())
