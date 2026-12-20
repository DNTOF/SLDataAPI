#!/usr/bin/env python3
# Copyright (C) 2026 DNT_OF
# SPDX-License-Identifier: Apache-2.0
# Original project: https://github.com/DNTOF/SLDataAPI
"""下载本次工作流运行中已保留的制品。不写入 GitHub Release。"""

from __future__ import annotations

import argparse
import base64
import json
import os
import sys
import urllib.error
import urllib.request
import zipfile
from pathlib import Path


def fail(message: str) -> None:
    raise SystemExit(message)


def backend_ids(token: str) -> tuple[str, str]:
    parts = token.split(".")
    if len(parts) < 2:
        fail("ACTIONS_RUNTIME_TOKEN 格式无法解析，未能下载制品。")
    padded = parts[1] + "=" * (-len(parts[1]) % 4)
    payload = json.loads(base64.urlsafe_b64decode(padded.encode("ascii")))
    scopes = payload.get("scp", "")
    if isinstance(scopes, list):
        scopes = " ".join(str(item) for item in scopes)
    for scope in str(scopes).split():
        items = scope.split(":")
        if items[0] == "Actions.Results" and len(items) == 3:
            return items[1], items[2]
    fail("ACTIONS_RUNTIME_TOKEN 没有制品范围，未能下载制品。")
    raise AssertionError


def twirp(url: str, token: str, body: dict) -> dict:
    request = urllib.request.Request(
        url,
        data=json.dumps(body).encode("utf-8"),
        headers={
            "Authorization": f"Bearer {token}",
            "Content-Type": "application/json",
            "Accept": "application/json",
        },
        method="POST",
    )
    try:
        with urllib.request.urlopen(request, timeout=60) as response:
            return json.loads(response.read().decode("utf-8"))
    except urllib.error.HTTPError as exc:
        detail = exc.read().decode("utf-8", errors="replace")
        fail(f"制品服务请求失败：HTTP {exc.code} {detail}")
    except urllib.error.URLError as exc:
        fail(f"制品服务无法连接：{exc}")
    raise AssertionError


def download_blob(signed_url: str) -> bytes:
    request = urllib.request.Request(signed_url, method="GET")
    try:
        with urllib.request.urlopen(request, timeout=180) as response:
            return response.read()
    except urllib.error.HTTPError as exc:
        detail = exc.read().decode("utf-8", errors="replace")
        fail(f"制品内容下载失败：HTTP {exc.code} {detail}")
    except urllib.error.URLError as exc:
        fail(f"制品内容无法下载：{exc}")
    raise AssertionError


def main() -> int:
    parser = argparse.ArgumentParser(description="下载工作流制品")
    parser.add_argument("--name", required=True)
    parser.add_argument("--dest", required=True)
    args = parser.parse_args()

    token = os.environ.get("ACTIONS_RUNTIME_TOKEN", "").strip()
    results_url = os.environ.get("ACTIONS_RESULTS_URL", "").strip()
    if not token or not results_url:
        fail("当前步骤没有制品下载凭据，未能下载制品。")

    run_id, job_id = backend_ids(token)
    base = results_url.rstrip("/") + "/twirp/github.actions.results.api.v1.ArtifactService"
    signed = twirp(
        f"{base}/GetSignedArtifactURL",
        token,
        {
            "workflowRunBackendId": run_id,
            "workflowJobRunBackendId": job_id,
            "name": args.name,
        },
    )
    url = signed.get("signedUrl") or signed.get("signed_url")
    if not url:
        fail(f"GetSignedArtifactURL 未返回下载地址：{args.name}")

    dest = Path(args.dest)
    dest.mkdir(parents=True, exist_ok=True)
    blob = download_blob(url)
    zip_path = dest / f"{args.name}.zip"
    zip_path.write_bytes(blob)
    with zipfile.ZipFile(zip_path) as archive:
        archive.extractall(dest)
    zip_path.unlink()
    print(f"已下载工作流制品 {args.name} 到 {dest}")
    for path in sorted(dest.iterdir()):
        if path.is_file():
            print(f"  {path.name}  {path.stat().st_size}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
