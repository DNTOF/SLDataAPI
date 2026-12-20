#!/usr/bin/env bash
# Copyright (C) 2026 DNT_OF
# SPDX-License-Identifier: Apache-2.0
# Original project: https://github.com/DNTOF/SLDataAPI
# 用当前源码和固定伴随插件修订编译真实 DLL，并打成正式离线载荷。
set -euo pipefail

if [ -z "${SCPSL_DIR:-}" ] || [ ! -f "${SCPSL_DIR}/Assembly-CSharp.dll" ]; then
  echo "缺少 SCPSL_DIR 游戏程序集，无法编译真实插件 DLL。" >&2
  exit 1
fi

if ! command -v dotnet >/dev/null 2>&1; then
  curl -fsSL https://dot.net/v1/dotnet-install.sh -o "${RUNNER_TEMP:-/tmp}/dotnet-install.sh"
  bash "${RUNNER_TEMP:-/tmp}/dotnet-install.sh" --channel 8.0 --install-dir "${RUNNER_TEMP:-/tmp}/dotnet"
  export PATH="${RUNNER_TEMP:-/tmp}/dotnet:${PATH}"
  export DOTNET_ROOT="${RUNNER_TEMP:-/tmp}/dotnet"
fi

LABAPI_DIR="${LABAPI_DIR:-${RUNNER_TEMP:-/tmp}/labapi}"
export LABAPI_DIR
mkdir -p "${LABAPI_DIR}/dependencies/global"
if [ ! -f "${LABAPI_DIR}/LabApi.dll" ]; then
  if [ ! -f "${SCPSL_DIR}/LabApi.dll" ]; then
    echo "缺少 LabApi.dll，无法编译真实插件 DLL。" >&2
    exit 1
  fi
  cp "${SCPSL_DIR}/LabApi.dll" "${LABAPI_DIR}/LabApi.dll"
fi

python3 - <<'PY'
import hashlib
import io
import urllib.request
import zipfile
from pathlib import Path
import os

url = "https://github.com/pardeike/Harmony/releases/download/v2.3.6.0/Harmony-Fat.2.3.6.0.zip"
expected_zip = "a6460c2dd4712041c83bed0f87eb34fe5f6c7bb332011f43ad9e4eae2ddfdcba"
expected_dll = "ac6680dbd3e00d6b0a1d4e9e214144c77fed274527a6a35162f7e5d99d68c7fb"
req = urllib.request.Request(url, headers={"User-Agent": "SLDataAPI-Setup"})
with urllib.request.urlopen(req, timeout=60) as response:
    blob = response.read()
digest = hashlib.sha256(blob).hexdigest()
if digest != expected_zip:
    raise SystemExit(f"Harmony 压缩包 SHA-256 不匹配：{digest}")
with zipfile.ZipFile(io.BytesIO(blob)) as archive:
    data = archive.read("net48/0Harmony.dll")
dll_digest = hashlib.sha256(data).hexdigest()
if dll_digest != expected_dll:
    raise SystemExit(f"0Harmony.dll SHA-256 不匹配：{dll_digest}")
dest = Path(os.environ["LABAPI_DIR"]) / "dependencies" / "global" / "0Harmony.dll"
dest.parent.mkdir(parents=True, exist_ok=True)
dest.write_bytes(data)
print(f"wrote {dest} {len(data)} {dll_digest}")
PY

export LABAPI_DIR
dotnet build SLDataAPI.csproj -c Release \
  -p:SCPSL_DIR="${SCPSL_DIR}" \
  -p:LABAPI_DIR="${LABAPI_DIR}" \
  -p:EnableSourceControlManagerQueries=false

for module in DangerZone Replay Map DisplayKit Reports SlPlayer WebDav; do
  dotnet build "modules/SLDataAPI.Module.${module}/SLDataAPI.Module.${module}.csproj" -c Release \
    -p:SCPSL_DIR="${SCPSL_DIR}" \
    -p:LABAPI_DIR="${LABAPI_DIR}" \
    -p:EnableSourceControlManagerQueries=false
done

python3 installer/prepare_companions.py --scpsl-dir "${SCPSL_DIR}" --labapi-dir "${LABAPI_DIR}"
python3 installer/prepare_payload.py
python3 installer/check_formal_payload.py
