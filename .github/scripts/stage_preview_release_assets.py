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
import zipfile
from pathlib import Path

REQUIRED = (
    "SLDataAPI-Setup-Offline",
    "SLDataAPI-Setup-Offline.exe",
    "Setting",
    "Setting.exe",
)

MODULE_DLLS = (
    "SLDataAPI.Module.DangerZone.dll",
    "SLDataAPI.Module.Replay.dll",
    "SLDataAPI.Module.Map.dll",
    "SLDataAPI.Module.DisplayKit.dll",
    "SLDataAPI.Module.Reports.dll",
    "SLDataAPI.Module.SlPlayer.dll",
    "SLDataAPI.Module.WebDav.dll",
)

MODULE_PACK = "SLDataAPI.Modules.zip"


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
    parser.add_argument("--modules-dir", default="")
    parser.add_argument("--dest", required=True)
    args = parser.parse_args()

    installer_dir = Path(args.installer_dir)
    search_dirs = []
    if args.modules_dir:
        search_dirs.append(Path(args.modules_dir))
    search_dirs.extend((installer_dir / "modules", installer_dir))
    module_sources = {}
    for name in MODULE_DLLS:
        found = next((directory / name for directory in search_dirs if (directory / name).is_file()), None)
        if found is not None:
            module_sources[name] = found
    sources = {
        "SLDataAPI-Setup-Offline": installer_dir / "SLDataAPI-Setup-Offline",
        "SLDataAPI-Setup-Offline.exe": installer_dir / "SLDataAPI-Setup-Offline.exe",
        "Setting": Path(args.setting_dir) / "Setting",
        "Setting.exe": Path(args.setting_dir) / "Setting.exe",
    }
    missing = [name for name, path in sources.items() if not path.is_file()]
    missing.extend(name for name in MODULE_DLLS if name not in module_sources)
    if missing:
        print("缺少未来 preview 资产：" + ", ".join(missing), file=sys.stderr)
        return 2

    dest = Path(args.dest)
    if dest.exists():
        shutil.rmtree(dest)
    dest.mkdir(parents=True)

    lines = []

    def stage_file(name: str, source: Path, executable: bool = False) -> None:
        target = dest / name
        shutil.copy2(source, target)
        if executable:
            target.chmod(0o755)
        digest = sha256_file(target)
        lines.append(f"{digest}  {name}")
        print(f"{name}  {target.stat().st_size}  {digest}")

    for name in REQUIRED:
        stage_file(name, sources[name], executable=name in {"SLDataAPI-Setup-Offline", "Setting"})

    for name in MODULE_DLLS:
        stage_file(name, module_sources[name])

    pack_path = dest / MODULE_PACK
    with zipfile.ZipFile(pack_path, "w", compression=zipfile.ZIP_DEFLATED) as zf:
        for name in MODULE_DLLS:
            zf.write(dest / name, name)
    digest = sha256_file(pack_path)
    lines.append(f"{digest}  {MODULE_PACK}")
    print(f"{MODULE_PACK}  {pack_path.stat().st_size}  {digest}")

    sums = dest / "SHA256SUMS.txt"
    sums.write_text("\n".join(lines) + "\n", encoding="utf-8")
    print(f"wrote {sums}")
    print("这些文件已整理为未来 preview 发布资产，当前不会附加到 GitHub Release。")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
