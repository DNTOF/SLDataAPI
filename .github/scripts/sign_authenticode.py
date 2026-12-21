#!/usr/bin/env python3
# Copyright (C) 2026 DNT_OF
# SPDX-License-Identifier: Apache-2.0
# Original project: https://github.com/DNTOF/SLDataAPI
"""对 Windows 可执行文件做 Authenticode 签名。

证书只能来自受保护环境变量，不能使用服务器 TLS 证书 sld_tls.pfx，
也不能把自签证书说成受信任签名。没有合适证书时明确报告未签名。
"""

from __future__ import annotations

import argparse
import base64
import os
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

CODE_SIGNING_EKU = "1.3.6.1.5.5.7.3.3"
FORBIDDEN_NAMES = ("sld_tls.pfx", "sld_tls.pwd")


def run(cmd: list[str], check: bool = True) -> subprocess.CompletedProcess[str]:
    return subprocess.run(cmd, text=True, capture_output=True, check=check)


def pe_has_certificate_table(path: Path) -> bool:
    data = path.read_bytes()
    if data[:2] != b"MZ":
        return False
    e_lfanew = int.from_bytes(data[0x3C:0x40], "little")
    magic = int.from_bytes(data[e_lfanew + 24 : e_lfanew + 26], "little")
    dd = e_lfanew + 24 + (112 if magic == 0x20B else 96)
    cert_rva = int.from_bytes(data[dd + 4 * 8 : dd + 4 * 8 + 4], "little")
    cert_size = int.from_bytes(data[dd + 4 * 8 + 4 : dd + 4 * 8 + 8], "little")
    return cert_rva != 0 and cert_size != 0


def load_pfx() -> tuple[Path, str] | None:
    path_text = os.environ.get("AUTHENTICODE_PFX_PATH", "").strip()
    password = os.environ.get("AUTHENTICODE_PFX_PASSWORD", "")
    blob = os.environ.get("AUTHENTICODE_PFX_BASE64", "").strip()
    if path_text:
        path = Path(path_text)
        if path.name.lower() in FORBIDDEN_NAMES or "sld_tls" in path.name.lower():
            raise SystemExit("拒绝使用服务器 TLS 证书作为 Authenticode 代码签名证书。")
        if not path.is_file():
            raise SystemExit(f"找不到代码签名证书文件：{path}")
        return path, password
    if blob:
        raw = base64.b64decode(blob)
        handle = tempfile.NamedTemporaryFile(prefix="authenticode-", suffix=".pfx", delete=False)
        handle.write(raw)
        handle.close()
        return Path(handle.name), password
    return None


def certificate_is_code_signing(pfx: Path, password: str) -> tuple[bool, str]:
    proc = run(
        [
            "openssl",
            "pkcs12",
            "-in",
            str(pfx),
            "-nokeys",
            "-passin",
            f"pass:{password}",
        ],
        check=False,
    )
    if proc.returncode != 0:
        return False, "无法读取代码签名证书，或口令不正确。"
    parsed = subprocess.run(
        ["openssl", "x509", "-noout", "-ext", "extendedKeyUsage", "-subject", "-issuer"],
        input=proc.stdout,
        text=True,
        capture_output=True,
        check=False,
    )
    text = parsed.stdout + parsed.stderr
    if "TLS Web Server Authentication" in text and "Code Signing" not in text:
        return False, "该证书只有 TLS 用途，不能用于 Authenticode。"
    if "Code Signing" not in text and CODE_SIGNING_EKU not in text:
        return False, "该证书没有代码签名扩展用途 Code Signing。"
    if "CN = localhost" in text or "CN=localhost" in text:
        return False, "localhost 证书不能作为 Authenticode 代码签名证书。"
    return True, text.strip()


def sign_one(exe: Path, pfx: Path, password: str) -> None:
    tool = shutil.which("osslsigncode")
    if not tool:
        raise SystemExit("未找到 osslsigncode，无法写入 Authenticode 签名。")
    signed = exe.with_suffix(exe.suffix + ".signed")
    proc = run(
        [
            tool,
            "sign",
            "-pkcs12",
            str(pfx),
            "-pass",
            password,
            "-h",
            "sha256",
            "-in",
            str(exe),
            "-out",
            str(signed),
        ],
        check=False,
    )
    if proc.returncode != 0:
        if signed.exists():
            signed.unlink()
        raise SystemExit(f"签名失败：{exe}\n{proc.stdout}{proc.stderr}")
    signed.replace(exe)


def main() -> int:
    parser = argparse.ArgumentParser(description="Authenticode 签名 Windows 可执行文件")
    parser.add_argument("exe", nargs="+")
    parser.add_argument("--require-signed", action="store_true", help="没有有效签名时失败")
    args = parser.parse_args()

    loaded = load_pfx()
    if loaded is None:
        print("未提供 Authenticode 代码签名证书，已跳过签名。")
        print("缺少的材料：AUTHENTICODE_PFX_PATH 或 AUTHENTICODE_PFX_BASE64，以及 AUTHENTICODE_PFX_PASSWORD。")
        print("证书必须带 Code Signing 用途，且不能是 sld_tls.pfx。")
        print("当前构建不能向 GitHub secret 写入证书，因此这些可执行文件保持未签名。")
        for item in args.exe:
            path = Path(item)
            signed = pe_has_certificate_table(path)
            print(f"{path}: {'已签名' if signed else '未签名'}")
            if args.require_signed or signed:
                if not signed:
                    return 2
        return 2 if args.require_signed else 0

    pfx, password = loaded
    ok, detail = certificate_is_code_signing(pfx, password)
    if not ok:
        print(detail)
        print("未签名：提供的证书不能用于 Authenticode。")
        return 2

    for item in args.exe:
        path = Path(item)
        sign_one(path, pfx, password)
        if not pe_has_certificate_table(path):
            raise SystemExit(f"{path} 签名后仍未写入证书表，已拒绝称为已签名。")
        print(f"{path}: 已签名")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
