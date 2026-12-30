"""Ask Product CI once for the include check that a build with precompiled headers cannot make."""

from dataclasses import dataclass
import json
import re
import subprocess

REPOSITORY = "repos/APKiwiOrg/KhaozEngine"
WORKFLOW = "product-ci.yml"
GREEN, RED, OPEN = "green", "red", "open"
# The step that compiles. A job that takes a finished library over from another run leaves it out.
COMPILES = "Build and test "
CHECKOUT = re.compile(r"\[command\]\S*/git log -1 --format=%H\r?\n\S+ ([0-9a-f]{40})\b")
SECONDS = 30


class Unreadable(Exception):
    """GitHub gave no answer that decides anything."""


@dataclass(frozen=True)
class Answer:
    state: str
    text: str
    address: str = ""


def job_name(rid):
    """The job of Product CI that compiles the native sources for a host without the precompiled headers."""
    return f"Build: native-{rid}"


def ask(rid, commit, native):
    """What the job says of exactly this commit, whose native tree is given. Only a finished pass is green."""
    try:
        return _newest(job_name(rid), commit, native)
    except Unreadable as error:
        return Answer(OPEN, f"GitHub could not be read, {error}")
    except (ValueError, KeyError, TypeError) as error:
        return Answer(OPEN, f"GitHub could not be read, its answer has another shape: {error!r}")


def _newest(name, commit, native):
    """The answer of the newest run whose job says anything. One left out, cancelled or without a compile says nothing."""
    runs = [run for run in _pages(f"actions/workflows/{WORKFLOW}/runs?head_sha={commit}&per_page=100", "workflow_runs")
            if run["head_sha"] == commit]
    if not runs:
        return Answer(OPEN, f"Product CI has no run of {commit[:12]} yet")
    runs.sort(key=lambda run: (run["created_at"], run["id"]), reverse=True)
    silent = None
    for run in runs:
        jobs = _pages(f"actions/runs/{run['id']}/attempts/{run['run_attempt']}/jobs?per_page=100", "jobs")
        # GitHub adds the raw matrix expression to the name of a job that it skipped.
        job = next((job for job in jobs if job["name"].partition("${{")[0] == name), None)
        if job is None and run["status"] != "completed":
            return Answer(OPEN, f"{name} has not started for {commit[:12]}", run["html_url"])
        if job is None or job["conclusion"] == "skipped":
            continue
        if reason := _silence(job):
            silent = silent or Answer(OPEN, f"{name} {reason} for {commit[:12]}", job["html_url"])
        else:
            return _judge(name, job, commit, native)
    return silent or Answer(OPEN, f"Product CI left {name} out of its run of {commit[:12]}", runs[0]["html_url"])


def _silence(job):
    """Why a finished job says nothing about the code, or None."""
    if job["conclusion"] == "cancelled":
        return "was cancelled"
    if job["conclusion"] == "success" and not any(
            step["name"].startswith(COMPILES) and step["conclusion"] == "success" for step in job["steps"]):
        return "compiled nothing"
    return None


def _judge(name, job, commit, native):
    address, result = job["html_url"], job["conclusion"]
    if job["status"] != "completed":
        return Answer(OPEN, f"{name} is not finished for {commit[:12]}", address)
    if result == "failure":
        return Answer(RED, f"{name} failed for {commit[:12]}, and it compiles without the precompiled headers", address)
    if result != "success":
        return Answer(OPEN, f"{name} ended as {result} for {commit[:12]}", address)
    return Answer(GREEN, f"{name} passed for {commit[:12]}. It compiled {_compiled(job, commit, native)}", address)


def _compiled(job, commit, native):
    """What the job checked out. For a pull request that is GitHub's merge with main, whose native sources can differ."""
    checkout = CHECKOUT.search(_github(f"actions/jobs/{job['id']}/logs", "--allow-escape-sequences"))
    if checkout is None:
        raise Unreadable("the log of the job names no checkout")
    if checkout[1] == commit:
        return "that commit"
    entries = json.loads(_github(f"git/trees/{checkout[1]}"))["tree"]
    same = native in [entry["sha"] for entry in entries if entry["path"] == "native"]
    return f"GitHub's merge of that commit into main, {checkout[1][:12]}, {'with the same' if same else 'which has another'} native/"


def _pages(path, key):
    return [entry for page in json.loads(_github(path, "--paginate", "--slurp")) for entry in page[key]]


def _github(path, *options):
    try:
        result = subprocess.run(["gh", "api", *options, f"{REPOSITORY}/{path}"], capture_output=True, text=True, timeout=SECONDS)
    except (OSError, subprocess.TimeoutExpired) as error:
        raise Unreadable(str(error)) from None
    if result.returncode != 0:
        raise Unreadable(" ".join(result.stderr.split()) or f"gh exited with {result.returncode}")
    return result.stdout
