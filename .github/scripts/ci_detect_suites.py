#!/usr/bin/env python3
# Copyright (C) 2026 DNT_OF
# SPDX-License-Identifier: Apache-2.0
# Original project: https://github.com/DNTOF/SLDataAPI
"""
按改动路径决定本次 CI 要跑哪些测试套件（纯 git diff + 标准库，不依赖第三方 action）。

规则（从上到下，命中即返回）：
  1. tag 推送、手动触发、拿不到比较基线（新分支 / 强推 / 基线提交不可达）、diff 为空 → 全部套件
  2. 改动了 CI 本身或构建入口（.github/workflows、.github/scripts、SLDataAPI.csproj、Directory.Build.* 等）→ 全部套件
  3. 改动了共享核心源文件（Config.cs、Log.cs、Services/Localization.cs）→ 全部套件
  4. 只改了文档 / 元数据（*.md、docs/**、LICENSE*、NOTICE* 等）→ 不跑单元测试，只跑“版本与文档”
  5. 其余逐个文件归类：
       tests/SLDataAPI.<Suite>.Tests/** → 该套件
       被某个测试工程 <Compile Include> 链接的源文件 → 链接它的所有套件
       examples/** → Integrations（适配插件示例）
       tests/ci/**（本脚本自己的测试，在 detect 作业里已经跑过）→ 不额外触发套件
       任何无法归类的文件（未被任何测试链接的游戏侧源文件、新目录等）→ 保守起见全部套件

套件列表从 tests/SLDataAPI.*.Tests/*.csproj 自动发现，新增测试工程无需改工作流即可进入矩阵。

输出（写入 $GITHUB_OUTPUT，同时打印到标准输出）：
  suites=<JSON 数组>   run_tests=true|false   reason=<一行说明>
"""

from __future__ import annotations

import argparse
import fnmatch
import json
import os
import re
import subprocess
import sys
from pathlib import Path, PurePosixPath

ZERO_SHA = "0" * 40

DOC_PATTERNS = (
    "*.md",
    "docs/*",
    "LICENSE",
    "LICENSE*",
    "NOTICE",
    "NOTICE*",
    ".gitignore",
    ".github/ISSUE_TEMPLATE/*",
    ".github/*.md",
)

FORCE_ALL_PATTERNS = (
    ".github/workflows/*",
    ".github/scripts/*",
    ".github/actions/*",
    "SLDataAPI.csproj",
    "modules/*/*.csproj",
    "modules/*.props",
    "modules/*.targets",
    "*.sln",
    "Directory.Build.*",
    "Directory.Packages.props",
    "global.json",
    "NuGet.config",
    "nuget.config",
    ".gitattributes",
    ".editorconfig",
    "tests/*.props",
    "tests/*.targets",
)

SHARED_CORE = frozenset({
    "Config.cs",
    "Log.cs",
    "Services/Localization.cs",
})

SELF_TEST_PATTERNS = ("tests/ci/*",)

EXAMPLES_SUITE = "Integrations"

_COMPILE_RE = re.compile(r'<Compile\s+Include="([^"]+)"', re.IGNORECASE)
_SUITE_DIR_RE = re.compile(r"^tests/SLDataAPI\.([A-Za-z0-9_]+)\.Tests/")


def _match(path: str, patterns) -> bool:
    # fnmatch 的 * 会跨越 /，因此 "docs/*" 覆盖 docs/** 全部层级；"*.md" 覆盖任意目录下的 md
    return any(fnmatch.fnmatchcase(path, p) for p in patterns)


def discover_suites(repo: Path) -> dict[str, set[str]]:
    """返回 {套件名: 该套件测试工程链接的仓库源文件（仓库相对 posix 路径）}。"""
    suites: dict[str, set[str]] = {}
    for csproj in sorted(repo.glob("tests/SLDataAPI.*.Tests/SLDataAPI.*.Tests.csproj")):
        m = re.fullmatch(r"SLDataAPI\.([A-Za-z0-9_]+)\.Tests", csproj.parent.name)
        if not m:
            continue
        linked: set[str] = set()
        for inc in _COMPILE_RE.findall(csproj.read_text(encoding="utf-8")):
            target = (csproj.parent / inc.replace("\\", "/")).resolve()
            try:
                rel = target.relative_to(repo.resolve())
            except ValueError:
                continue
            linked.add(PurePosixPath(*rel.parts).as_posix())
        suites[m.group(1)] = linked
    return suites


def decide(event: str, ref: str, changed: list[str] | None, repo: Path) -> dict:
    suites = discover_suites(repo)
    all_suites = sorted(suites)

    def full(reason: str) -> dict:
        return {"suites": all_suites, "run_tests": bool(all_suites), "reason": reason}

    if ref.startswith("refs/tags/"):
        return full("tag 推送：发布前跑全部套件")
    if event == "workflow_dispatch":
        return full("手动触发：跑全部套件")
    if changed is None:
        return full("拿不到比较基线（新分支 / 强推 / 基线不可达）：跑全部套件")
    files = [f.strip().replace("\\", "/") for f in changed if f.strip()]
    if not files:
        return full("diff 为空：保守起见跑全部套件")

    forced = [f for f in files if _match(f, FORCE_ALL_PATTERNS)]
    if forced:
        return full("改动了 CI / 构建入口（" + ", ".join(forced[:3]) + "）：跑全部套件")
    core = [f for f in files if f in SHARED_CORE]
    if core:
        return full("改动了共享核心源文件（" + ", ".join(core) + "）：跑全部套件")

    code_files = [f for f in files if not _match(f, DOC_PATTERNS)]
    if not code_files:
        return {"suites": [], "run_tests": False, "reason": "仅文档 / 元数据改动：跳过构建与单元测试，只跑版本与文档检查"}

    selected: set[str] = set()
    unmapped: list[str] = []
    for f in code_files:
        m = _SUITE_DIR_RE.match(f)
        if m:
            if m.group(1) in suites:
                selected.add(m.group(1))
            else:
                unmapped.append(f)
            continue
        if _match(f, SELF_TEST_PATTERNS):
            continue
        if f.startswith("examples/"):
            if EXAMPLES_SUITE in suites:
                selected.add(EXAMPLES_SUITE)
                continue
            unmapped.append(f)
            continue
        owners = sorted(name for name, linked in suites.items() if f in linked)
        if owners:
            selected.update(owners)
        else:
            unmapped.append(f)

    if unmapped:
        return full("存在无法归类到单个套件的改动（" + ", ".join(unmapped[:3]) + "）：跑全部套件")
    if not selected:
        return {"suites": [], "run_tests": False, "reason": "只改动了 CI 脚本自测：detect 作业已覆盖，跳过套件"}
    ordered = sorted(selected)
    return {"suites": ordered, "run_tests": True, "reason": "按模块只跑受影响的套件：" + ", ".join(ordered)}


def git_changed_files(base: str, head: str, repo: Path) -> list[str] | None:
    if not base or not head or base == ZERO_SHA:
        return None
    for sha in (base, head):
        probe = subprocess.run(["git", "cat-file", "-e", sha + "^{commit}"], cwd=repo,
                               capture_output=True, text=True)
        if probe.returncode != 0:
            return None
    out = subprocess.run(["git", "diff", "--name-only", "--no-renames", base, head], cwd=repo,
                         capture_output=True, text=True)
    if out.returncode != 0:
        return None
    return [line for line in out.stdout.splitlines() if line.strip()]


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[1])
    ap.add_argument("--event", default=os.environ.get("EVENT_NAME", ""))
    ap.add_argument("--ref", default=os.environ.get("REF", ""))
    ap.add_argument("--base", default="")
    ap.add_argument("--head", default="")
    ap.add_argument("--changed-files", help="改动文件清单（每行一个路径）；提供时不调用 git diff，供本地演练")
    ap.add_argument("--repo", default=".")
    args = ap.parse_args(argv)

    repo = Path(args.repo).resolve()
    if args.changed_files:
        changed: list[str] | None = Path(args.changed_files).read_text(encoding="utf-8").splitlines()
    else:
        changed = git_changed_files(args.base, args.head, repo)

    result = decide(args.event, args.ref, changed, repo)
    lines = [
        "suites=" + json.dumps(result["suites"]),
        "run_tests=" + ("true" if result["run_tests"] else "false"),
        "reason=" + result["reason"],
    ]
    print("\n".join(lines))
    if changed is not None:
        print("changed_files=" + str(len(changed)))
        for f in changed[:50]:
            print("  " + f)
    gh_out = os.environ.get("GITHUB_OUTPUT")
    if gh_out:
        with open(gh_out, "a", encoding="utf-8") as fh:
            fh.write("\n".join(lines) + "\n")
    summary = os.environ.get("GITHUB_STEP_SUMMARY")
    if summary:
        with open(summary, "a", encoding="utf-8") as fh:
            fh.write("### 测试范围\n\n")
            fh.write(f"- 套件: {', '.join(result['suites']) or '（无）'}\n")
            fh.write(f"- 原因: {result['reason']}\n")
    return 0


if __name__ == "__main__":
    sys.exit(main())
