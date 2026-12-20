#!/usr/bin/env python3
# Copyright (C) 2026 DNT_OF
# SPDX-License-Identifier: Apache-2.0
# Original project: https://github.com/DNTOF/SLDataAPI
"""把本次作业生成的文件保留为可下载的工作流制品。

不使用官方 artifact action，也不写入 GitHub Release。
上传失败时明确失败，不声称文件已经保留。
"""

from __future__ import annotations

import argparse
import base64
import hashlib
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
        fail("ACTIONS_RUNTIME_TOKEN 格式无法解析，未能保留制品。")
    padded = parts[1] + "=" * (-len(parts[1]) % 4)
    payload = json.loads(base64.urlsafe_b64decode(padded.encode("ascii")))
    scopes = payload.get("scp", "")
    if isinstance(scopes, list):
        scopes = " ".join(str(item) for item in scopes)
    for scope in str(scopes).split():
        items = scope.split(":")
        if items[0] == "Actions.Results" and len(items) == 3:
            return items[1], items[2]
    fail("ACTIONS_RUNTIME_TOKEN 没有制品上传范围，未能保留制品。")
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


def make_zip(files: list[Path], zip_path: Path) -> None:
    with zipfile.ZipFile(zip_path, "w", compression=zipfile.ZIP_DEFLATED) as archive:
        for path in files:
            archive.write(path, path.name)


def upload_blob(signed_url: str, data: bytes) -> None:
    request = urllib.request.Request(
        signed_url,
        data=data,
        headers={
            "x-ms-blob-type": "BlockBlob",
            "Content-Type": "application/zip",
            "Content-Length": str(len(data)),
        },
        method="PUT",
    )
    try:
        with urllib.request.urlopen(request, timeout=180) as response:
            if response.status not in (200, 201):
                fail(f"制品内容上传失败：HTTP {response.status}")
    except urllib.error.HTTPError as exc:
        detail = exc.read().decode("utf-8", errors="replace")
        fail(f"制品内容上传失败：HTTP {exc.code} {detail}")
    except urllib.error.URLError as exc:
        fail(f"制品内容无法上传：{exc}")


def main() -> int:
    parser = argparse.ArgumentParser(description="保留工作流制品")
    parser.add_argument("--name", required=True)
    parser.add_argument("files", nargs="+")
    args = parser.parse_args()

    token = os.environ.get("ACTIONS_RUNTIME_TOKEN", "").strip()
    results_url = os.environ.get("ACTIONS_RESULTS_URL", "").strip()
    if not token or not results_url:
        fail("当前不在 GitHub Actions 作业中，未能保留制品。")

    files = [Path(item) for item in args.files]
    missing = [str(path) for path in files if not path.is_file()]
    if missing:
        fail("缺少要保留的文件：" + ", ".join(missing))

    work = Path(os.environ.get("RUNNER_TEMP", "/tmp")) / f"{args.name}.zip"
    make_zip(files, work)
    data = work.read_bytes()
    digest = hashlib.sha256(data).hexdigest()
    run_id, job_id = backend_ids(token)
    base = results_url.rstrip("/") + "/twirp/github.actions.results.api.v1.ArtifactService"
    created = twirp(
        f"{base}/CreateArtifact",
        token,
        {
            "workflowRunBackendId": run_id,
            "workflowJobRunBackendId": job_id,
            "name": args.name,
            "version": 7,
            "mimeType": "application/zip",
        },
    )
    signed = created.get("signedUploadUrl") or created.get("signed_upload_url")
    if not created.get("ok") or not signed:
        fail("CreateArtifact 未返回上传地址，未能保留制品。")
    upload_blob(signed, data)
    finalized = twirp(
        f"{base}/FinalizeArtifact",
        token,
        {
            "workflowRunBackendId": run_id,
            "workflowJobRunBackendId": job_id,
            "name": args.name,
            "size": str(len(data)),
            "hash": f"sha256:{digest}",
        },
    )
    if not finalized.get("ok"):
        fail("FinalizeArtifact 失败，未能保留制品。")
    artifact_id = finalized.get("artifactId") or finalized.get("artifact_id")
    print(f"已保留工作流制品 {args.name}.zip")
    print(f"artifact_id={artifact_id}")
    print(f"size={len(data)}")
    print(f"sha256={digest}")
    for path in files:
        print(f"  {path.name}  {path.stat().st_size}")
    run = os.environ.get("GITHUB_RUN_ID", "")
    repo = os.environ.get("GITHUB_REPOSITORY", "")
    if run and repo:
        print(f"下载页: https://github.com/{repo}/actions/runs/{run}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
