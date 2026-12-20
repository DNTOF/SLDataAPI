#!/usr/bin/env python3
# Copyright (C) 2026 DNT_OF
# SPDX-License-Identifier: Apache-2.0
# Original project: https://github.com/DNTOF/SLDataAPI
"""为 CI 准备离线安装载荷。

有完整当前构建 DLL 时走 prepare_payload.py。
CI 环境通常没有游戏程序集，无法重编插件，这时写入仅供编译和安装流程测试的占位载荷，
并继续记录 companion-sources.json 中的固定修订。占位载荷不能当作正式发布包。
"""

from __future__ import annotations

import hashlib
import json
import shutil
import subprocess
import sys
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent
PAYLOAD = ROOT / "payload"
PINS = ROOT / "companion-sources.json"

FILES = (
    ("core", "SLDataAPI.dll"),
    ("danger", "modules/SLDataAPI.Module.DangerZone.dll"),
    ("replay", "modules/SLDataAPI.Module.Replay.dll"),
    ("map", "modules/SLDataAPI.Module.Map.dll"),
    ("displaykit", "modules/SLDataAPI.Module.DisplayKit.dll"),
    ("reports", "modules/SLDataAPI.Module.Reports.dll"),
    ("slplayer", "modules/SLDataAPI.Module.SlPlayer.dll"),
    ("webdav", "modules/SLDataAPI.Module.WebDav.dll"),
    ("echo", "EchoExpress.dll"),
    ("hitinf", "HitINF.dll"),
    ("harmony", "dependencies/0Harmony.dll"),
    ("newtonsoft", "dependencies/Newtonsoft.Json.dll"),
)


def sha256_bytes(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def fake_dll(marker: int) -> bytes:
    data = bytearray(256)
    data[0] = ord("M")
    data[1] = ord("Z")
    data[2] = marker
    data[3] = 0xC1
    return bytes(data)


def payload_ready() -> bool:
    zip_path = PAYLOAD / "payload.zip"
    manifest_path = PAYLOAD / "manifest.json"
    if not zip_path.is_file() or not manifest_path.is_file():
        return False
    pins = json.loads(PINS.read_text(encoding="utf-8"))
    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    companions = manifest.get("companions") or {}
    for cid, spec in pins.items():
        record = companions.get(cid) or {}
        dll = PAYLOAD / spec["file"]
        if not dll.is_file():
            return False
        digest = sha256_bytes(dll.read_bytes())
        if record.get("commit") != spec["commit"] or record.get("branch") != spec["branch"]:
            return False
        if record.get("sha256") != digest:
            return False
        if dll.stat().st_size == spec["rejected_main_size"] or digest == spec["rejected_main_sha256"]:
            return False
    with zipfile.ZipFile(zip_path) as zf:
        names = set(zf.namelist())
    required = {rel for _, rel in FILES} | {"manifest.json"}
    return required.issubset(names)


def real_payload_available() -> bool:
    proc = subprocess.run(
        [sys.executable, str(ROOT / "prepare_payload.py")],
        cwd=ROOT,
        text=True,
        capture_output=True,
    )
    if proc.stdout:
        print(proc.stdout, end="")
    if proc.stderr:
        print(proc.stderr, end="", file=sys.stderr)
    return proc.returncode == 0


def write_stub_payload() -> None:
    pins = json.loads(PINS.read_text(encoding="utf-8"))
    if PAYLOAD.exists():
        shutil.rmtree(PAYLOAD)
    PAYLOAD.mkdir(parents=True)
    files = []
    companions = {}
    for index, (cid, relative) in enumerate(FILES, start=1):
        data = fake_dll(index)
        dest = PAYLOAD / relative
        dest.parent.mkdir(parents=True, exist_ok=True)
        dest.write_bytes(data)
        digest = sha256_bytes(data)
        files.append({"id": cid, "file": relative, "sha256": digest, "size": len(data)})
        if cid in pins:
            spec = pins[cid]
            companions[cid] = {
                "repo": spec["repo"],
                "branch": spec["branch"],
                "commit": spec["commit"],
                "sha256": digest,
                "size": len(data),
                "stub": True,
            }
    (PAYLOAD / "manifest.json").write_text(
        json.dumps({"files": files, "companions": companions, "ci_stub": True}, indent=2) + "\n",
        encoding="utf-8",
    )
    zip_path = PAYLOAD / "payload.zip"
    with zipfile.ZipFile(zip_path, "w", compression=zipfile.ZIP_DEFLATED) as zf:
        for path in sorted(PAYLOAD.rglob("*")):
            if path.is_file() and path.name != "payload.zip":
                zf.write(path, path.relative_to(PAYLOAD).as_posix())
    print(f"wrote CI stub payload into {PAYLOAD}")
    for cid, record in companions.items():
        print(f"  {cid}  {record['repo']}  {record['branch']}  {record['commit']}")


def main() -> int:
    if payload_ready():
        print("已有可用的离线载荷，保持现有 payload.zip")
        return 0
    if real_payload_available() and payload_ready():
        print("已用当前构建 DLL 生成离线载荷")
        return 0
    print("当前环境没有完整插件 DLL，改为生成 CI 占位载荷。")
    write_stub_payload()
    if not payload_ready():
        raise SystemExit("CI 占位载荷未能通过固定修订核对")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
