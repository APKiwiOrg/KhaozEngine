#!/usr/bin/env python3
"""Exercise pack with exactly one runtime asset missing."""

import subprocess
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]


class PackRejectsMissingRid(unittest.TestCase):
    def test_three_runtime_assets_are_refused(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            stage = root / "lib"
            feed = root / "feed"
            for asset in ("osx-arm64/libkhaoz_native.dylib", "win-x64/khaoz_native.dll",
                          "linux-x64/libkhaoz_native.so"):
                file = stage / asset
                file.parent.mkdir(parents=True)
                file.touch()
            result = subprocess.run(
                ["dotnet", "pack", "native/KhaozEngine.Native.csproj", "-c", "Release",
                 f"-p:KhaozNativeStage={stage}", "-p:Version=0.0.0-joltspike.local", "-o", str(feed)],
                cwd=ROOT, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, check=False,
            )
            self.assertNotEqual(result.returncode, 0, result.stdout)
            self.assertIn("error KENATIVE001:", result.stdout)
            self.assertFalse(list(feed.glob("*.nupkg")))


if __name__ == "__main__":
    unittest.main()
