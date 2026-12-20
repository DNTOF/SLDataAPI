#!/usr/bin/env python3
# Copyright (C) 2026 DNT_OF
# SPDX-License-Identifier: Apache-2.0
# Original project: https://github.com/DNTOF/SLDataAPI
"""把已构建的插件 DLL 打成离线安装载荷（manifest.json + 可选 payload.zip）。"""

from __future__ import annotations

import argparse
import hashlib
import json
import shutil
import sys
import zipfile
from pathlib import Path

COMPONENTS = (
    ("core", "SLDataAPI.dll", False),
    ("danger", "SLDataAPI.Module.DangerZone.dll", True),
    ("replay", "SLDataAPI.Module.Replay.dll", True),
    ("map", "SLDataAPI.Module.Map.dll", True),
    ("displaykit", "SLDataAPI.Module.DisplayKit.dll", True),
    ("reports", "SLDataAPI.Module.Reports.dll", True),
    ("slplayer", "SLDataAPI.Module.SlPlayer.dll", True),
    ("webdav", "SLDataAPI.Module.WebDav.dll", True),
    ("echo", "EchoExpress.dll", False),
    ("hitinf", "HitINF.dll", False),
    ("harmony", "0Harmony.dll", False),
    ("newtonsoft", "Newtonsoft.Json.dll", False),
)


def sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as handle:
        for chunk in iter(lambda: handle.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def find_dll(search_roots: list[Path], file_name: str) -> Path | None:
    for root in search_roots:
        direct = root / file_name
        if direct.is_file():
            return direct
        nested = root / "modules" / file_name
        if nested.is_file():
            return nested
        dep = root / "dependencies" / file_name
        if dep.is_file():
            return dep
    return None


def main() -> int:
    parser = argparse.ArgumentParser(description="打包 SLDataAPI 离线安装载荷")
    parser.add_argument("--from", dest="sources", action="append", required=True, help="包含 DLL 的目录，可重复")
    parser.add_argument("--out", required=True, help="输出 payload 目录")
    parser.add_argument("--zip", dest="zip_path", help="同时写出 payload.zip")
    args = parser.parse_args()

    roots = [Path(p).resolve() for p in args.sources]
    out = Path(args.out).resolve()
    if out.exists():
        shutil.rmtree(out)
    out.mkdir(parents=True)

    files = []
    missing_required = []
    for cid, name, is_module in COMPONENTS:
        found = find_dll(roots, name)
        if found is None:
            if cid == "core":
                missing_required.append(name)
            continue
        if cid in ("echo", "hitinf"):
            pins = json.loads((Path(__file__).resolve().parent / "companion-sources.json").read_text(encoding="utf-8"))
            spec = pins[cid]
            digest = sha256_file(found)
            if found.stat().st_size == spec["rejected_main_size"] or digest == spec["rejected_main_sha256"]:
                print(
                    f"{spec['file']} 仍是 {spec['repo']} main 分支旧构建，已拒绝打包。",
                    file=sys.stderr,
                )
                return 2
        if cid in ("harmony", "newtonsoft"):
            relative = f"dependencies/{name}"
        else:
            relative = f"modules/{name}" if is_module else name
        dest = out / relative
        dest.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(found, dest)
        files.append({"id": cid, "file": relative.replace("\\", "/"), "sha256": sha256_file(dest)})

    if missing_required:
        print("缺少核心文件: " + ", ".join(missing_required), file=sys.stderr)
        return 2

    (out / "manifest.json").write_text(json.dumps({"files": files}, indent=2) + "\n", encoding="utf-8")

    if args.zip_path:
        zip_path = Path(args.zip_path).resolve()
        zip_path.parent.mkdir(parents=True, exist_ok=True)
        with zipfile.ZipFile(zip_path, "w", compression=zipfile.ZIP_DEFLATED) as zf:
            for path in sorted(out.rglob("*")):
                if path.is_file():
                    zf.write(path, path.relative_to(out).as_posix())
        print(f"wrote {zip_path}")

    print(f"packed {len(files)} files into {out}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
