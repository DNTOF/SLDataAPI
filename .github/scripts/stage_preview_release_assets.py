#!/usr/bin/env python3
# Copyright (C) 2026 DNT_OF
# SPDX-License-Identifier: Apache-2.0
# Original project: https://github.com/DNTOF/SLDataAPI
"""把安装器和配置助手文件整理成未来 preview 发布可附加的资产目录。

本脚本不创建 tag，也不发布 GitHub Release。
"""

from __future__ import annotations

import argparse
import hashlib
import shutil
import sys
from pathlib import Path

REQUIRED = (
    "SLDataAPI-Setup-Offline",
    "SLDataAPI-Setup-Offline.exe",
    "Setting",
    "Setting.exe",
)


def sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as handle:
        for chunk in iter(lambda: handle.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def main() -> int:
    parser = argparse.ArgumentParser(description="整理未来 preview 发布资产")
    parser.add_argument("--installer-dir", required=True)
    parser.add_argument("--setting-dir", required=True)
    parser.add_argument("--dest", required=True)
    args = parser.parse_args()

    sources = {
        "SLDataAPI-Setup-Offline": Path(args.installer_dir) / "SLDataAPI-Setup-Offline",
        "SLDataAPI-Setup-Offline.exe": Path(args.installer_dir) / "SLDataAPI-Setup-Offline.exe",
        "Setting": Path(args.setting_dir) / "Setting",
        "Setting.exe": Path(args.setting_dir) / "Setting.exe",
    }
    missing = [name for name, path in sources.items() if not path.is_file()]
    if missing:
        print("缺少未来 preview 资产：" + ", ".join(missing), file=sys.stderr)
        return 2

    dest = Path(args.dest)
    if dest.exists():
        shutil.rmtree(dest)
    dest.mkdir(parents=True)

    lines = []
    for name in REQUIRED:
        target = dest / name
        shutil.copy2(sources[name], target)
        if name in {"SLDataAPI-Setup-Offline", "Setting"}:
            target.chmod(0o755)
        digest = sha256_file(target)
        lines.append(f"{digest}  {name}")
        print(f"{name}  {target.stat().st_size}  {digest}")

    sums = dest / "SHA256SUMS.txt"
    sums.write_text("\n".join(lines) + "\n", encoding="utf-8")
    print(f"wrote {sums}")
    print("这些文件已整理为未来 preview 发布资产，当前不会附加到 GitHub Release。")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
