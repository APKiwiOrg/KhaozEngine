"""A stand-in for GitHub CLI that answers questions about recorded runs, jobs and issues and records what is written."""

from contextlib import redirect_stdout
import io
import json
import os
from pathlib import Path
import re
import runpy
import subprocess
import sys
import tempfile
from unittest import mock
from urllib.parse import parse_qs

ROOT = Path(__file__).resolve().parents[2]
sys.path[:0] = [str(ROOT / "scripts"), str(ROOT / "scripts/tests")]
import metal_suite_runs as suites
from metal_suite_runs import CALLER, GPU, NIGHTLY, REST, SUITE

REPO = "fixture/engine"
HEAD, OLDER = "a" * 40, "b" * 40
WINDOWS = "nightly-windows.yml"


def run_url(run_id):
    return f"https://github.com/{REPO}/actions/runs/{run_id}"


class GitHub:
    def __init__(self):
        self.runs, self.jobs, self.issues, self.written = [], {}, [], []
        self.broken, self.unlisted, self.unlisted_runs = None, 0, 0
        self.comments, self.remember = {}, False
        self.downloads = {}

    def run(self, run_id, *, workflow=NIGHTLY, sha=HEAD, event="schedule", branch="main", status="completed",
            conclusion="success", attempt=1, repository=REPO, created="2026-12-31T00:00:00Z", updated=None, **jobs):
        self.runs.append({
            "id": run_id, "path": f".github/workflows/{workflow}", "event": event, "head_sha": sha, "head_branch": branch,
            "status": status, "conclusion": conclusion if status == "completed" else None, "run_attempt": attempt,
            "created_at": created, "updated_at": updated or f"2026-12-31T{jobs.get('at') or run_id:02d}:00:00Z",
            "repository": {"full_name": REPO}, "head_repository": {"full_name": repository}})
        self.suite(run_id, workflow=workflow, attempt=attempt, **jobs)

    def suite(self, run_id, *, workflow=NIGHTLY, attempt=1, suite="success", rest="success", at=None, others=(), scope="success"):
        """The jobs of one attempt. A suite of None did not run, and one that is `queued` has no result."""
        rest_job, suite_job = ("Vulkan / windows-latest / vulkan-native / rest",
                               "Vulkan / windows-latest / vulkan-native / full suite") if workflow == WINDOWS else (
                                   CALLER[workflow] + REST, CALLER[workflow] + SUITE)
        named = [("Scope", scope), (rest_job, rest), (suite_job, suite), *others]
        self.jobs[run_id, attempt] = [
            {"id": run_id * 1000 + number, "name": name, "html_url": f"{run_url(run_id)}/job/{number}",
             "status": conclusion if conclusion in ("queued", "in_progress") else "completed",
             "conclusion": None if conclusion in ("queued", "in_progress") else conclusion,
             "completed_at": None if conclusion in ("queued", "in_progress") else f"2026-12-31T{at or run_id:02d}:00:00Z"}
            for number, (name, conclusion) in enumerate(named) if conclusion]

    def __call__(self, *args):
        if self.broken and re.search(self.broken, " ".join(args)):
            raise subprocess.CalledProcessError(1, ["gh", *args])
        if args[0] == "api":
            return json.dumps(self.answer(args[-1].removeprefix(f"repos/{REPO}/"), args[1:-1]))
        if args[:2] == ("run", "download"):
            options = dict(zip(args[3::2], args[4::2]))
            assert options["--repo"] == REPO, args
            assets = self.downloads[int(args[2]), options["--name"]]
            for name, content in assets.items():
                Path(options["--dir"], name).write_text(content, encoding="utf-8")
            return ""
        assert args[0] in ("issue", "label"), args
        assert args[args.index("--repo") + 1] == REPO, args
        if "--body-file" in args:
            args = (*args, "--body", Path(args[args.index("--body-file") + 1]).read_text(encoding="utf-8"))
        self.written.append(args)
        if args[:2] == ("issue", "create"):
            number = 7 + len(self.issues)
            if self.remember:
                labels = [value for flag, value in zip(args, args[1:]) if flag == "--label"]
                self.issues.append({"number": number, "labels": labels, "state": "open", "comments": 0,
                                    "body": args[-1], "user": {"login": "github-actions[bot]"}})
            return f"https://github.com/{REPO}/issues/{number}\n"
        if self.remember and args[:2] == ("issue", "comment"):
            number = int(args[2])
            self.comments.setdefault(number, []).append({"body": args[-1], "user": {"login": "github-actions[bot]"}})
            next(issue for issue in self.issues if issue["number"] == number)["comments"] += 1
        return ""

    def answer(self, path, options):
        path, _, query = path.partition("?")
        if match := re.fullmatch(r"actions/runs/(\d+)", path):
            return next(run for run in self.runs if run["id"] == int(match[1]))
        asked = {name: value for name, (value,) in parse_qs(query).items()}
        assert asked.pop("per_page") == "100", path
        if match := re.fullmatch(r"actions/workflows/([\w.-]+)/runs", path):
            wanted = {"branch": "head_branch", "head_sha": "head_sha", "event": "event"}
            status = asked.pop("status", None)
            created = asked.pop("created", None)
            found = [run for run in self.runs if run["path"].endswith(f"/{match[1]}")
                     and all(run[wanted[name]] == value for name, value in asked.items())
                     and (created is None or in_date_range(run["created_at"], created))
                     and status in (None, run["status"], run["conclusion"])]
            newest = found[::-1]
            pages = [{"total_count": len(found) + self.unlisted_runs, "workflow_runs": newest[at:at + 100]}
                     for at in range(0, len(found) or 1, 100)]
            return pages if options == ("--paginate", "--slurp") else pages[0]
        if match := re.fullmatch(r"actions/runs/(\d+)/attempts/(\d+)/jobs", path):
            assert options == ("--paginate", "--slurp"), options
            jobs = self.jobs[int(match[1]), int(match[2])]
            return [{"total_count": len(jobs) + self.unlisted, "jobs": jobs[at:at + 100]}
                    for at in range(0, len(jobs) or 1, 100)]
        if match := re.fullmatch(r"issues/(\d+)/comments", path):
            return [self.comments.get(int(match[1]), [])]
        assert path == "issues" and options == ("--paginate", "--slurp"), (path, options)
        return [[issue for issue in self.issues if asked["labels"] in issue["labels"]
                 and asked["state"] in ("all", issue.get("state", "open"))]]


def in_date_range(created, date_range):
    if date_range.startswith("<"):
        return created < date_range[1:]
    first, last = date_range.split("..")
    return first <= created <= last


def launch(script, github, *args, folder=None, **settings):
    """Run a script inside this process against the stand-in, and return its exit code, summary and outputs."""
    with tempfile.TemporaryDirectory() as scratch:
        summary, output = Path(scratch, "summary"), Path(scratch, "output")
        env = {"GITHUB_REPOSITORY": REPO, "GITHUB_SHA": HEAD, "GITHUB_REF": "refs/heads/main", "GITHUB_RUN_ID": "50",
               "GITHUB_RUN_ATTEMPT": "1", "GITHUB_STEP_SUMMARY": str(summary), "GITHUB_OUTPUT": str(output), **settings}
        summary.touch()
        output.touch()
        previous = os.getcwd()
        with (mock.patch.dict(os.environ, env), mock.patch.object(suites, "gh", github),
              mock.patch.object(sys, "argv", [script, *args]), redirect_stdout(io.StringIO())):
            os.chdir(folder or previous)
            try:
                code = runpy.run_path(str(ROOT / "scripts" / script))["main"]()
            finally:
                os.chdir(previous)
        return code or 0, summary.read_text(encoding="utf-8"), output.read_text(encoding="utf-8")


def launch_process(folder, script, answer, *args, **settings):
    """Run a script as a workflow does, with a gh on the path that gives one answer to everything."""
    gh = Path(folder, "bin/gh")
    gh.parent.mkdir()
    gh.write_text("#!/bin/sh\nprintf '%s' \"$GH_ANSWER\"\n", encoding="utf-8")
    gh.chmod(0o755)
    files = {name: str(Path(folder, name)) for name in ("GITHUB_STEP_SUMMARY", "GITHUB_OUTPUT")}
    env = {**os.environ, **files, "PATH": f"{gh.parent}{os.pathsep}{os.environ['PATH']}", "GH_ANSWER": answer,
           "GITHUB_REPOSITORY": REPO, "GITHUB_SHA": HEAD, "GITHUB_RUN_ID": "50", **settings}
    return subprocess.run([sys.executable, "-B", script, *args], cwd=folder, env=env, capture_output=True, text=True)
