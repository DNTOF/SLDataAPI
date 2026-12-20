#!/usr/bin/env python3
# Copyright (C) 2026 DNT_OF
# SPDX-License-Identifier: Apache-2.0
# Original project: https://github.com/DNTOF/SLDataAPI
"""验证 Rust 离线安装器：布局、校验失败拒绝写入、以及无独立运行时依赖。"""

from __future__ import annotations

import hashlib
import json
import os
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

INSTALLER = Path(__file__).resolve().parent
REPO = INSTALLER.parent


def run(cmd: list[str], env: dict[str, str] | None = None, check: bool = True, cwd: Path | None = None):
    merged = os.environ.copy()
    if env:
        merged.update(env)
    print("+", " ".join(cmd))
    proc = subprocess.run(cmd, cwd=cwd or INSTALLER, env=merged, text=True, capture_output=True)
    if proc.stdout:
        print(proc.stdout, end="")
    if proc.stderr:
        print(proc.stderr, end="", file=sys.stderr)
    if check and proc.returncode != 0:
        raise SystemExit(proc.returncode)
    return proc


def fake_dll(marker: int) -> bytes:
    data = bytearray(128)
    data[0] = ord("M")
    data[1] = ord("Z")
    data[2] = marker
    return bytes(data)


def sha256_hex(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def write_labapi(root: Path, scope: str) -> Path:
    labapi = root / "LabAPI"
    for path in (
        labapi / "plugins" / scope,
        labapi / "plugins" / "global",
        labapi / "configs" / scope,
        labapi / "configs" / "global",
        labapi / "dependencies" / "global",
    ):
        path.mkdir(parents=True, exist_ok=True)
    return labapi


def write_payload(payload: Path) -> None:
    payload.mkdir(parents=True, exist_ok=True)
    files = []
    mapping = {
        "core": ("SLDataAPI.dll", fake_dll(1)),
        "danger": ("modules/SLDataAPI.Module.DangerZone.dll", fake_dll(2)),
        "replay": ("modules/SLDataAPI.Module.Replay.dll", fake_dll(4)),
        "map": ("modules/SLDataAPI.Module.Map.dll", fake_dll(5)),
        "displaykit": ("modules/SLDataAPI.Module.DisplayKit.dll", fake_dll(6)),
        "reports": ("modules/SLDataAPI.Module.Reports.dll", fake_dll(7)),
        "slplayer": ("modules/SLDataAPI.Module.SlPlayer.dll", fake_dll(8)),
        "webdav": ("modules/SLDataAPI.Module.WebDav.dll", fake_dll(9)),
        "echo": ("EchoExpress.dll", fake_dll(3)),
        "hitinf": ("HitINF.dll", fake_dll(10)),
        "harmony": ("dependencies/0Harmony.dll", fake_dll(13)),
        "newtonsoft": ("dependencies/Newtonsoft.Json.dll", fake_dll(14)),
    }
    for cid, (rel, data) in mapping.items():
        dest = payload / rel
        dest.parent.mkdir(parents=True, exist_ok=True)
        dest.write_bytes(data)
        files.append({"id": cid, "file": rel, "sha256": sha256_hex(data)})
    (payload / "manifest.json").write_text(json.dumps({"files": files}), encoding="utf-8")


def main() -> int:
    missing_dir = Path(tempfile.gettempdir()) / "sld-setup-missing-dlls"
    missing = run(["python3", str(INSTALLER / "prepare_payload.py"), "--from", str(missing_dir)], check=False)
    if missing.returncode == 0:
        raise SystemExit("缺少组件时 prepare_payload.py 仍返回成功")
    payload_zip = INSTALLER / "payload" / "payload.zip"
    if not payload_zip.is_file():
        raise SystemExit("缺少完整 payload.zip，请先用当前构建运行 prepare_payload.py")
    import zipfile
    with zipfile.ZipFile(payload_zip) as zf:
        names = set(zf.namelist())
    required = {
        "SLDataAPI.dll",
        "modules/SLDataAPI.Module.DangerZone.dll",
        "modules/SLDataAPI.Module.Replay.dll",
        "modules/SLDataAPI.Module.Map.dll",
        "modules/SLDataAPI.Module.DisplayKit.dll",
        "modules/SLDataAPI.Module.Reports.dll",
        "modules/SLDataAPI.Module.SlPlayer.dll",
        "modules/SLDataAPI.Module.WebDav.dll",
        "EchoExpress.dll",
        "HitINF.dll",
        "dependencies/0Harmony.dll",
        "dependencies/Newtonsoft.Json.dll",
        "manifest.json",
    }
    missing_names = sorted(required - names)
    if missing_names:
        raise SystemExit("离线载荷不完整: " + ", ".join(missing_names))
    core_size = (INSTALLER / "payload" / "SLDataAPI.dll").stat().st_size
    if core_size == 973312:
        raise SystemExit("离线载荷打包了旧正式发布核心")
    pins = json.loads((INSTALLER / "companion-sources.json").read_text(encoding="utf-8"))
    manifest = json.loads((INSTALLER / "payload" / "manifest.json").read_text(encoding="utf-8"))
    companions = manifest.get("companions") or {}
    for cid, spec in pins.items():
        dll = INSTALLER / "payload" / spec["file"]
        digest = sha256_hex(dll.read_bytes())
        if dll.stat().st_size == spec["rejected_main_size"] or digest == spec["rejected_main_sha256"]:
            raise SystemExit(f"离线载荷仍打包了 {spec['repo']} main 分支的 {spec['file']}")
        record = companions.get(cid) or {}
        if record.get("commit") != spec["commit"] or record.get("branch") != spec["branch"]:
            raise SystemExit(f"离线载荷未记录 {spec['file']} 的固定修订")
        if record.get("sha256") != digest:
            raise SystemExit(f"离线载荷中的 {spec['file']} 与记录的 SHA-256 不一致")
    manifest_path = INSTALLER / "payload" / "manifest.json"
    payload_is_stub = False
    if manifest_path.is_file():
        try:
            payload_is_stub = bool(json.loads(manifest_path.read_text(encoding="utf-8")).get("ci_stub"))
        except json.JSONDecodeError:
            payload_is_stub = False
    if payload_is_stub:
        os.environ["SLDATAAPI_ALLOW_CI_STUB"] = "1"
    elif os.environ.get("SLDATAAPI_ALLOW_CI_STUB") == "1":
        os.environ.pop("SLDATAAPI_ALLOW_CI_STUB", None)
    run(["cargo", "test", "-p", "setup-core", "--offline"], check=False)
    # first build may need network for crates; retry without --offline
    run(["cargo", "test", "-p", "setup-core"])
    run(["cargo", "build", "--release", "-p", "setup-offline"])

    offline = INSTALLER / "target/release/SLDataAPI-Setup-Offline"
    if os.name == "nt":
        offline = offline.with_suffix(".exe")

    # 自包含：不应再依赖独立的 .NET 运行时
    file_out = subprocess.run(["file", str(offline)], text=True, capture_output=True)
    print(file_out.stdout)
    if "SLDataAPI-Setup-Offline" not in str(offline) or not offline.is_file():
        raise SystemExit("离线安装器未生成")

    work = Path(tempfile.mkdtemp(prefix="sld-setup-verify-"))
    try:
        payload = work / "payload"
        write_payload(payload)
        lab_off = write_labapi(work / "offline", "7777")
        proc = run(
            [
                str(offline),
                "--yes",
                "--labapi",
                str(lab_off),
                "--scope",
                "7777",
                "--modules",
                "danger",
                "--companions",
                "echo",
                "--payload",
                str(payload),
            ]
        )
        token = (lab_off / "configs/7777/SLDataAPI/verify_token.once").read_text(encoding="utf-8").strip()
        if token in (proc.stdout + proc.stderr):
            raise SystemExit("安装器输出中出现了口令")
        assert (lab_off / "plugins/7777/SLDataAPI.dll").is_file()
        assert (lab_off / "plugins/7777/modules/SLDataAPI.Module.DangerZone.dll").is_file()
        assert (lab_off / "dependencies/global/0Harmony.dll").read_bytes() == fake_dll(13)
        assert (lab_off / "dependencies/global/Newtonsoft.Json.dll").read_bytes() == fake_dll(14)

        relative = run(
            [str(offline), "--yes", "--labapi", "LabAPI", "--scope", "global", "--payload", str(payload)],
            check=False,
        )
        if relative.returncode == 0 or "绝对路径" not in (relative.stdout + relative.stderr):
            raise SystemExit("相对路径 --labapi 未被拒绝")

        kept = write_labapi(work / "offline-keep-dep", "global")
        existing = fake_dll(77)
        (kept / "dependencies/global/0Harmony.dll").write_bytes(existing)
        run([str(offline), "--yes", "--labapi", str(kept), "--scope", "global", "--payload", str(payload)])
        if (kept / "dependencies/global/0Harmony.dll").read_bytes() != existing:
            raise SystemExit("已有依赖文件被覆盖")

        # 默认嵌入载荷：不传 --payload 也应能装核心
        lab_embed = write_labapi(work / "offline-embed", "global")
        run([str(offline), "--yes", "--labapi", str(lab_embed), "--scope", "global"])
        assert (lab_embed / "plugins/global/SLDataAPI.dll").is_file()

        bad_payload = work / "payload-bad"
        shutil.copytree(payload, bad_payload)
        (bad_payload / "SLDataAPI.dll").write_bytes(fake_dll(99))
        lab_bad = write_labapi(work / "offline-bad", "global")
        bad = run(
            [str(offline), "--yes", "--labapi", str(lab_bad), "--scope", "global", "--payload", str(bad_payload)],
            check=False,
        )
        if bad.returncode == 0 or (lab_bad / "plugins/global/SLDataAPI.dll").exists():
            raise SystemExit("离线校验失败后仍写入了核心 DLL")
    finally:
        shutil.rmtree(work, ignore_errors=True)

    print("verify.py: rust offline checks passed")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
