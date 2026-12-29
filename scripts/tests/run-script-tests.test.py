#!/usr/bin/env python3
"""Exercise the tooling runner in small repositories with their own manifests."""

from pathlib import Path
import runpy
import shutil
import subprocess
import sys
import tempfile
import unittest


ROOT = Path(__file__).resolve().parents[2]
RUNNER = "scripts/run-script-tests.py"
MANIFEST = "scripts/tests/tooling-tests.txt"


class FixtureTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name).resolve()
        (self.root / "scripts/tests").mkdir(parents=True)
        shutil.copyfile(ROOT / RUNNER, self.root / RUNNER)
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

    def listed(self, output, label):
        return {name for line in output.splitlines() if line.startswith(label) for name in line.removeprefix(label).split(", ")}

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

    def test_a_change_runs_the_tests_that_name_it_and_reports_the_rest(self):
        by_path = self.fixture("by-path", "open('scripts/driver.sh').read()\n")
        by_helper = self.fixture("by-helper", "import helper\n")
        self.write("scripts/tests/helper.py", "SCRIPT = 'scripts/engine.py'\n")
        by_folder = self.fixture("by-folder", "from pathlib import Path\nlist(Path('scripts', 'package').iterdir())\n")
        itself = self.fixture("itself")
        for name in ("scripts/driver.sh", "scripts/engine.py", "scripts/package/part.py", "scripts/unnamed.sh"):
            self.write(name, "before\n")
        tests = [by_path, by_helper, by_folder, itself]
        self.manifest(*(f"python3 {test}" for test in tests))
        self.base()
        for changed, reached in (("scripts/driver.sh", by_path), ("scripts/engine.py", by_helper),
                                 ("scripts/package/part.py", by_folder), ("scripts/package/new.py", by_folder), (itself, itself)):
            with self.subTest(changed=changed):
                self.write(changed, "after = 1\n")
                output = self.run_runner()
                self.assert_ran(output, reached)
                self.assertEqual(set(tests) - {reached}, self.listed(output, "Left to Product CI: "))
                self.git("add", ".")
                self.assert_ran(self.run_runner(), reached)
                self.git("commit", "-qm", "change")
                self.assert_ran(self.run_runner(), reached)
                self.git("update-ref", "refs/remotes/origin/main", "HEAD")

    def test_a_change_that_no_test_names_is_reported(self):
        test = self.fixture("other", "raise SystemExit(1)\n")
        self.manifest(f"python3 {test}")
        self.base()
        self.write("scripts/unnamed.sh", "new\n")
        output = self.run_runner()
        self.assert_ran(output)
        self.assertEqual({"scripts/unnamed.sh"}, self.listed(output, "No script test names: "))

    def test_a_test_without_its_checkout_is_left_to_product_ci_and_fails_there(self):
        test = self.fixture("matching", "import sys\nopen(sys.argv[1]).read()\n")
        self.manifest(f"python3 {test} obj/checkout/matcher.py")
        self.base()
        self.write(test, "import sys\nprint(open(sys.argv[1]).read())\n")
        output = self.run_runner()
        self.assert_ran(output)
        self.assertEqual({test}, self.listed(output, "Left to Product CI: "))
        self.assert_ran(self.run_runner("--all", expected=1), test)
        self.write("obj/checkout/matcher.py", "")
        self.assert_ran(self.run_runner(), test)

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
        controls = runpy.run_path(str(ROOT / RUNNER))
        self.assertTrue(controls["load_tests"](ROOT))


if __name__ == "__main__":
    unittest.main()
