#!/usr/bin/env python3
# Copyright (C) 2026 DNT_OF
# SPDX-License-Identifier: Apache-2.0
# Original project: https://github.com/DNTOF/SLDataAPI
"""下载本次工作流运行中已保留的制品。不写入 GitHub Release。"""

from __future__ import annotations

import argparse
import json
import os
import sys
import urllib.error
import urllib.request
import zipfile
from pathlib import Path


def fail(message: str) -> None:
    raise SystemExit(message)


class StripAuthRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        redirected = super().redirect_request(req, fp, code, msg, headers, newurl)
        if redirected is not None:
            redirected.headers.pop("Authorization", None)
            redirected.unredirected_hdrs.pop("Authorization", None)
        return redirected


def github_request(url: str, token: str) -> bytes:
    request = urllib.request.Request(
        url,
        headers={
            "Authorization": f"Bearer {token}",
            "Accept": "application/vnd.github+json",
            "X-GitHub-Api-Version": "2022-11-28",
            "User-Agent": "SLDataAPI-CI",
        },
        method="GET",
    )
    opener = urllib.request.build_opener(StripAuthRedirect)
    try:
        with opener.open(request, timeout=180) as response:
            return response.read()
    except urllib.error.HTTPError as exc:
        detail = exc.read().decode("utf-8", errors="replace")
        fail(f"GitHub 制品请求失败：HTTP {exc.code} {detail}")
    except urllib.error.URLError as exc:
        fail(f"GitHub 制品服务无法连接：{exc}")
    raise AssertionError


def download_via_github_token(name: str, dest: Path) -> bool:
    token = (os.environ.get("GITHUB_TOKEN") or os.environ.get("GH_TOKEN") or "").strip()
    repo = os.environ.get("GITHUB_REPOSITORY", "").strip()
    run_id = os.environ.get("GITHUB_RUN_ID", "").strip()
    if not token or not repo or not run_id:
        return False

    listing = json.loads(
        github_request(
            f"https://api.github.com/repos/{repo}/actions/runs/{run_id}/artifacts?per_page=100",
            token,
        ).decode("utf-8")
    )
    artifacts = listing.get("artifacts") or []
    match = next((item for item in artifacts if item.get("name") == name), None)
    if match is None:
        fail(f"本次运行没有名为 {name} 的工作流制品。")
    archive_url = match.get("archive_download_url")
    if not archive_url:
        fail(f"制品 {name} 没有下载地址。")

    blob = github_request(archive_url, token)
    zip_path = dest / f"{name}.zip"
    zip_path.write_bytes(blob)
    with zipfile.ZipFile(zip_path) as archive:
        archive.extractall(dest)
    zip_path.unlink()
    return True


def main() -> int:
    parser = argparse.ArgumentParser(description="下载工作流制品")
    parser.add_argument("--name", required=True)
    parser.add_argument("--dest", required=True)
    args = parser.parse_args()

    dest = Path(args.dest)
    dest.mkdir(parents=True, exist_ok=True)
    if not download_via_github_token(args.name, dest):
        fail("当前步骤没有 GitHub token，未能下载制品。")

    print(f"已下载工作流制品 {args.name} 到 {dest}")
    for path in sorted(dest.iterdir()):
        if path.is_file():
            print(f"  {path.name}  {path.stat().st_size}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
