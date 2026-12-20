#!/usr/bin/env python3
# Copyright (C) 2026 DNT_OF
# SPDX-License-Identifier: Apache-2.0
# Original project: https://github.com/DNTOF/SLDataAPI
"""确认离线载荷是正式包可用的真实插件 DLL，而不是 CI 占位文件。"""

from __future__ import annotations

import json
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent
PAYLOAD = ROOT / "payload"
MIN_PLUGIN_SIZE = 1024


def main() -> int:
    manifest_path = PAYLOAD / "manifest.json"
    zip_path = PAYLOAD / "payload.zip"
    if not manifest_path.is_file() or not zip_path.is_file():
        print("缺少正式离线载荷。", file=sys.stderr)
        return 2
    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    if manifest.get("ci_stub") is True:
        print("当前载荷是 CI 占位包，不能作为正式离线安装包。", file=sys.stderr)
        return 2
    companions = manifest.get("companions") or {}
    if any(record.get("stub") is True for record in companions.values()):
        print("伴随插件记录仍是占位文件，不能作为正式离线安装包。", file=sys.stderr)
        return 2
    for item in manifest.get("files") or []:
        path = PAYLOAD / item["file"]
        size = path.stat().st_size if path.is_file() else 0
        if item["file"].endswith(".dll") and size < MIN_PLUGIN_SIZE:
            print(f"{item['file']} 过小，像是占位文件。", file=sys.stderr)
            return 2
        print(f"{item['file']}  {size}")
    print("正式离线载荷检查通过：使用真实插件 DLL。")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
