#!/usr/bin/env bash
# Copyright (C) 2026 DNT_OF
# SPDX-License-Identifier: Apache-2.0
# Original project: https://github.com/DNTOF/SLDataAPI
# 在 Ubuntu runner 上安装 Rust 与 Windows GNU 交叉编译工具。不使用第三方 action。
set -euo pipefail

sudo apt-get update
sudo DEBIAN_FRONTEND=noninteractive apt-get install -y \
  build-essential \
  pkg-config \
  mingw-w64 \
  gcc-mingw-w64-x86-64 \
  libgtk-3-dev \
  libxcb-render0-dev \
  libxcb-shape0-dev \
  libxcb-xfixes0-dev \
  libxkbcommon-dev \
  libxkbcommon-x11-dev \
  libwayland-dev \
  libssl-dev \
  osslsigncode \
  icoutils

if ! command -v rustup >/dev/null 2>&1; then
  curl --proto '=https' --tlsv1.2 -sSf https://sh.rustup.rs | sh -s -- -y --default-toolchain stable --profile minimal
fi
# shellcheck disable=SC1091
source "${HOME}/.cargo/env"
rustup target add x86_64-pc-windows-gnu
rustc --version
cargo --version
x86_64-w64-mingw32-gcc --version | head -n 1
