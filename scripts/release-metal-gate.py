#!/usr/bin/env python3
"""Refuse a release whose commit has no green complete Metal suite. Away from a v* tag it only reports the state."""

import os
import sys

import metal_suite_runs as suites
from metal_suite_runs import GPU, NIGHTLY, UNREADABLE, summarize, url

EVENTS = {GPU: ("workflow_dispatch",), NIGHTLY: ("schedule", "workflow_dispatch")}


def newest_result(sha):
    """The state of the newest complete Metal suite at a commit, the reason, and the run it belongs to."""
    results, unfinished = [], []
    for workflow, events in EVENTS.items():
        listed = suites.runs(workflow, f"head_sha={sha}", every=True)
        if any(run["head_sha"] != sha for run in listed):
            raise ValueError(f"GitHub listed runs of {workflow} at another commit")
        for run in listed:
            if run["event"] not in events:
                continue
            started = suites.jobs(run["id"], run["run_attempt"], may_be_empty=run["conclusion"] == "cancelled")
            job = suites.complete_suite(workflow, started)
            if job and job["status"] == "completed":
                results.append((job["completed_at"], run["id"], job["conclusion"]))
            elif not started:
                # Cancelled before its first job. Like any other cancelled suite it is red until a later one is green.
                results.append((run["updated_at"], run["id"], run["conclusion"]))
            elif run["status"] != "completed":
                unfinished.append(run)
    # A rerun takes back the result of its run, and another one must not stand in for it.
    waiting = [run for run in unfinished if run["run_attempt"] > 1 or not results]
    if waiting:
        return "unfinished", f"{url(waiting[0]['id'])} has no result yet", waiting[0]["id"]
    if not results:
        return "missing", "none ran", None
    _, run_id, conclusion = max(results)
    return "green" if conclusion == "success" else "red", f"the newest one, {url(run_id)}, ended with {conclusion}", run_id


def next_steps(state, run_id, ref, release):
    """What to do for a green suite, as text and commands. A new dispatch on a ref cancels the one that still runs there."""
    repository = suites.repository()
    name = ref.removeprefix("refs/heads/").removeprefix("refs/tags/")
    start = f"gh workflow run {GPU} --repo {repository} --ref {name} -f legs=metal-native"
    steps = [("Wait for it. If it was cancelled or ends red, start one at this commit" if state == "unfinished" else
              "Start one at this commit", start)]
    if state == "red":
        steps.append(("After a tracked flake, rerun the failed jobs of that run instead",
                      f"gh run rerun {run_id} --repo {repository} --failed"))
    if release:
        steps.append(("When it is green, rerun this run",
                      f"gh run rerun {os.environ['GITHUB_RUN_ID']} --repo {repository} --failed"))
    return "".join(f"\n{text}\n\n    {command}\n" for text, command in steps)


def main():
    sha, ref = os.environ["GITHUB_SHA"], os.environ["GITHUB_REF"]
    # The publish step of ci.yml asks with GitHub's startsWith, which ignores case.
    release = ref.lower().startswith("refs/tags/v")
    try:
        state, reason, run_id = newest_result(sha)
    except UNREADABLE as error:
        state, reason, run_id = "unreadable", f"GitHub gave no usable answer ({error})", None
    if state == "green":
        summarize(f"The complete Metal suite is green at `{sha}`: {reason}.")
        return 0
    effect = "This run publishes nothing." if release else "A v* tag at this commit would publish nothing."
    summarize(f"No green complete Metal suite at `{sha}`: {reason}. {effect}\n{next_steps(state, run_id, ref, release)}")
    return 1 if release else 0


if __name__ == "__main__":
    sys.exit(main())
