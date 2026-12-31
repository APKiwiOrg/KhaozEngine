"""The complete Metal suites that GitHub Actions ran, as the nightly Mac run and the release check read them."""

import json
import os
import subprocess

GPU = "cross-platform-gpu.yml"
NIGHTLY = "nightly-mac.yml"
SUITE = "macos-26 / metal-native / full suite"
# A landing can run a smaller set under the name of the suite. Only the complete set has the part with all other tests.
REST = "macos-26 / metal-native / rest"
CALLER = {GPU: "", NIGHTLY: "Metal / "}
UNREADABLE = (subprocess.SubprocessError, OSError, ValueError, TypeError, KeyError)


def gh(*args):
    return subprocess.run(["gh", *args], check=True, stdout=subprocess.PIPE, text=True, timeout=60).stdout


def repository():
    return os.environ["GITHUB_REPOSITORY"]


def api(path, *options):
    return json.loads(gh("api", *options, f"repos/{repository()}/{path}"))


def url(run, attempt=None):
    return f"https://github.com/{repository()}/actions/runs/{run}" + (f"/attempts/{attempt}" if attempt else "")


def runs(workflow, query, every=False):
    """The runs of a workflow that match a query, newest first. The newest 100, or every one."""
    path = f"actions/workflows/{workflow}/runs?{query}&per_page=100"
    pages = api(path, "--paginate", "--slurp") if every else [api(path)]
    listed = {run["id"]: run for page in pages for run in page["workflow_runs"]}
    if every and len(listed) != pages[-1]["total_count"]:
        raise ValueError(f"The runs of {workflow} are not all listed")
    for run in listed.values():
        origin = run["path"], run["repository"]["full_name"], run["head_repository"]["full_name"]
        if origin != (f".github/workflows/{workflow}", repository(), repository()):
            raise ValueError(f"GitHub listed run {run['id']} of {origin} for {workflow}")
    return [listed[number] for number in sorted(listed, reverse=True)]


def jobs(run, attempt, may_be_empty=False):
    # A rerun of the failed jobs lists the others again under its own attempt.
    pages = api(f"actions/runs/{run}/attempts/{attempt}/jobs?per_page=100", "--paginate", "--slurp")
    listed = [job for page in pages for job in page["jobs"]]
    if not (listed or may_be_empty) or len({job["id"] for job in listed}) != pages[0]["total_count"]:
        raise ValueError(f"The jobs of {url(run, attempt)} are not all listed")
    return listed


def complete_suite(workflow, listed):
    """The job that answers for the complete Metal suite among the jobs of a run, or None where no such suite ran."""
    return named_suite(listed, CALLER[workflow] + SUITE, CALLER[workflow] + REST)


def named_suite(listed, suite, rest):
    named = {job["name"]: job for job in listed}
    if rest not in named:
        return None
    return named[rest] if passed(named.get(suite)) and not passed(named[rest]) else named.get(suite)


def passed(job):
    return job is not None and job["status"] == "completed" and job["conclusion"] == "success"


def summarize(text):
    print(text)
    if path := os.environ.get("GITHUB_STEP_SUMMARY"):
        with open(path, "a", encoding="utf-8") as stream:
            stream.write(text + "\n")
