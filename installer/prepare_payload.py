#!/usr/bin/env python3
# Copyright (C) 2026 DNT_OF
# SPDX-License-Identifier: Apache-2.0
# Original project: https://github.com/DNTOF/SLDataAPI
"""准备离线安装载荷：优先使用本地 DLL，否则下载并校验已发布的核心 DLL。"""

from __future__ import annotations

import hashlib
import json
import shutil
import sys
import urllib.request
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent
PAYLOAD = ROOT / "payload"
CORE_URL = "https://github.com/DNTOF/SLDataAPI/releases/download/v2.6.4_Profundis/SLDataAPI.dll"
CORE_SHA256 = "4beb15fbc4a2eff70e28c0b664b09ad9d33026fc157d414a20ce924c12513c49"
CORE_SIZE = 973312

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


def find_local(name: str) -> Path | None:
    search = [
        ROOT / "local-dlls",
        ROOT.parent / "bin" / "Release" / "net48",
        ROOT.parent,
    ]
    for folder in search:
        for candidate in (folder / name, folder / "modules" / name):
            if candidate.is_file():
                return candidate
    return None


def download_core() -> bytes:
    req = urllib.request.Request(CORE_URL, headers={"User-Agent": "SLDataAPI-Setup"})
    with urllib.request.urlopen(req, timeout=60) as resp:
        data = resp.read()
    if len(data) != CORE_SIZE or sha256_bytes(data) != CORE_SHA256:
        raise SystemExit("下载的 SLDataAPI.dll 未通过 SHA-256 校验，已拒绝写入载荷。")
    if data[:2] != b"MZ":
        raise SystemExit("下载的核心文件不是有效 DLL。")
    return data


def main() -> int:
    if PAYLOAD.exists():
        shutil.rmtree(PAYLOAD)
    PAYLOAD.mkdir(parents=True)
    files = []
    for cid, name, is_module in COMPONENTS:
        data = None
        local = find_local(name)
        if local is not None:
            data = local.read_bytes()
        elif cid == "core":
            data = download_core()
        if data is None:
            continue
        if data[:2] != b"MZ":
            raise SystemExit(f"{name} 不是有效 DLL。")
        relative = f"modules/{name}" if is_module else name
        dest = PAYLOAD / relative
        dest.parent.mkdir(parents=True, exist_ok=True)
        dest.write_bytes(data)
        files.append({"id": cid, "file": relative, "sha256": sha256_bytes(data)})
    if not any(item["id"] == "core" for item in files):
        raise SystemExit("离线载荷缺少核心 SLDataAPI.dll。")
    (PAYLOAD / "manifest.json").write_text(json.dumps({"files": files}, indent=2) + "\n", encoding="utf-8")
    zip_path = PAYLOAD / "payload.zip"
    with zipfile.ZipFile(zip_path, "w", compression=zipfile.ZIP_DEFLATED) as zf:
        for path in sorted(PAYLOAD.rglob("*")):
            if path.is_file() and path.name != "payload.zip":
                zf.write(path, path.relative_to(PAYLOAD).as_posix())
    print(f"packed {len(files)} files into {PAYLOAD}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
