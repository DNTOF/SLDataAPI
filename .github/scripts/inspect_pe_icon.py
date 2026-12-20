#!/usr/bin/env python3
# Copyright (C) 2026 DNT_OF
# SPDX-License-Identifier: Apache-2.0
# Original project: https://github.com/DNTOF/SLDataAPI
"""检查 Windows PE 是否嵌入了图标资源。"""

from __future__ import annotations

import argparse
import struct
import sys
from pathlib import Path

RT_ICON = 3
RT_GROUP_ICON = 14


def u16(data: bytes, off: int) -> int:
    return struct.unpack_from("<H", data, off)[0]


def u32(data: bytes, off: int) -> int:
    return struct.unpack_from("<I", data, off)[0]


def rva_to_off(sections: list[tuple[int, int, int]], rva: int) -> int:
    for va, raw, size in sections:
        if va <= rva < va + size:
            return raw + (rva - va)
    raise ValueError(f"RVA {rva:#x} 不在任何节内")


def parse_resources(path: Path) -> dict[int, int]:
    data = path.read_bytes()
    if data[:2] != b"MZ":
        raise SystemExit(f"{path} 不是 PE 文件")
    e_lfanew = u32(data, 0x3C)
    if data[e_lfanew : e_lfanew + 4] != b"PE\0\0":
        raise SystemExit(f"{path} 缺少 PE 签名")
    coff = e_lfanew + 4
    nsections = u16(data, coff + 2)
    opt_size = u16(data, coff + 16)
    opt = coff + 20
    magic = u16(data, opt)
    if magic == 0x20B:
        dd_off = opt + 112
    elif magic == 0x10B:
        dd_off = opt + 96
    else:
        raise SystemExit(f"{path} 可选头类型无法识别")
    rsrc_rva = u32(data, dd_off + 2 * 8)
    rsrc_size = u32(data, dd_off + 2 * 8 + 4)
    if rsrc_rva == 0 or rsrc_size == 0:
        return {}
    sec_off = opt + opt_size
    sections = []
    for i in range(nsections):
        off = sec_off + i * 40
        va = u32(data, off + 12)
        raw_size = u32(data, off + 16)
        raw_ptr = u32(data, off + 20)
        virt_size = u32(data, off + 8)
        sections.append((va, raw_ptr, max(raw_size, virt_size)))
    root = rva_to_off(sections, rsrc_rva)
    counts: dict[int, int] = {}

    def walk(dir_off: int, level: int, type_id: int | None) -> None:
        named = u16(data, dir_off + 12)
        ids = u16(data, dir_off + 14)
        entries = named + ids
        for i in range(entries):
            eoff = dir_off + 16 + i * 8
            name = u32(data, eoff)
            offset = u32(data, eoff + 4)
            is_dir = offset & 0x80000000
            target = root + (offset & 0x7FFFFFFF)
            current_type = type_id
            if level == 0 and not (name & 0x80000000):
                current_type = name
            if is_dir:
                walk(target, level + 1, current_type)
            elif current_type is not None:
                counts[current_type] = counts.get(current_type, 0) + 1

    walk(root, 0, None)
    return counts


def main() -> int:
    parser = argparse.ArgumentParser(description="检查 PE 图标资源")
    parser.add_argument("exe")
    args = parser.parse_args()
    path = Path(args.exe)
    counts = parse_resources(path)
    icons = counts.get(RT_ICON, 0)
    groups = counts.get(RT_GROUP_ICON, 0)
    print(f"{path}: RT_ICON={icons} RT_GROUP_ICON={groups}")
    if icons < 1 or groups < 1:
        print(f"{path} 未嵌入图标资源", file=sys.stderr)
        return 1
    print(f"{path} 已嵌入图标资源")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
