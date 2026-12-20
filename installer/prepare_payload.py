#!/usr/bin/env python3
# Copyright (C) 2026 DNT_OF
# SPDX-License-Identifier: Apache-2.0
# Original project: https://github.com/DNTOF/SLDataAPI
"""从当前源码构建产物打包完整离线载荷。缺少任一组件即失败，不下载旧发布核心。"""

from __future__ import annotations

import argparse
import hashlib
import json
import shutil
import sys
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent
REPO = ROOT.parent
PAYLOAD = ROOT / "payload"

# 旧正式发布核心，禁止当作当前精简构建打进离线包。
REJECTED_CORE_SIZES = {973312}
REJECTED_CORE_SHA256 = {
    "4beb15fbc4a2eff70e28c0b664b09ad9d33026fc157d414a20ce924c12513c49",
}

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
)


def sha256_bytes(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def default_search_roots() -> list[Path]:
    roots = [
        ROOT / "local-dlls",
        REPO / "bin" / "Release" / "net48",
        REPO / "built-dlls",
    ]
    for module in (
        "DangerZone",
        "Replay",
        "Map",
        "DisplayKit",
        "Reports",
        "SlPlayer",
        "WebDav",
    ):
        roots.append(REPO / "modules" / f"SLDataAPI.Module.{module}" / "bin" / "Release" / "net48")
    return roots


def find_local(name: str, roots: list[Path]) -> Path | None:
    for folder in roots:
        for candidate in (folder / name, folder / "modules" / name):
            if candidate.is_file():
                return candidate
    return None


def main() -> int:
    parser = argparse.ArgumentParser(description="打包当前构建的完整离线载荷")
    parser.add_argument("--from", dest="sources", action="append", default=[], help="包含 DLL 的目录，可重复")
    args = parser.parse_args()

    roots = [Path(p).resolve() for p in args.sources] if args.sources else default_search_roots()
    missing: list[str] = []
    found: list[tuple[str, str, bool, Path]] = []
    for cid, name, is_module in COMPONENTS:
        path = find_local(name, roots)
        if path is None:
            missing.append(name)
        else:
            found.append((cid, name, is_module, path))

    if missing:
        print("离线载荷缺少当前构建文件，已拒绝打包：", file=sys.stderr)
        for name in missing:
            print(f"  - {name}", file=sys.stderr)
        print("请先从当前源码构建核心、仓内模块、EchoExpress 与 HitINF，再重新打包。", file=sys.stderr)
        print("不会下载旧正式发布的 SLDataAPI.dll。", file=sys.stderr)
        return 2

    if PAYLOAD.exists():
        shutil.rmtree(PAYLOAD)
    PAYLOAD.mkdir(parents=True)

    files = []
    for cid, name, is_module, path in found:
        data = path.read_bytes()
        if data[:2] != b"MZ":
            raise SystemExit(f"{name} 不是有效 DLL：{path}")
        digest = sha256_bytes(data)
        if cid == "core" and (len(data) in REJECTED_CORE_SIZES or digest in REJECTED_CORE_SHA256):
            raise SystemExit(
                "找到的 SLDataAPI.dll 是旧正式发布核心，不是当前精简构建，已拒绝打包。"
            )
        relative = f"modules/{name}" if is_module else name
        dest = PAYLOAD / relative
        dest.parent.mkdir(parents=True, exist_ok=True)
        dest.write_bytes(data)
        files.append({"id": cid, "file": relative, "sha256": digest, "size": len(data)})

    (PAYLOAD / "manifest.json").write_text(
        json.dumps({"files": files}, indent=2) + "\n", encoding="utf-8"
    )
    zip_path = PAYLOAD / "payload.zip"
    with zipfile.ZipFile(zip_path, "w", compression=zipfile.ZIP_DEFLATED) as zf:
        for path in sorted(PAYLOAD.rglob("*")):
            if path.is_file() and path.name != "payload.zip":
                zf.write(path, path.relative_to(PAYLOAD).as_posix())
    print(f"packed {len(files)} files into {PAYLOAD}")
    for item in files:
        print(f"  {item['file']}  {item['size']}  {item['sha256']}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
