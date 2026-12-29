"""Exercise the ABI version guard against committed Git trees."""

import os
import re
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path


GUARD = Path(__file__).resolve().with_name("check-native-abi-bump.py")
VERSION = "native/include/khaoz/khaoz_abi_version.h"
CORE = "native/include/khaoz/khaoz_core.h"
QUEUED_HEADER = "native/include/khaoz/khaoz_queued.h"
QUEUED_EXPORTS = "native/exports/queued.txt"
AREAS = "native/areas.txt"


class NativeAbiBumpTests(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory(prefix="ke-native-abi-bump-")
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name)
        self.env = {key: value for key, value in os.environ.items() if not key.startswith("GIT_")}
        self.env.update(
            GIT_CONFIG_GLOBAL=os.devnull,
            GIT_CONFIG_NOSYSTEM="1",
            GIT_AUTHOR_NAME="Fixture",
            GIT_AUTHOR_EMAIL="fixture@example.test",
            GIT_COMMITTER_NAME="Fixture",
            GIT_COMMITTER_EMAIL="fixture@example.test",
        )
        self.git("init", "--quiet", "--initial-branch=main", "--template=")
        self.write_version(27)
        self.write(AREAS, "core core\n")
        self.base = self.commit("base ABI")

    def git(self, *args):
        return subprocess.run(
            ["git", *args], cwd=self.root, env=self.env, capture_output=True, text=True, check=True,
        ).stdout.strip()

    def write(self, path, content):
        target = self.root / path
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_text(content, encoding="utf-8")

    def write_version(self, version):
        self.write(VERSION, f"#define KHAOZ_NATIVE_ABI_VERSION {version}u\n")

    def commit(self, message):
        self.git("add", "--", "native")
        self.git("commit", "--quiet", "-m", message)
        return self.git("rev-parse", "HEAD")

    def run_guard(self, base, *args, cwd=None):
        return subprocess.run(
            [sys.executable, GUARD, "--base", base, *args], cwd=cwd or self.root,
            env=self.env, capture_output=True, text=True, check=False,
        )

    def test_allows_unchanged_native_surface(self):
        self.write("native/managed/KhaozNative.Core.g.cs", "// Regenerated bindings\n")
        self.commit("generated binding update")
        result = self.run_guard(self.base)
        self.assertEqual(result.returncode, 0, result.stderr)

    def test_allows_surface_change_with_a_version_increase_greater_than_one(self):
        self.write(QUEUED_HEADER, "int khaoz_queued(void);\n")
        self.write_version(29)
        bumped = self.commit("increase ABI for multiple queued changes")
        self.write_version(27)
        self.commit("move checkout past the compared head")
        result = self.run_guard(self.base, "--head", bumped)
        self.assertEqual(result.returncode, 0, result.stderr)

    # Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2175
    def test_rejects_the_second_merge_that_picks_the_same_version(self):
        self.git("switch", "--quiet", "-c", "queued")
        self.write(QUEUED_HEADER, "int khaoz_queued(void);\n")
        self.write(QUEUED_EXPORTS, "khaoz_queued\n")
        self.write(AREAS, "core core\nqueued queued\n")
        self.write_version(28)
        self.commit("queued ABI change")

        self.git("switch", "--quiet", "main")
        self.write("native/include/khaoz/khaoz_landed.h", "int khaoz_landed(void);\n")
        self.write_version(28)
        landed = self.commit("first ABI change lands")
        self.git("merge", "--quiet", "--no-ff", "--no-edit", "queued")

        checkout = self.root / "checkout"
        self.git("clone", "--quiet", "--depth=1", self.root.as_uri(), checkout.name)
        self.git("-C", checkout.name, "fetch", "--quiet", "--no-tags", "--depth=1", "origin", landed)
        result = self.run_guard(landed, cwd=checkout)
        self.assertEqual(result.returncode, 1, result.stderr)
        self.assertEqual(len(result.stderr.splitlines()), 1, result.stderr)
        self.assertEqual(re.findall(r"\b28\b", result.stderr), ["28", "28"])
        for path in (QUEUED_HEADER, QUEUED_EXPORTS, AREAS):
            self.assertIn(path, result.stderr)

    def test_reads_the_number_of_an_older_base_from_the_core_header(self):
        self.git("rm", "--quiet", "--", VERSION)
        self.write(CORE, "#define KHAOZ_NATIVE_ABI_VERSION 27u\n")
        old = self.commit("number in the core header")
        self.write(CORE, "typedef int khaoz_status;\n")
        for version, code in ((27, 1), (28, 0)):
            with self.subTest(version=version):
                self.write_version(version)
                self.commit(f"number {version} in its own header")
                result = self.run_guard(old)
                self.assertEqual(result.returncode, code, result.stderr)

    def test_rejects_a_version_decrease_on_its_own(self):
        self.write_version(26)
        self.commit("decrease ABI version")
        result = self.run_guard(self.base)
        self.assertEqual(result.returncode, 1, result.stderr)


if __name__ == "__main__":
    unittest.main()
