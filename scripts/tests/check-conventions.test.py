#!/usr/bin/env python3
"""The one script of the convention checks names every red check, and Product CI runs nothing beside it."""

from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "scripts"))
from check_conventions import CHECKS

SCRIPTS = {name: word for name, command in CHECKS.items() for word in command if word.startswith("scripts/")}
BASELINES = {name: command[-1] for name, command in CHECKS.items() if name not in SCRIPTS}
STEP = "      - name: 'Test: conventions'\n"


class Conventions(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory(prefix="conventions-")
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
        (self.root / "scripts").mkdir()
        shutil.copy2(ROOT / "scripts/check_conventions.py", self.root / "scripts")
        for file in (*SCRIPTS.values(), *BASELINES.values()):
            (self.root / file).write_text("")

    def reds(self):
        """The exit code, and the checks that the last line names."""
        run = subprocess.run([sys.executable, "-B", "scripts/check_conventions.py"], cwd=self.root, capture_output=True, text=True)
        names = run.stdout.splitlines()[-1].partition(": ")[2]
        return run.returncode, set(filter(None, names.split(", "))), run.stdout

    def test_every_red_check_is_named_with_what_it_said(self):
        self.assertEqual(self.reds()[:2], (0, set()))
        for name, script in SCRIPTS.items():
            say = "import sys\nsys.exit('finding of {}')\n" if script.endswith(".py") else "echo 'finding of {}'\nexit 1\n"
            (self.root / script).write_text(say.format(name))
        code, red, output = self.reds()
        self.assertEqual((code, red), (1, set(SCRIPTS)))
        for name in SCRIPTS:
            self.assertIn(f"finding of {name}", output)

    def test_one_red_check_or_a_lost_baseline_is_enough(self):
        self.assertEqual(len(BASELINES), 2)
        for name, file in {**BASELINES, "vulkan skips": SCRIPTS["vulkan skips"]}.items():
            with self.subTest(name):
                (self.root / file).unlink()
                self.assertEqual(self.reds()[:2], (1, {name}))
                (self.root / file).write_text("")

    def test_product_ci_runs_the_script_and_nothing_else(self):
        workflow = (ROOT / ".github/workflows/product-ci.yml").read_text()
        step = workflow.partition(STEP)[2].split("\n      - ", 1)[0]
        run = step.partition("run: ")[2].splitlines()
        self.assertEqual([line.strip() for line in run if line.strip()], ["python3 -B scripts/check_conventions.py"])


if __name__ == "__main__":
    unittest.main()
