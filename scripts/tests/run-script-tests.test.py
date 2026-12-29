#!/usr/bin/env python3
"""Exercise the tooling runner in small repositories with their own manifests."""

import os
from pathlib import Path
import runpy
import shutil
import subprocess
import sys
import tempfile
import unittest


ROOT = Path(__file__).resolve().parents[2]
RUNNER = "scripts/run-script-tests.py"
REACH = "scripts/script_test_reach.py"
MANIFEST = "scripts/tests/tooling-tests.txt"


class FixtureTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name).resolve()
        (self.root / "scripts/tests").mkdir(parents=True)
        for name in (RUNNER, REACH):
            shutil.copyfile(ROOT / name, self.root / name)
        self.git("init", "-q", "--template=")

    def write(self, path, text):
        file = self.root / path
        file.parent.mkdir(parents=True, exist_ok=True)
        file.write_text(text, encoding="utf-8")

    def fixture(self, name, source="pass\n"):
        path = f"scripts/tests/{name}.test.py"
        self.write(path, source)
        return path

    def manifest(self, *commands):
        self.write(MANIFEST, "".join(f"{command}\n" for command in commands))

    def git(self, *args):
        subprocess.run(["git", "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
                        "-c", "commit.gpgsign=false", *args], cwd=self.root, check=True, capture_output=True)

    def base(self):
        self.git("add", ".")
        self.git("commit", "-qm", "fixture")
        self.git("update-ref", "refs/remotes/origin/main", "HEAD")

    def run_runner(self, *args, expected=0):
        result = subprocess.run([sys.executable, "-B", RUNNER, *args], cwd=self.root, text=True,
                                stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
        self.assertEqual(expected, result.returncode, result.stdout)
        return result.stdout

    def assert_ran(self, output, *tests):
        self.assertEqual(set(tests), {line.partition(": exit ")[0] for line in output.splitlines()
                                     if line.startswith("scripts/tests/") and ": exit " in line}, output)

    def test_failure_keeps_the_exit_code_and_only_its_last_40_lines(self):
        failure = self.fixture("failure", "import sys\nprint('discard-me')\n"
                               "for index in range(39): print(index)\n"
                               "sys.stdout.flush()\nprint('planted failure', file=sys.stderr)\nraise SystemExit(7)\n")
        success = self.fixture("success", "print('passing log')\n")
        self.manifest(f"python3 -B {failure}", f"python3 {success}")
        output = self.run_runner("--all", expected=1)
        self.assertIn(f"{failure}: exit 7", output)
        self.assertIn("planted failure", output)
        self.assertNotIn("discard-me", output)
        self.assertNotIn("passing log", output)
        self.assert_ran(output, failure, success)

    def test_empty_manifest_is_refused(self):
        self.manifest()
        self.run_runner("--all", expected=2)

    def test_cut_manifest_is_refused_before_launch(self):
        kept = self.fixture("kept", "from pathlib import Path\nPath('launched').touch()\n")
        self.fixture("dropped")
        self.manifest(f"python3 {kept}")
        self.run_runner("--all", expected=2)
        self.assertFalse((self.root / "launched").exists())

    def test_missing_listed_file_is_refused_before_launch(self):
        kept = self.fixture("kept", "from pathlib import Path\nPath('launched').touch()\n")
        self.manifest(f"python3 {kept}", "python3 scripts/tests/missing.test.py")
        self.run_runner("--all", expected=2)
        self.assertFalse((self.root / "launched").exists())

    def test_reach_follows_python_imports_to_a_staged_dependency(self):
        selected = self.fixture("importing", "import helper\n")
        omitted = self.fixture("other")
        self.write("scripts/tests/helper.py", "from leaf import value\n")
        self.write("scripts/tests/leaf.py", "value = 1\n")
        self.manifest(f"python3 {selected}", f"python3 {omitted}")
        self.base()
        self.write("scripts/tests/leaf.py", "value = 2\n")
        self.git("add", "scripts/tests/leaf.py")
        output = self.run_runner()
        self.assert_ran(output, selected)
        self.assertIn(omitted, next(line for line in output.splitlines() if line.startswith("Omitted: ")))

    def test_reach_follows_named_paths_to_a_committed_dependency(self):
        selected = self.fixture("named", "from pathlib import Path\nPath('scripts/driver.sh').read_text()\n")
        omitted = self.fixture("other")
        self.write("scripts/driver.sh", "cat native/scripts/input.txt\n")
        self.write("native/scripts/input.txt", "before\n")
        self.manifest(f"python3 {selected}", f"python3 {omitted}")
        self.base()
        self.write("native/scripts/input.txt", "after\n")
        self.git("add", "native/scripts/input.txt")
        self.git("commit", "-qm", "change")
        self.assert_ran(self.run_runner("--base", "HEAD^"), selected)

    def test_directory_scan_reaches_a_new_file_in_a_subdirectory(self):
        selected = self.fixture("scanning", "from pathlib import Path\nlist(Path('scripts/data').rglob('*'))\n")
        omitted = self.fixture("other")
        self.write("scripts/data/initial.txt", "start\n")
        self.manifest(f"python3 {selected}", f"python3 {omitted}")
        self.base()
        self.write("scripts/data/new/new.txt", "new\n")
        self.assert_ran(self.run_runner(), selected)

    def test_unclassified_change_runs_everything_even_if_one_test_is_already_reached(self):
        selected = self.fixture("changed")
        omitted = self.fixture("otherwise-omitted")
        self.manifest(f"python3 {selected}", f"python3 {omitted}")
        self.base()
        self.write(selected, "changed = True\n")
        for name in ("scripts/new-tool.sh", "unclassified.data"):
            with self.subTest(name=name):
                self.write(name, "new\n")
                self.assert_ran(self.run_runner(), selected, omitted)
                (self.root / name).unlink()

    def test_unrelated_prose_can_leave_an_empty_selection(self):
        test = self.fixture("unrelated", "raise SystemExit(1)\n")
        self.manifest(f"python3 {test}")
        self.base()
        self.write("docs/new.md", "Prose.\n")
        self.assert_ran(self.run_runner())

    def test_marked_test_waits_for_earlier_tests_and_finishes_before_later_tests(self):
        before = self.fixture("before", "from pathlib import Path\nPath('before').touch()\n")
        alone = self.fixture("alone", "from pathlib import Path\n"
                             "assert Path('before').is_file() and not Path('after').exists()\nPath('alone').touch()\n")
        after = self.fixture("after", "from pathlib import Path\nassert Path('alone').is_file()\nPath('after').touch()\n")
        self.manifest(f"python3 {before}", f"python3 {alone} # serial", f"python3 {after}")
        self.assert_ran(self.run_runner("--all", "--jobs", "3"), before, alone, after)

    def test_environment_prefix_reaches_only_its_command(self):
        first = self.fixture("prefixed", "import os\nassert os.environ.get('SCRIPT_RUNNER_FIXTURE') == 'a b'\n")
        second = self.fixture("plain", "import os\nassert 'SCRIPT_RUNNER_FIXTURE' not in os.environ\n")
        self.manifest(f"SCRIPT_RUNNER_FIXTURE='a b' python3 {first}", f"python3 {second}")
        self.assert_ran(self.run_runner("--all"), first, second)


class Inventory(unittest.TestCase):
    def test_every_repository_script_fixture_is_registered(self):
        sys.path.insert(0, os.fspath(ROOT / "scripts"))
        controls = runpy.run_path(str(ROOT / RUNNER))
        self.assertTrue(controls["load_tests"](ROOT))


if __name__ == "__main__":
    unittest.main()
