#!/usr/bin/env python3
# Copyright (C) 2026 DNT_OF
# SPDX-License-Identifier: Apache-2.0
# Original project: https://github.com/DNTOF/SLDataAPI
"""从当前源码构建产物打包完整离线载荷。缺少任一组件即失败，不下载旧发布核心。"""

from __future__ import annotations

import argparse
import hashlib
import io
import json
import shutil
import sys
import urllib.request
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent
REPO = ROOT.parent
PAYLOAD = ROOT / "payload"
COMPANION_SOURCES = ROOT / "companion-sources.json"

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

DEPENDENCIES = (
    ("harmony", "0Harmony.dll"),
    ("newtonsoft", "Newtonsoft.Json.dll"),
)

HARMONY_ZIP_URL = "https://github.com/pardeike/Harmony/releases/download/v2.3.6.0/Harmony-Fat.2.3.6.0.zip"
HARMONY_ZIP_SHA256 = "a6460c2dd4712041c83bed0f87eb34fe5f6c7bb332011f43ad9e4eae2ddfdcba"
HARMONY_DLL_SHA256 = "ac6680dbd3e00d6b0a1d4e9e214144c77fed274527a6a35162f7e5d99d68c7fb"
HARMONY_ZIP_ENTRY = "net48/0Harmony.dll"
NEWTONSOFT_NUPKG_URL = "https://api.nuget.org/v3-flatcontainer/newtonsoft.json/13.0.3/newtonsoft.json.13.0.3.nupkg"
NEWTONSOFT_NUPKG_SHA256 = "872fc189e638ab1056555b03aaa38f68bcb54286e221aa646eb1129babf63c77"
NEWTONSOFT_DLL_SHA256 = "e1e27af7b07eeedf5ce71a9255f0422816a6fc5849a483c6714e1b472044fa9d"


def sha256_bytes(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def load_companion_sources() -> dict:
    return json.loads(COMPANION_SOURCES.read_text(encoding="utf-8"))


def find_used_companion_sources(roots: list[Path]) -> dict | None:
    candidates = [ROOT / "local-dlls" / "companion-sources.used.json"]
    for folder in roots:
        candidates.append(folder / "companion-sources.used.json")
        candidates.append(folder.parent / "companion-sources.used.json")
    seen: set[Path] = set()
    for path in candidates:
        resolved = path.resolve()
        if resolved in seen or not resolved.is_file():
            continue
        seen.add(resolved)
        return json.loads(resolved.read_text(encoding="utf-8"))
    return None


def require_companion_revision(cid: str, data: bytes, digest: str, used: dict | None, pins: dict) -> dict:
    spec = pins[cid]
    if len(data) == spec["rejected_main_size"] or digest == spec["rejected_main_sha256"]:
        raise SystemExit(
            f"{spec['file']} 仍是 {spec['repo']} main 分支旧构建，已拒绝打包。"
            f"请改用 {spec['branch']} @ {spec['commit']}。"
        )
    if not used or cid not in used:
        raise SystemExit(
            f"缺少 {spec['file']} 的来源记录。请先运行 python3 installer/prepare_companions.py。"
        )
    record = used[cid]
    if record.get("commit") != spec["commit"] or record.get("branch") != spec["branch"]:
        raise SystemExit(
            f"{spec['file']} 来源不是固定修订 {spec['branch']} @ {spec['commit']}。"
        )
    if record.get("sha256") != digest:
        raise SystemExit(f"{spec['file']} 与来源记录中的 SHA-256 不一致，已拒绝打包。")
    return {
        "repo": spec["repo"],
        "branch": spec["branch"],
        "commit": spec["commit"],
        "sha256": digest,
        "size": len(data),
    }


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
    roots.extend(
        [
            ROOT / "local-dlls" / "dependencies",
            Path.home() / ".nuget" / "packages" / "newtonsoft.json" / "13.0.3" / "lib" / "net45",
        ]
    )
    return roots


def find_local(name: str, roots: list[Path]) -> Path | None:
    for folder in roots:
        for candidate in (folder / name, folder / "modules" / name, folder / "dependencies" / name):
            if candidate.is_file():
                return candidate
    return None


def download(url: str) -> bytes:
    request = urllib.request.Request(url, headers={"User-Agent": "SLDataAPI-Setup"})
    with urllib.request.urlopen(request, timeout=60) as response:
        return response.read()


def fetch_dependency(cid: str, name: str) -> bytes:
    if cid == "harmony":
        blob = download(HARMONY_ZIP_URL)
        if sha256_bytes(blob) != HARMONY_ZIP_SHA256:
            raise SystemExit("Harmony 压缩包 SHA-256 不匹配，已拒绝打包。")
        with zipfile.ZipFile(io.BytesIO(blob)) as zf:
            data = zf.read(HARMONY_ZIP_ENTRY)
        if sha256_bytes(data) != HARMONY_DLL_SHA256:
            raise SystemExit("0Harmony.dll SHA-256 不匹配，已拒绝打包。")
        return data
    blob = download(NEWTONSOFT_NUPKG_URL)
    if sha256_bytes(blob) != NEWTONSOFT_NUPKG_SHA256:
        raise SystemExit("Newtonsoft.Json 软件包 SHA-256 不匹配，已拒绝打包。")
    with zipfile.ZipFile(io.BytesIO(blob)) as zf:
        data = zf.read("lib/net45/Newtonsoft.Json.dll")
    if sha256_bytes(data) != NEWTONSOFT_DLL_SHA256:
        raise SystemExit("Newtonsoft.Json.dll SHA-256 不匹配，已拒绝打包。")
    return data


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

    dep_bytes: list[tuple[str, str, bytes]] = []
    for cid, name in DEPENDENCIES:
        expected = HARMONY_DLL_SHA256 if cid == "harmony" else NEWTONSOFT_DLL_SHA256
        path = find_local(name, roots)
        data = path.read_bytes() if path is not None else b""
        if sha256_bytes(data) != expected:
            try:
                data = fetch_dependency(cid, name)
            except Exception as exc:  # noqa: BLE001
                missing.append(f"{name}（{exc}）")
                continue
        if sha256_bytes(data) != expected:
            raise SystemExit(f"{name} 不是已固定校验的依赖文件，已拒绝打包。")
        dep_bytes.append((cid, name, data))

    if missing:
        print("离线载荷缺少当前构建文件，已拒绝打包：", file=sys.stderr)
        for name in missing:
            print(f"  - {name}", file=sys.stderr)
        print("请先从当前源码构建核心与仓内模块，并用 python3 installer/prepare_companions.py 按固定修订构建 EchoExpress 与 HitINF，再准备 0Harmony.dll 与 Newtonsoft.Json.dll 后重新打包。", file=sys.stderr)
        print("不会下载旧正式发布的 SLDataAPI.dll。", file=sys.stderr)
        return 2

    if PAYLOAD.exists():
        shutil.rmtree(PAYLOAD)
    PAYLOAD.mkdir(parents=True)

    files = []
    companion_pins = load_companion_sources()
    used_companions = find_used_companion_sources(roots)
    recorded_companions = {}
    for cid, name, is_module, path in found:
        data = path.read_bytes()
        if data[:2] != b"MZ":
            raise SystemExit(f"{name} 不是有效 DLL：{path}")
        digest = sha256_bytes(data)
        if cid == "core" and (len(data) in REJECTED_CORE_SIZES or digest in REJECTED_CORE_SHA256):
            raise SystemExit(
                "找到的 SLDataAPI.dll 是旧正式发布核心，不是当前精简构建，已拒绝打包。"
            )
        if cid in companion_pins:
            recorded_companions[cid] = require_companion_revision(
                cid, data, digest, used_companions, companion_pins
            )
        relative = f"modules/{name}" if is_module else name
        dest = PAYLOAD / relative
        dest.parent.mkdir(parents=True, exist_ok=True)
        dest.write_bytes(data)
        files.append({"id": cid, "file": relative, "sha256": digest, "size": len(data)})

    for cid, name, data in dep_bytes:
        if data[:2] != b"MZ":
            raise SystemExit(f"{name} 不是有效 DLL")
        relative = f"dependencies/{name}"
        dest = PAYLOAD / relative
        dest.parent.mkdir(parents=True, exist_ok=True)
        dest.write_bytes(data)
        files.append({"id": cid, "file": relative, "sha256": sha256_bytes(data), "size": len(data)})

    (PAYLOAD / "manifest.json").write_text(
        json.dumps({"files": files, "companions": recorded_companions}, indent=2) + "\n",
        encoding="utf-8",
    )
    zip_path = PAYLOAD / "payload.zip"
    with zipfile.ZipFile(zip_path, "w", compression=zipfile.ZIP_DEFLATED) as zf:
        for path in sorted(PAYLOAD.rglob("*")):
            if path.is_file() and path.name != "payload.zip":
                zf.write(path, path.relative_to(PAYLOAD).as_posix())
    print(f"packed {len(files)} files into {PAYLOAD}")
    for item in files:
        print(f"  {item['file']}  {item['size']}  {item['sha256']}")
    for cid, record in recorded_companions.items():
        print(f"  {cid}  {record['repo']}  {record['branch']}  {record['commit']}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
