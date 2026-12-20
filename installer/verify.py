#!/usr/bin/env python3
# Copyright (C) 2026 DNT_OF
# SPDX-License-Identifier: Apache-2.0
# Original project: https://github.com/DNTOF/SLDataAPI
"""可重复验证离线/在线安装器：布局、初始配置、路径守卫与在线 SHA-256 失败拒绝。"""

from __future__ import annotations

import hashlib
import json
import os
import shutil
import subprocess
import sys
import tempfile
import threading
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

REPO = Path(__file__).resolve().parents[1]
DOTNET = os.environ.get("DOTNET", "dotnet")


def runtime_env() -> dict[str, str]:
    env = os.environ.copy()
    home_dotnet = Path.home() / ".dotnet"
    if (home_dotnet / "dotnet").exists():
        env["DOTNET_ROOT"] = str(home_dotnet)
        env["PATH"] = str(home_dotnet) + os.pathsep + env.get("PATH", "")
    return env


def run(cmd: list[str], env: dict[str, str] | None = None, check: bool = True) -> subprocess.CompletedProcess[str]:
    merged = runtime_env()
    if env:
        merged.update(env)
    print("+", " ".join(cmd))
    proc = subprocess.run(cmd, cwd=REPO, env=merged, text=True, capture_output=True)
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
        "echo": ("EchoExpress.dll", fake_dll(3)),
    }
    for cid, (rel, data) in mapping.items():
        dest = payload / rel
        dest.parent.mkdir(parents=True, exist_ok=True)
        dest.write_bytes(data)
        files.append({"id": cid, "file": rel, "sha256": sha256_hex(data)})
    (payload / "manifest.json").write_text(json.dumps({"files": files}), encoding="utf-8")


class ReleaseHandler(BaseHTTPRequestHandler):
    core = fake_dll(11)
    danger = fake_dll(12)
    mismatch = False

    def log_message(self, format: str, *args) -> None:  # noqa: A003
        return

    def do_GET(self) -> None:  # noqa: N802
        host = f"http://127.0.0.1:{self.server.server_address[1]}"
        if self.path == "/repos/DNTOF/SLDataAPI/releases/latest":
            core_hash = ("0" * 64) if self.mismatch else sha256_hex(self.core)
            body = {
                "tag_name": "verify-release",
                "assets": [
                    {
                        "name": "SLDataAPI.dll",
                        "browser_download_url": f"{host}/files/SLDataAPI.dll",
                        "digest": f"sha256:{core_hash}",
                        "size": len(self.core),
                    },
                    {
                        "name": "SLDataAPI.Module.DangerZone.dll",
                        "browser_download_url": f"{host}/files/SLDataAPI.Module.DangerZone.dll",
                        "digest": f"sha256:{sha256_hex(self.danger)}",
                        "size": len(self.danger),
                    },
                ],
            }
            data = json.dumps(body).encode("utf-8")
            self.send_response(200)
            self.send_header("Content-Type", "application/json")
            self.send_header("Content-Length", str(len(data)))
            self.end_headers()
            self.wfile.write(data)
            return
        if self.path == "/files/SLDataAPI.dll":
            data = self.core
        elif self.path == "/files/SLDataAPI.Module.DangerZone.dll":
            data = self.danger
        else:
            self.send_error(404)
            return
        self.send_response(200)
        self.send_header("Content-Type", "application/octet-stream")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)


def start_server(mismatch: bool) -> tuple[ThreadingHTTPServer, str]:
    handler = type("H", (ReleaseHandler,), {"mismatch": mismatch})
    server = ThreadingHTTPServer(("127.0.0.1", 0), handler)
    thread = threading.Thread(target=server.serve_forever, daemon=True)
    thread.start()
    base = f"http://127.0.0.1:{server.server_address[1]}"
    return server, base


def assert_no_secret(text: str, secret: str) -> None:
    if secret and secret in text:
        raise SystemExit("安装器输出中出现了口令")


def main() -> int:
    run([DOTNET, "build", "installer/SLDataAPI.Setup.Offline/SLDataAPI.Setup.Offline.csproj", "-c", "Release"])
    run([DOTNET, "build", "installer/SLDataAPI.Setup.Online/SLDataAPI.Setup.Online.csproj", "-c", "Release"])
    run([DOTNET, "test", "tests/SLDataAPI.Installer.Tests/SLDataAPI.Installer.Tests.csproj", "-c", "Release"])

    offline_dll = REPO / "installer/SLDataAPI.Setup.Offline/bin/Release/net8.0/SLDataAPI-Setup-Offline.dll"
    online_dll = REPO / "installer/SLDataAPI.Setup.Online/bin/Release/net8.0/SLDataAPI-Setup-Online.dll"
    offline = [DOTNET, "exec", str(offline_dll)]
    online = [DOTNET, "exec", str(online_dll)]

    work = Path(tempfile.mkdtemp(prefix="sld-setup-verify-"))
    try:
        payload = work / "payload"
        write_payload(payload)
        lab_off = write_labapi(work / "offline", "7777")
        proc = run(
            [
                *offline,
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
        token_file = lab_off / "configs" / "7777" / "SLDataAPI" / "verify_token.once"
        token = token_file.read_text(encoding="utf-8").strip()
        assert_no_secret(proc.stdout + proc.stderr, token)
        assert (lab_off / "plugins" / "7777" / "SLDataAPI.dll").is_file()
        assert (lab_off / "plugins" / "7777" / "modules" / "SLDataAPI.Module.DangerZone.dll").is_file()
        assert (lab_off / "plugins" / "7777" / "EchoExpress.dll").is_file()
        cfg = (lab_off / "configs" / "7777" / "SLDataAPI" / "config.yml").read_text(encoding="utf-8")
        assert "your_secret_token" not in cfg
        assert "danger_zone_enabled: false" in cfg

        # 离线校验失败不得写入
        bad_payload = work / "payload-bad"
        shutil.copytree(payload, bad_payload)
        (bad_payload / "SLDataAPI.dll").write_bytes(fake_dll(99))
        lab_bad = write_labapi(work / "offline-bad", "global")
        bad = run(
            [*offline, "--yes", "--labapi", str(lab_bad), "--scope", "global", "--payload", str(bad_payload)],
            check=False,
        )
        if bad.returncode == 0:
            raise SystemExit("离线校验失败时安装器仍返回成功")
        if (lab_bad / "plugins" / "global" / "SLDataAPI.dll").exists():
            raise SystemExit("离线校验失败后仍写入了核心 DLL")

        server, base = start_server(mismatch=False)
        try:
            lab_on = write_labapi(work / "online", "7777")
            proc = run(
                [*online, "--yes", "--labapi", str(lab_on), "--scope", "7777", "--modules", "danger"],
                env={
                    "SLDATAAPI_SETUP_TEST_API_BASE": base,
                    "SLDATAAPI_SETUP_TEST_DOWNLOAD_BASE": base,
                },
            )
            token = (lab_on / "configs" / "7777" / "SLDataAPI" / "verify_token.once").read_text(encoding="utf-8").strip()
            assert_no_secret(proc.stdout + proc.stderr, token)
            assert (lab_on / "plugins" / "7777" / "SLDataAPI.dll").read_bytes() == ReleaseHandler.core
        finally:
            server.shutdown()

        server, base = start_server(mismatch=True)
        try:
            lab_mis = write_labapi(work / "online-mismatch", "global")
            bad = run(
                [*online, "--yes", "--labapi", str(lab_mis), "--scope", "global"],
                env={
                    "SLDATAAPI_SETUP_TEST_API_BASE": base,
                    "SLDATAAPI_SETUP_TEST_DOWNLOAD_BASE": base,
                },
                check=False,
            )
            if bad.returncode == 0:
                raise SystemExit("在线校验失败时安装器仍返回成功")
            if (lab_mis / "plugins" / "global" / "SLDataAPI.dll").exists():
                raise SystemExit("在线校验失败后仍写入了核心 DLL")
        finally:
            server.shutdown()
    finally:
        shutil.rmtree(work, ignore_errors=True)

    print("verify.py: offline and online checks passed")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
