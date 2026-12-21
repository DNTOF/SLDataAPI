#!/usr/bin/env python3
# Copyright (C) 2026 DNT_OF
# SPDX-License-Identifier: Apache-2.0
# Original project: https://github.com/DNTOF/SLDataAPI
"""按固定修订构建 EchoExpress 与 HitINF，并写入 local-dlls。不修改这两个仓库。"""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import shutil
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent
SOURCES = ROOT / "companion-sources.json"
CACHE = ROOT / ".companion-src"
LOCAL = ROOT / "local-dlls"
USED = LOCAL / "companion-sources.used.json"

PROJECTS = {
    "echo": ("EchoExpress", Path("EchoExpress") / "EchoExpress.csproj"),
    "hitinf": ("HitINF", Path("HitINF") / "HitINF.csproj"),
}


def sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as handle:
        for chunk in iter(lambda: handle.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def run(cmd: list[str], cwd: Path | None = None) -> None:
    print("+", " ".join(cmd))
    subprocess.run(cmd, cwd=cwd, check=True)


def load_sources() -> dict:
    return json.loads(SOURCES.read_text(encoding="utf-8"))


def ensure_checkout(cid: str, spec: dict) -> Path:
    folder_name, _ = PROJECTS[cid]
    dest = CACHE / folder_name
    url = f"https://github.com/{spec['repo']}.git"
    if not dest.exists():
        CACHE.mkdir(parents=True, exist_ok=True)
        run(["git", "clone", url, str(dest)])
    run(["git", "fetch", "origin", spec["branch"]], cwd=dest)
    run(["git", "checkout", "--detach", spec["commit"]], cwd=dest)
    head = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=dest, text=True).strip()
    if head != spec["commit"]:
        raise SystemExit(f"{spec['repo']} 检出结果不是固定修订 {spec['commit']}，实际为 {head}")
    dirty = subprocess.check_output(["git", "status", "--porcelain"], cwd=dest, text=True)
    if dirty.strip():
        raise SystemExit(f"{spec['repo']} 工作区有改动，已拒绝构建。不要修改伴随插件仓库。")
    return dest


def find_built_dll(repo: Path, file_name: str) -> Path:
    matches = sorted(repo.rglob(file_name))
    release = [p for p in matches if "bin" in p.parts and "Release" in p.parts and p.name == file_name]
    if not release:
        raise SystemExit(f"未找到 Release 构建产物 {file_name}")
    return release[-1]


def main() -> int:
    parser = argparse.ArgumentParser(description="按固定修订构建伴随插件")
    parser.add_argument("--scpsl-dir", default=os.environ.get("SCPSL_DIR", ""), help="SCP:SL Managed 目录")
    parser.add_argument("--labapi-dir", default=os.environ.get("LABAPI_DIR", ""), help="LabAPI 目录")
    args = parser.parse_args()

    sources = load_sources()
    LOCAL.mkdir(parents=True, exist_ok=True)
    used = {}
    for cid, spec in sources.items():
        repo = ensure_checkout(cid, spec)
        _, project = PROJECTS[cid]
        cmd = [
            "dotnet",
            "build",
            str(repo / project),
            "-c",
            "Release",
            "-p:EnableSourceControlManagerQueries=false",
        ]
        if args.scpsl_dir:
            cmd.append(f"-p:SCPSL_DIR={args.scpsl_dir}")
        if args.labapi_dir:
            cmd.append(f"-p:LABAPI_DIR={args.labapi_dir}")
        run(cmd)
        built = find_built_dll(repo, spec["file"])
        data = built.read_bytes()
        digest = sha256_file(built)
        if len(data) == spec["rejected_main_size"] or digest == spec["rejected_main_sha256"]:
            raise SystemExit(f"{spec['file']} 仍是 main 分支旧构建，已拒绝。")
        dest = LOCAL / spec["file"]
        shutil.copy2(built, dest)
        used[cid] = {
            "repo": spec["repo"],
            "branch": spec["branch"],
            "commit": spec["commit"],
            "file": spec["file"],
            "sha256": digest,
            "size": len(data),
        }
        print(f"{spec['file']}  {len(data)}  {digest}  {spec['commit']}")

    USED.write_text(json.dumps(used, indent=2) + "\n", encoding="utf-8")
    print(f"wrote {USED}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
