# Copyright (C) 2026 DNT_OF
# SPDX-License-Identifier: Apache-2.0
# Original project: https://github.com/DNTOF/SLDataAPI
"""未来 preview 资产整理脚本：模块 DLL 可从 modules/ 或制品根目录读取。"""

import subprocess
import sys
import tempfile
import unittest
import zipfile
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SCRIPT = REPO / ".github" / "scripts" / "stage_preview_release_assets.py"
MODULE_DLLS = (
    "SLDataAPI.Module.DangerZone.dll",
    "SLDataAPI.Module.Replay.dll",
    "SLDataAPI.Module.Map.dll",
    "SLDataAPI.Module.DisplayKit.dll",
    "SLDataAPI.Module.Reports.dll",
    "SLDataAPI.Module.SlPlayer.dll",
    "SLDataAPI.Module.WebDav.dll",
)


def write_bytes(path: Path, payload: bytes) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(payload)


def stage(installer_dir: Path, setting_dir: Path, dest: Path, modules_dir: Path | None = None) -> subprocess.CompletedProcess:
    cmd = [
        sys.executable,
        str(SCRIPT),
        "--installer-dir",
        str(installer_dir),
        "--setting-dir",
        str(setting_dir),
        "--dest",
        str(dest),
    ]
    if modules_dir is not None:
        cmd.extend(["--modules-dir", str(modules_dir)])
    return subprocess.run(cmd, check=False, capture_output=True, text=True)


class StagePreviewReleaseAssetsTests(unittest.TestCase):
    def _layout(self, root: Path, module_parent: Path) -> tuple[Path, Path]:
        installer_dir = root / "installer-assets"
        setting_dir = root / "setting-assets"
        write_bytes(installer_dir / "SLDataAPI-Setup-Offline", b"linux-installer")
        write_bytes(installer_dir / "SLDataAPI-Setup-Offline.exe", b"windows-installer")
        write_bytes(setting_dir / "Setting", b"setting")
        write_bytes(setting_dir / "Setting.exe", b"setting-exe")
        for index, name in enumerate(MODULE_DLLS):
            write_bytes(module_parent / name, f"module-{index}".encode("ascii"))
        return installer_dir, setting_dir

    def test_reads_modules_from_modules_subdir(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            installer_dir, setting_dir = self._layout(root, root / "installer-assets" / "modules")
            dest = root / "preview"
            result = stage(installer_dir, setting_dir, dest, installer_dir / "modules")
            self.assertEqual(result.returncode, 0, result.stderr)
            self.assertTrue((dest / "SLDataAPI.Modules.zip").is_file())
            with zipfile.ZipFile(dest / "SLDataAPI.Modules.zip") as archive:
                self.assertEqual(sorted(archive.namelist()), sorted(MODULE_DLLS))

    def test_reads_flattened_workflow_artifact_root(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            installer_dir, setting_dir = self._layout(root, root / "installer-assets")
            dest = root / "preview"
            # CI 下载后的 installer-assets 把模块 DLL 放在根目录，没有 modules/。
            result = stage(installer_dir, setting_dir, dest, installer_dir / "modules")
            self.assertEqual(result.returncode, 0, result.stderr)
            for name in MODULE_DLLS:
                self.assertTrue((dest / name).is_file(), name)
            sums = (dest / "SHA256SUMS.txt").read_text(encoding="utf-8")
            self.assertIn("SLDataAPI.Module.DangerZone.dll", sums)
            self.assertIn("SLDataAPI.Modules.zip", sums)

    def test_missing_module_fails_closed(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            installer_dir, setting_dir = self._layout(root, root / "installer-assets")
            (installer_dir / "SLDataAPI.Module.WebDav.dll").unlink()
            dest = root / "preview"
            result = stage(installer_dir, setting_dir, dest, installer_dir)
            self.assertEqual(result.returncode, 2)
            self.assertIn("SLDataAPI.Module.WebDav.dll", result.stderr)
            self.assertFalse(dest.exists())


if __name__ == "__main__":
    unittest.main()
