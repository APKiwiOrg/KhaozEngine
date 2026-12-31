#!/usr/bin/env python3
"""Exercise the Linux dispatch against local Git and a stand-in for GitHub CLI."""

import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest


SCRIPT = Path(__file__).resolve().parents[2] / "scripts/linux-check.py"
REPO = "fixture/engine"
RUN_URL = f"https://github.com/{REPO}/actions/runs/4"
BRANCH = "feature/check"

FAKE_GH = r"""
import json
import os
from pathlib import Path
import subprocess
import sys

args = sys.argv[1:]
fixture = Path(os.environ["FIXTURE_DIR"])
if args[0] == "api":
    if os.environ.get("FIXTURE_FAIL") == "query":
        sys.exit(8)
    endpoint, paginate, flag, expression = args[1:]
    assert paginate == "--paginate" and flag == "--jq"
    if endpoint == "repos/fixture/engine/actions/runs?status=in_progress&per_page=100":
        pages = [{"workflow_runs": [{"id": 1}]}, {"workflow_runs": [{"id": 2}]}]
    else:
        count = int((fixture / "busy").read_text())
        run = endpoint.split("/")[-2]
        assert endpoint == f"repos/fixture/engine/actions/runs/{run}/jobs?per_page=100"
        assert run in ("1", "2")
        hosted = {"status": "in_progress", "labels": ["ubuntu-24.04"]}
        pages = [{"jobs": [hosted] * (count // 2 if run == "1" else (count + 1) // 2 - 1)}]
        if run == "2":
            pages.append({"jobs": [hosted, {"status": "completed", "labels": ["ubuntu-24.04"]},
                                    {"status": "in_progress", "labels": ["self-hosted", "linux"]}]})
    for page in pages:
        subprocess.run(["jq", "-r", expression], input=json.dumps(page), text=True, check=True)
else:
    assert args[:5] == ["workflow", "run", "linux-check.yml", "--repo", "fixture/engine"]
    flag, branch, *fields = args[5:]
    assert flag == "--ref"
    if os.environ.get("FIXTURE_FAIL") == "dispatch":
        sys.exit(9)
    actual = subprocess.check_output(["git", "ls-remote", "origin", f"refs/heads/{branch}"], text=True)
    assert actual.strip()
    with (fixture / "starts").open("a") as stream:
        stream.write(f"{branch}\n")
    (fixture / "dispatch-fields").write_text(json.dumps(fields))
    print("https://github.com/fixture/engine/actions/runs/4")
"""

FAKE_CLOCK = """
import os
from pathlib import Path
import runpy
import subprocess
import sys

fixture = Path(os.environ["FIXTURE_DIR"])
elapsed = 0

def pause(seconds):
    global elapsed
    elapsed += seconds
    (fixture / "elapsed").write_text(str(elapsed))
    if "FIXTURE_AFTER_PAUSE" in os.environ:
        (fixture / "busy").write_text(os.environ["FIXTURE_AFTER_PAUSE"])
    if "FIXTURE_MOVES" in os.environ:
        subprocess.run(["git", "push", "-q", "origin", os.environ["FIXTURE_MOVES"]], check=True)

raise SystemExit(runpy.run_path(sys.argv[1])["main"](pause=pause, now=lambda: elapsed))
"""


class LinuxCheckTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.fixture = Path(directory.name).resolve()
        self.checkout = self.fixture / "checkout"
        self.remote = self.fixture / "origin.git"
        self.checkout.mkdir()
        fake_gh = self.fixture / "gh"
        fake_gh.write_text(f"#!{sys.executable}\n" + FAKE_GH)
        fake_gh.chmod(0o755)
        (self.fixture / "busy").write_text("39")
        self.env = {key: value for key, value in os.environ.items() if not key.startswith("GIT_")}
        self.env.update(PATH=f"{self.fixture}{os.pathsep}{self.env['PATH']}", FIXTURE_DIR=str(self.fixture),
                        GIT_CONFIG_GLOBAL=os.devnull, GIT_CONFIG_NOSYSTEM="1")
        self.git("init", "-q", "--template=", "--initial-branch=main")
        self.git("init", "-q", "--template=", "--bare", str(self.remote))
        self.git("config", "user.name", "Fixture")
        self.git("config", "user.email", "fixture@example.invalid")
        (self.checkout / "source").write_text("base\n")
        self.git("add", "source")
        self.git("commit", "-qm", "base")
        github = f"https://github.com/{REPO}.git"
        self.git("config", f"url.{self.remote}.insteadOf", github)
        self.git("remote", "add", "origin", github)
        self.git("switch", "-qc", BRANCH)

    def git(self, *args):
        return subprocess.check_output(["git", *args], cwd=self.checkout, env=self.env, text=True).strip()

    def launch(self, *args, clock=False, **settings):
        launcher = ["-c", FAKE_CLOCK] if clock else []
        return subprocess.run([sys.executable, "-B", *launcher, str(SCRIPT), *args], cwd=self.checkout,
                              env={**self.env, **settings}, capture_output=True, text=True)

    def assert_no_start(self, result, *, code=None):
        self.assertNotEqual(0, result.returncode, result.stdout)
        if code is not None:
            self.assertEqual(code, result.returncode, result.stderr)
        self.assertFalse((self.fixture / "starts").exists())

    def assert_dispatched(self, result, *, fields=()):
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertIn(RUN_URL, result.stdout)
        self.assertIn(self.git("rev-parse", "HEAD"), result.stdout)
        self.assertEqual([BRANCH], (self.fixture / "starts").read_text().splitlines())
        self.assertEqual(list(fields), json.loads((self.fixture / "dispatch-fields").read_text()))
        self.assertEqual(self.git("rev-parse", "HEAD"),
                         self.git("--git-dir", str(self.remote), "rev-parse", f"refs/heads/{BRANCH}"))

    def test_pushes_head_and_dispatches_below_the_hosted_job_limit(self):
        self.assert_dispatched(self.launch())

    def test_dispatch_sets_the_requested_check_input(self):
        for arguments, field in ((("--tooling",), "tooling-only=true"),
                                 (("--windows", "native"), "windows=native"),
                                 (("--windows", "managed"), "windows=managed")):
            with self.subTest(arguments=arguments):
                (self.fixture / "starts").unlink(missing_ok=True)
                self.assert_dispatched(self.launch(*arguments), fields=("-f", field))

    def test_waits_until_capacity_is_available(self):
        (self.fixture / "busy").write_text("40")
        self.assert_dispatched(self.launch(clock=True, FIXTURE_AFTER_PAUSE="39"))
        self.assertEqual(60, int((self.fixture / "elapsed").read_text()))

    def test_refuses_a_branch_that_moved_during_the_wait(self):
        (self.fixture / "busy").write_text("40")
        moved = self.git("commit-tree", "HEAD^{tree}", "-p", "HEAD", "-m", "from another chat")
        self.assert_no_start(self.launch(clock=True, FIXTURE_AFTER_PAUSE="39",
                                         FIXTURE_MOVES=f"{moved}:refs/heads/{BRANCH}"))

    def test_gives_up_after_twenty_minutes_at_the_limit(self):
        (self.fixture / "busy").write_text("40")
        self.assert_no_start(self.launch(clock=True), code=75)
        self.assertEqual(20 * 60, int((self.fixture / "elapsed").read_text()))

    def test_arguments_never_start_a_check(self):
        help_text = self.launch("--help")
        self.assertEqual(0, help_text.returncode, help_text.stderr)
        self.assertFalse((self.fixture / "starts").exists())
        self.assert_no_start(self.launch("--list"))
        self.assertEqual("", self.git("ls-remote", "--heads", "origin"))

    def test_refuses_main(self):
        self.git("switch", "--quiet", "main")
        self.assert_no_start(self.launch())
        self.assertEqual("", self.git("ls-remote", "--heads", "origin"))

    def test_refuses_detached_head(self):
        self.git("switch", "--quiet", "--detach", "HEAD")
        self.assert_no_start(self.launch())
        self.assertEqual("", self.git("ls-remote", "--heads", "origin"))

    def test_refuses_local_changes(self):
        (self.checkout / "source").write_text("uncommitted\n")
        self.assert_no_start(self.launch())
        self.assertEqual("", self.git("ls-remote", "--heads", "origin"))

    def test_failed_push_stops_dispatch(self):
        ref = f"refs/heads/{BRANCH}"
        self.git("push", "origin", f"HEAD:{ref}")
        self.git("commit", "--allow-empty", "-qm", "change")
        hooks = self.remote / "hooks"
        hooks.mkdir()
        reject = hooks / "pre-receive"
        reject.write_text("#!/bin/sh\nexit 1\n")
        reject.chmod(0o755)
        self.assert_no_start(self.launch())
        self.assertEqual(self.git("rev-parse", "HEAD^"),
                         self.git("--git-dir", str(self.remote), "rev-parse", ref))

    def test_failed_query_stops_dispatch(self):
        self.assert_no_start(self.launch(FIXTURE_FAIL="query"))

    def test_failed_dispatch_exits_with_failure(self):
        self.assert_no_start(self.launch(FIXTURE_FAIL="dispatch"))


if __name__ == "__main__":
    unittest.main()
