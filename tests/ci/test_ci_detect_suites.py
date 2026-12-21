# Copyright (C) 2026 DNT_OF
# SPDX-License-Identifier: Apache-2.0
# Original project: https://github.com/DNTOF/SLDataAPI
"""CI 测试范围判定脚本的单元测试：python3 -m unittest discover -s tests/ci -v"""

import importlib.util
import json
import os
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SCRIPT = REPO / ".github" / "scripts" / "ci_detect_suites.py"

_spec = importlib.util.spec_from_file_location("ci_detect_suites", SCRIPT)
detect = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(detect)

ALL = sorted(detect.discover_suites(REPO))


def run(changed, event="pull_request", ref="refs/pull/1/merge"):
    return detect.decide(event, ref, changed, REPO)


class DiscoveryTests(unittest.TestCase):
    def test_discovers_every_test_project(self):
        on_disk = sorted(p.name.split(".")[1] for p in REPO.glob("tests/SLDataAPI.*.Tests") if p.is_dir())
        self.assertEqual(on_disk, ALL)
        for suite in ("Auth", "Features", "Update", "WebDav", "Tls", "Integrations"):
            self.assertIn(suite, ALL)

    def test_linked_sources_resolve_to_repo_paths(self):
        suites = detect.discover_suites(REPO)
        self.assertIn("modules/SLDataAPI.Module.WebDav/WebDavUploader.cs", suites["WebDav"])
        self.assertIn("Services/TlsCertificateService.cs", suites["Tls"])
        self.assertIn("Integrations/PluginEndpointRegistry.cs", suites["Integrations"])
        self.assertIn("Integrations/RecordingUsageBridge.cs", suites["Integrations"])
        for linked in suites.values():
            for path in linked:
                self.assertTrue((REPO / path).is_file(), path)


class DocsOnlyTests(unittest.TestCase):
    def test_docs_only_skips_all_tests(self):
        r = run(["README.md", "docs/terminal-websocket.md", "CHANGELOG.md", "LICENSE", "NOTICE", "SECURITY.md"])
        self.assertEqual([], r["suites"])
        self.assertFalse(r["run_tests"])

    def test_nested_markdown_counts_as_docs(self):
        r = run(["tests/SLDataAPI.WebDav.Tests/README.md", "docs/img/deep/diagram.md"])
        self.assertFalse(r["run_tests"])

    def test_docs_plus_code_is_not_docs_only(self):
        r = run(["README.md", "modules/SLDataAPI.Module.WebDav/WebDavUploader.cs"])
        self.assertEqual(["WebDav"], r["suites"])
        self.assertTrue(r["run_tests"])


class ModuleScopedTests(unittest.TestCase):
    def test_webdav_tests_only(self):
        self.assertEqual(["WebDav"], run(["tests/SLDataAPI.WebDav.Tests/WebDavUploaderTests.cs"])["suites"])

    def test_webdav_source_only(self):
        self.assertEqual(["WebDav"], run(["modules/SLDataAPI.Module.WebDav/WebDavUploader.cs"])["suites"])

    def test_update_only(self):
        r = run(["tests/SLDataAPI.Update.Tests/UpdateCheckLogicTests.cs"])
        self.assertEqual(["Update"], r["suites"])

    def test_auth_only(self):
        self.assertEqual(["Auth"], run(["tests/SLDataAPI.Auth.Tests/Endpoint26xBoundaryTests.cs"])["suites"])

    def test_new_tls_suite_only(self):
        self.assertEqual(["Tls"], run(["Services/TlsCertificateService.cs"])["suites"])

    def test_new_integrations_suite_only(self):
        self.assertEqual(["Integrations"], run(["Integrations/PluginEndpointRegistry.cs"])["suites"])
        self.assertEqual(["Integrations"], run(["Integrations/RecordingUsageBridge.cs"])["suites"])
        self.assertEqual(["Integrations"], run(["examples/AdaptedPluginSample/Plugin.cs"])["suites"])

    def test_source_linked_by_several_suites_runs_each_of_them(self):
        self.assertEqual(["Auth", "Tls"], run(["Services/TlsPolicy.cs"])["suites"])
        self.assertEqual(["Auth", "Features", "Integrations", "Tls"], run(["Services/PathPermissionHardener.cs"])["suites"])

    def test_split_module_sources_map_to_expected_suites(self):
        self.assertEqual(["Features"], run(["Hosting/SLDataApiModuleHost.cs"])["suites"])
        self.assertEqual(["Features"], run(["modules/SLDataAPI.Module.DangerZone/PluginInspector.cs"])["suites"])
        self.assertEqual(["Features"], run(["modules/SLDataAPI.Module.Replay/ReplayCatalog.cs"])["suites"])
        self.assertEqual(["Features"], run(["modules/SLDataAPI.Module.Reports/ReportStorage.cs"])["suites"])
        self.assertEqual(["WebDav"], run(["modules/SLDataAPI.Module.WebDav/WebDavUploader.cs"])["suites"])

    def test_ci_self_test_only_runs_no_suites(self):
        r = run(["tests/ci/test_ci_detect_suites.py"])
        self.assertFalse(r["run_tests"])


class FullRunTests(unittest.TestCase):
    def assertFull(self, r):
        self.assertEqual(ALL, r["suites"])
        self.assertTrue(r["run_tests"])

    def test_workflow_change_runs_everything(self):
        self.assertFull(run([".github/workflows/functional-tests.yml"]))

    def test_detect_script_change_runs_everything(self):
        self.assertFull(run([".github/scripts/ci_detect_suites.py"]))

    def test_main_csproj_runs_everything(self):
        self.assertFull(run(["SLDataAPI.csproj", "README.md"]))

    def test_module_csproj_runs_everything(self):
        r = run(["modules/SLDataAPI.Module.DangerZone/SLDataAPI.Module.DangerZone.csproj"])
        self.assertFull(r)
        self.assertIn("CI / 构建入口", r["reason"])

    def test_shared_core_runs_everything(self):
        self.assertFull(run(["Config.cs"]))
        self.assertFull(run(["Services/Localization.cs"]))
        self.assertFull(run(["Log.cs"]))

    def test_unlinked_game_side_source_runs_everything(self):
        self.assertFull(run(["Control/ControlController.cs"]))
        self.assertFull(run(["modules/SLDataAPI.Module.Replay/ReplayRecorder.cs", "modules/SLDataAPI.Module.WebDav/WebDavUploader.cs"]))

    def test_unknown_suite_dir_runs_everything(self):
        self.assertFull(run(["tests/SLDataAPI.Ghost.Tests/X.cs"]))

    def test_tag_push_runs_everything_even_for_docs(self):
        self.assertFull(run(["README.md"], event="push", ref="refs/tags/v2.6.5_Name"))

    def test_workflow_dispatch_runs_everything(self):
        self.assertFull(run(["README.md"], event="workflow_dispatch", ref="refs/heads/main"))

    def test_missing_base_runs_everything(self):
        self.assertFull(run(None, event="push", ref="refs/heads/feature"))

    def test_empty_diff_runs_everything(self):
        self.assertFull(run([], event="push", ref="refs/heads/feature"))


class GitDiffTests(unittest.TestCase):
    def test_zero_or_unknown_base_means_no_baseline(self):
        self.assertIsNone(detect.git_changed_files(detect.ZERO_SHA, "HEAD", REPO))
        self.assertIsNone(detect.git_changed_files("", "HEAD", REPO))
        self.assertIsNone(detect.git_changed_files("1234567890abcdef1234567890abcdef12345678", "HEAD", REPO))

    def test_real_git_diff_between_two_commits(self):
        with tempfile.TemporaryDirectory() as tmp:
            repo = Path(tmp)
            def git(*a):
                return subprocess.run(["git", *a], cwd=repo, check=True, capture_output=True, text=True).stdout.strip()
            git("init", "-q")
            git("config", "user.email", "ci@example.invalid")
            git("config", "user.name", "ci")
            (repo / "README.md").write_text("a", encoding="utf-8")
            git("add", "-A"); git("commit", "-qm", "base")
            base = git("rev-parse", "HEAD")
            (repo / "docs").mkdir()
            (repo / "docs" / "x.md").write_text("b", encoding="utf-8")
            (repo / "Services").mkdir()
            (repo / "Services" / "A.cs").write_text("c", encoding="utf-8")
            git("add", "-A"); git("commit", "-qm", "head")
            head = git("rev-parse", "HEAD")
            self.assertEqual(["Services/A.cs", "docs/x.md"], sorted(detect.git_changed_files(base, head, repo)))


class CliTests(unittest.TestCase):
    def test_cli_writes_github_output(self):
        with tempfile.TemporaryDirectory() as tmp:
            changed = Path(tmp) / "changed.txt"
            changed.write_text("tests/SLDataAPI.WebDav.Tests/WebDavUploaderTests.cs\n", encoding="utf-8")
            out = Path(tmp) / "out.txt"
            env = {k: v for k, v in os.environ.items() if k not in ("GITHUB_OUTPUT", "GITHUB_STEP_SUMMARY")}
            env["GITHUB_OUTPUT"] = str(out)
            subprocess.run([sys.executable, str(SCRIPT), "--event", "pull_request", "--ref", "refs/pull/9/merge",
                            "--changed-files", str(changed), "--repo", str(REPO)], check=True, env=env,
                           capture_output=True, text=True)
            kv = dict(line.split("=", 1) for line in out.read_text(encoding="utf-8").splitlines())
            self.assertEqual(["WebDav"], json.loads(kv["suites"]))
            self.assertEqual("true", kv["run_tests"])


if __name__ == "__main__":
    unittest.main()
