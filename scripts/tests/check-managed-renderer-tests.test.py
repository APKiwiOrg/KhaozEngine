#!/usr/bin/env python3
"""The list must match the tests that name the managed renderer."""
import os
import pathlib
import subprocess
import sys
import tempfile
import unittest

SCRIPT = pathlib.Path(__file__).resolve().parents[1] / "check-managed-renderer-tests.py"
PINNED = "Engine.Tests/Pinned.cs"
BY_VARIABLE = "tools/Engine.Tests/ByVariable.cs"
LISTED = [f"1 reads-managed-objects {PINNED} managed targets", f"1 tests-the-choice {BY_VARIABLE} the variable"]
SOURCES = {
    PINNED: "new Scene3D(device, outputs, renderer: RendererKind.Managed);\n",
    BY_VARIABLE: 'const string name = "KE_RENDERER";\nEnvironment.SetEnvironmentVariable(name, "managed");\n',
    "Engine.Tests/Codec.cs": 'ImageDecodeProcess.Run("managed");\n',
    "Engine/Product.cs": "return RendererKind.Managed;\n",
}


class CheckManagedRendererTests(unittest.TestCase):
    def run_check(self, entries, extra=None, working=None):
        with tempfile.TemporaryDirectory() as folder:
            root = pathlib.Path(folder)
            files = {**SOURCES, **(extra or {}), "scripts/managed-renderer-tests.txt": "\n".join(["# list", *entries]) + "\n"}
            for path, text in files.items():
                (root / path).parent.mkdir(parents=True, exist_ok=True)
                (root / path).write_text(text, encoding="utf-8")
            git = dict(os.environ, GIT_CONFIG_GLOBAL=os.devnull, GIT_CONFIG_SYSTEM=os.devnull)
            subprocess.run(["git", "init", "-q", folder], env=git, check=True)
            subprocess.run(["git", "-C", folder, "add", "."], env=git, check=True)
            for path, text in (working or {}).items():
                (root / path).write_text(text, encoding="utf-8")
            return subprocess.run([sys.executable, "-B", str(SCRIPT), folder], capture_output=True, text=True)

    def assert_refused(self, result, rule, path):
        self.assertEqual(1, result.returncode, result.stdout + result.stderr)
        self.assertIn(f"[{rule}] {path}:", result.stderr)

    def test_a_complete_list_passes_and_totals_each_group(self):
        result = self.run_check(LISTED)

        self.assertEqual(0, result.returncode, result.stderr)
        self.assertIn("reads-managed-objects: 1 files, 1 mentions", result.stdout)
        self.assertIn("total: 2 files, 2 mentions", result.stdout)
        empty = self.run_check([], {path: "" for path in SOURCES})
        self.assertEqual(0, empty.returncode, empty.stderr)
        self.assertIn("total: 0 files, 0 mentions", empty.stdout)

    def test_a_mention_that_is_not_listed_is_refused(self):
        self.assert_refused(self.run_check(LISTED[1:]), "not-listed", PINNED)
        self.assert_refused(self.run_check(LISTED, {PINNED: SOURCES[PINNED] * 2}), "not-listed", PINNED)
        self.assert_refused(self.run_check(LISTED[:1]), "not-listed", BY_VARIABLE)

    def test_only_tracked_working_tree_sources_are_checked(self):
        untracked = "Engine.Tests/Untracked.cs"
        edited = "Engine.Tests/Codec.cs"
        result = self.run_check(LISTED, working={untracked: SOURCES[PINNED]})
        self.assertEqual(0, result.returncode, result.stderr)
        self.assert_refused(self.run_check(LISTED, working={edited: SOURCES[PINNED]}), "not-listed", edited)

    def test_managed_names_in_shared_fixtures_and_across_whitespace_are_refused(self):
        for path, source in (
                (PINNED, "var renderer = RendererKind \n    .Managed;"),
                (PINNED, "[InlineData(RendererArm.Managed)]"),
                ("test-shared/Fixture.cs", SOURCES[PINNED]),
                ("KhaozEngine.Gpu.TestKit/Fixture.cs", SOURCES[PINNED])):
            with self.subTest(path=path):
                self.assert_refused(self.run_check(LISTED[1:], {PINNED: "", path: source}), "not-listed", path)

    def test_a_number_that_is_too_high_is_refused(self):
        self.assert_refused(self.run_check([LISTED[0].replace("1 ", "2 ", 1), LISTED[1]]), "too-high", PINNED)
        gone = "Engine.Tests/Gone.cs"
        self.assert_refused(self.run_check([*LISTED, f"1 paired {gone} a removed file"]), "too-high", gone)

    def test_an_unknown_group_is_refused(self):
        unknown = LISTED[0].replace("reads-managed-objects", "red-on-native")
        self.assert_refused(self.run_check([unknown, LISTED[1]]), "unknown-group", PINNED)

    def test_an_empty_reason_is_refused(self):
        self.assert_refused(self.run_check([f"1 reads-managed-objects {PINNED}   ", LISTED[1]]), "empty-reason", PINNED)


if __name__ == "__main__":
    unittest.main()
