#!/usr/bin/env python3
"""Build a compact binary dictionary (dict.bin, format SBD1) for SideButtonTranslate.

Uses only Python 3 standard library.
Downloads open-source ECDICT (En->Zh) and CC-CEDICT (Zh->En) and compiles them
into a sorted UTF-8 binary index for sub-millisecond offline lookups.

Usage:
    python scripts/build_dict.py
    python scripts/build_dict.py --sample --output sample_dict.bin
"""

from __future__ import annotations

import argparse
import csv
import gzip
import io
import json
import os
import re
import struct
import urllib.request
from pathlib import Path

MAGIC = b"SBD1"
HEADER_SIZE = 16
INDEX_ENTRY_SIZE = 16

ECDICT_URLS = [
    "https://raw.githubusercontent.com/skywind3000/ECDICT/master/ecdict.mini.csv",
    "https://raw.githubusercontent.com/skywind3000/ECDICT/master/ecdict.csv",
]
CEDICT_URL = "https://www.mdbg.net/chinese/export/cedict/cedict_1_0_ts_utf-8_mdbg.txt.gz"


def default_output_path() -> Path:
    local_app_data = os.environ.get("LOCALAPPDATA") or str(Path.home())
    return Path(local_app_data) / "SideButtonTranslate" / "dict.bin"


def download_bytes(url: str) -> bytes:
    req = urllib.request.Request(url, headers={"User-Agent": "SideButtonTranslate-DictBuilder/1.0"})
    with urllib.request.urlopen(req, timeout=60) as resp:
        return resp.read()


def parse_ecdict(csv_text: str, max_entries: int) -> list[tuple[bytes, bytes]]:
    entries: list[tuple[bytes, bytes]] = []
    reader = csv.DictReader(io.StringIO(csv_text))
    for row in reader:
        word = (row.get("word") or "").strip()
        if not word or " " in word:
            continue
        trans = (row.get("translation") or "").replace("\\n", "\n").strip()
        eng_def = (row.get("definition") or "").replace("\\n", "\n").strip()
        if not trans and not eng_def:
            continue

        phonetic = (row.get("phonetic") or "").strip()
        if phonetic and not phonetic.startswith("/"):
            phonetic = f"/{phonetic}/"

        key_bytes = f"en:{word.lower()}".encode("utf-8")
        val_bytes = json.dumps(
            {"w": word, "p": phonetic, "t": trans, "e": eng_def},
            ensure_ascii=False,
            separators=(",", ":"),
        ).encode("utf-8")
        entries.append((key_bytes, val_bytes))

        if len(entries) >= max_entries:
            break
    return entries


def parse_cedict(raw_gz: bytes, max_entries: int) -> list[tuple[bytes, bytes]]:
    text = gzip.decompress(raw_gz).decode("utf-8", errors="ignore")
    line_re = re.compile(r"^(\S+)\s+(\S+)\s+\[([^\]]+)\]\s+/(.+)/$")
    entries: list[tuple[bytes, bytes]] = []
    seen_simp: set[str] = set()

    for line in text.splitlines():
        if not line or line.startswith("#"):
            continue
        m = line_re.match(line.strip())
        if not m:
            continue
        trad, simp, pinyin, defs = m.groups()
        if len(simp) > 4:
            continue

        formatted_defs = "; ".join(part.strip() for part in defs.split("/") if part.strip())
        if not formatted_defs:
            continue

        if simp not in seen_simp:
            seen_simp.add(simp)
            key_bytes = f"zh:{simp}".encode("utf-8")
            val_bytes = json.dumps(
                {"w": simp, "p": f"[{pinyin}]", "t": formatted_defs, "e": ""},
                ensure_ascii=False,
                separators=(",", ":"),
            ).encode("utf-8")
            entries.append((key_bytes, val_bytes))

        if trad != simp:
            key_bytes_t = f"zh:{trad}".encode("utf-8")
            val_bytes_t = json.dumps(
                {"w": trad, "p": f"[{pinyin}]", "t": formatted_defs, "e": ""},
                ensure_ascii=False,
                separators=(",", ":"),
            ).encode("utf-8")
            entries.append((key_bytes_t, val_bytes_t))

        if len(entries) >= max_entries:
            break

    return entries


def build_sample_entries() -> list[tuple[bytes, bytes]]:
    samples = [
        ("en:scrutiny", "scrutiny", "/ˈskruːtəni/", "n. 仔细检查；审查；监视", "critical observation or examination"),
        ("en:audit", "audit", "/ˈɔːdɪt/", "n. 审计；查账\nvt. 审计；旁听", "an official inspection of an organization's accounts"),
        ("en:review", "review", "/rɪˈvjuː/", "n. 审查；回顾；评论\nvt. 复查；复习", "a formal assessment of something"),
        ("en:run", "run", "/rʌn/", "v. 跑；运行；经营\nn. 奔跑；运行", "move at a speed faster than a walk"),
        ("en:study", "study", "/ˈstʌdi/", "v. 学习；研究\nn. 学习；书房", "the devotion of time and attention to gaining knowledge"),
        ("zh:审查", "审查", "[shěn chá]", "to examine; to investigate; to censor; to review", ""),
        ("zh:翻译", "翻译", "[fān yì]", "to translate; to interpret; translator", ""),
    ]
    out: list[tuple[bytes, bytes]] = []
    for k, w, p, t, e in samples:
        out.append((
            k.encode("utf-8"),
            json.dumps({"w": w, "p": p, "t": t, "e": e}, ensure_ascii=False, separators=(",", ":")).encode("utf-8"),
        ))
    return out


def write_sbd1(output_path: Path, raw_entries: list[tuple[bytes, bytes]]) -> int:
    raw_entries.sort(key=lambda item: item[0])

    unique: list[tuple[bytes, bytes]] = []
    last_key: bytes | None = None
    for k, v in raw_entries:
        if k != last_key and len(k) <= 65535:
            unique.append((k, v))
            last_key = k

    entry_count = len(unique)
    index_offset = HEADER_SIZE
    data_offset = index_offset + entry_count * INDEX_ENTRY_SIZE

    output_path.parent.mkdir(parents=True, exist_ok=True)
    with output_path.open("wb") as f:
        f.write(struct.pack("<4sIII", MAGIC, entry_count, index_offset, data_offset))
        f.write(b"\x00" * (entry_count * INDEX_ENTRY_SIZE))

        offsets: list[tuple[int, int, int, int]] = []
        cursor = data_offset
        for k, v in unique:
            k_off = cursor
            f.write(k)
            cursor += len(k)
            v_off = cursor
            f.write(v)
            cursor += len(v)
            offsets.append((k_off, len(k), v_off, len(v)))

        f.seek(index_offset)
        for k_off, k_len, v_off, v_len in offsets:
            f.write(struct.pack("<IHHII", k_off, k_len, 0, v_off, v_len))

    return entry_count


def main() -> int:
    parser = argparse.ArgumentParser(description="Build SideButtonTranslate offline dictionary (dict.bin)")
    parser.add_argument("--output", type=Path, default=default_output_path(), help="Output path for dict.bin")
    parser.add_argument("--sample", action="store_true", help="Generate a tiny offline sample dict.bin without network")
    parser.add_argument("--max-en", type=int, default=80000, help="Max English entries to include")
    parser.add_argument("--max-zh", type=int, default=60000, help="Max Chinese entries to include")
    args = parser.parse_args()

    if args.sample:
        entries = build_sample_entries()
        count = write_sbd1(args.output, entries)
        print(f"Built sample dictionary at {args.output} ({count} entries)")
        return 0

    all_entries: list[tuple[bytes, bytes]] = []

    print("Downloading ECDICT (En -> Zh)...")
    ecdict_data: bytes | None = None
    for url in ECDICT_URLS:
        try:
            ecdict_data = download_bytes(url)
            print(f"Downloaded {url} ({len(ecdict_data) // 1024} KB)")
            break
        except Exception as ex:
            print(f"Failed {url}: {ex}")

    if ecdict_data:
        en_entries = parse_ecdict(ecdict_data.decode("utf-8", errors="ignore"), args.max_en)
        print(f"Parsed {len(en_entries)} English entries")
        all_entries.extend(en_entries)

    print("Downloading CC-CEDICT (Zh -> En)...")
    try:
        cedict_gz = download_bytes(CEDICT_URL)
        zh_entries = parse_cedict(cedict_gz, args.max_zh)
        print(f"Parsed {len(zh_entries)} Chinese entries")
        all_entries.extend(zh_entries)
    except Exception as ex:
        print(f"Failed CC-CEDICT: {ex}")

    if not all_entries:
        print("No entries downloaded. Generating sample fallback instead.")
        all_entries = build_sample_entries()

    count = write_sbd1(args.output, all_entries)
    print(f"Successfully wrote {args.output} ({count} entries)")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
