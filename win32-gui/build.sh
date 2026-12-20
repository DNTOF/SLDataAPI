#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "$0")/.." && pwd)"
GUI_DIR="$ROOT_DIR/win32-gui"
BUILD_DIR="$GUI_DIR/build"
ART_DIR="$ROOT_DIR/bin-artifacts"
OUT_LINUX="$ART_DIR/Setting"
OUT_WIN="$ART_DIR/Setting.exe"

mkdir -p "$BUILD_DIR" "$ART_DIR"
rm -f "$ART_DIR"/sldataapi-studio-*

echo "=== [1/6] Generating bilingual LZSS-compressed metadata ==="
python3 "$GUI_DIR/gen_metadata.py"

echo "=== [2/6] Compiling and running Linux C11 unit tests ==="
gcc -std=c11 -Wall -Wextra -Werror -O2 \
    -I"$GUI_DIR/src" \
    "$GUI_DIR/src/lzss.c" \
    "$GUI_DIR/src/core.c" \
    "$GUI_DIR/tests/test_core.c" \
    -o "$BUILD_DIR/test_core"
"$BUILD_DIR/test_core"

echo "=== [3/6] Compiling Linux native termios/ANSI TUI (bin-artifacts/Setting) ==="
gcc -std=c11 -Wall -Wextra -Werror \
    -Os -flto -ffunction-sections -fdata-sections -fno-ident \
    -fno-asynchronous-unwind-tables -fno-unwind-tables \
    -I"$GUI_DIR/src" \
    "$GUI_DIR/src/lzss.c" \
    "$GUI_DIR/src/core.c" \
    "$GUI_DIR/src/linux_tui.c" \
    -Wl,--gc-sections -Wl,--strip-all -Wl,--build-id=none \
    -o "$OUT_LINUX"
strip --strip-all -R .comment -R .note "$OUT_LINUX"

LINUX_SIZE=$(stat -c%s "$OUT_LINUX")
echo "Output: $OUT_LINUX ($LINUX_SIZE bytes, $((LINUX_SIZE / 1024)) KB)"
echo "--- Linux ldd ---"
ldd "$OUT_LINUX"
NON_LIBC=$(ldd "$OUT_LINUX" | awk '{print $1}' | grep -vE '^(linux-vdso|libc\.so\.6|/lib64/ld-linux|ld-linux)' || true)
if [ -n "$NON_LIBC" ]; then
    echo "ERROR: Unexpected shared library dependency: $NON_LIBC"
    exit 1
fi
if [ "$LINUX_SIZE" -ge 133120 ]; then
    echo "ERROR: Linux binary size $LINUX_SIZE bytes exceeds 130 KB limit!"
    exit 1
fi

echo "=== [4/6] Compiling Win32 resources (manifest) ==="
x86_64-w64-mingw32-windres "$GUI_DIR/src/app.rc" -O coff -o "$BUILD_DIR/app.res"

echo "=== [5/6] Cross-compiling pure Win32 GUI (bin-artifacts/Setting.exe) ==="
x86_64-w64-mingw32-gcc -std=c11 -Wall -Wextra -Werror \
    -Os -flto -ffunction-sections -fdata-sections -fno-ident \
    -fno-asynchronous-unwind-tables -fno-unwind-tables \
    -fno-stack-protector -fomit-frame-pointer \
    -D__USE_MINGW_ANSI_STDIO=0 \
    -DUNICODE -D_UNICODE \
    -mwindows -municode \
    -I"$GUI_DIR/src" \
    "$GUI_DIR/src/lzss.c" \
    "$GUI_DIR/src/core.c" \
    "$GUI_DIR/src/win_http.c" \
    "$GUI_DIR/src/win_main.c" \
    "$BUILD_DIR/app.res" \
    -lcomctl32 -lwinhttp -lshell32 -lole32 -lbcrypt \
    -Wl,--gc-sections -Wl,--strip-all -Wl,--build-id=none \
    -o "$OUT_WIN"
x86_64-w64-mingw32-strip --strip-all -R .comment -R .note "$OUT_WIN"

WIN_SIZE=$(stat -c%s "$OUT_WIN")
echo "Output: $OUT_WIN ($WIN_SIZE bytes, $((WIN_SIZE / 1024)) KB)"
x86_64-w64-mingw32-objdump -h "$OUT_WIN"
echo "--- Windows imported DLLs ---"
x86_64-w64-mingw32-objdump -p "$OUT_WIN" | grep "DLL Name:"

if [ "$WIN_SIZE" -ge 143360 ]; then
    echo "ERROR: Windows binary size $WIN_SIZE bytes exceeds 140 KB limit!"
    exit 1
fi

echo "=== [6/6] Running Linux headless bilingual self-checks ==="
env -u LC_ALL -u LC_MESSAGES LANG=zh_CN.UTF-8 "$OUT_LINUX" --check --demo
echo "---"
env -u LC_ALL -u LC_MESSAGES LANG=en_US.UTF-8 "$OUT_LINUX" --check --demo

echo "=== Build & Verification Complete ==="
ls -la "$ART_DIR"
