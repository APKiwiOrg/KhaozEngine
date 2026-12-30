#!/usr/bin/env python3
"""Decide whether the nightly Mac run has work, and keep its issue in step with the result."""

import argparse
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile

import metal_suite_runs as suites
from metal_suite_runs import NIGHTLY, UNREADABLE, summarize, url

LABEL = "nightly-mac-red"
TITLE = "The nightly Mac run is red"
LISTED = 100


def last_green():
    """The newest nightly run on main that passed. A run that found nothing to do has no suite and does not count."""
    listed = suites.runs(NIGHTLY, "branch=main&status=success")
    for run in listed:
        if run["head_branch"] == "main" and run["conclusion"] == "success" and suites.passed(
                suites.complete_suite(NIGHTLY, suites.jobs(run["id"], run["run_attempt"]))):
            return run
    return None


def due(_args):
    head = os.environ["GITHUB_SHA"]
    try:
        green = last_green()
    except UNREADABLE as error:
        summarize(f"The Mac runs, because the last green nightly run could not be read: {error}")
        needed = True
    else:
        needed = green is None or green["head_sha"] != head
        if green is None:
            summarize("The Mac runs, because no nightly run on main is green yet.")
        elif needed:
            summarize(f"The Mac runs, because main changed since the green nightly run {url(green['id'])}.")
        else:
            summarize(f"Nothing to do. {url(green['id'])} was green at this commit.")
    with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as stream:
        stream.write(f"run={str(needed).lower()}\n")


def later_result(run_id):
    """A later nightly run on main with a result. The rerun of an older one then says nothing about main."""
    listed = suites.runs(NIGHTLY, "branch=main&status=completed")
    for run in listed:
        if run["id"] > run_id and (run["conclusion"] == "failure" or run["conclusion"] == "success" and
                                   suites.complete_suite(NIGHTLY, suites.jobs(run["id"], run["run_attempt"]))):
            return run
    return None


def landings(good, head):
    """The commits of main after the good one with their pull request numbers. Subjects are text from outside."""
    log = subprocess.check_output(["git", "log", "--first-parent", "--format=%H%x09%s", f"{good}..{head}"], text=True)
    rows = [row.partition("\t") for row in log.splitlines()]
    lines = [f"- {commit[:10]} {' '.join(re.findall(r'#[0-9]{1,7}(?![0-9])', subject))}".rstrip()
             for commit, _, subject in rows[:LISTED]]
    if len(rows) > LISTED:
        lines.append(f"- and {len(rows) - LISTED} more")
    return lines


def history(head):
    try:
        green = last_green()
    except UNREADABLE as error:
        return [f"The last green nightly run could not be read: {error}"]
    if green is None:
        return ["No nightly run on main was green before."]
    good = green["head_sha"]
    compare = f"https://github.com/{suites.repository()}/compare/{good}...{head}"
    lines = [f"Commits since the green nightly run {url(green['id'])} at {good[:10]} ([compare]({compare}))", ""]
    try:
        return [*lines, *(landings(good, head) or ["- none"])]
    except subprocess.CalledProcessError as error:
        return [*lines, f"They could not be listed: {error}"]


def red_body(run_id, attempt, head, listed):
    lines = [f"The nightly Mac run {url(run_id, attempt)} at {head[:10]} is red.", "", "Red jobs", ""]
    red = [job for job in listed or () if job["status"] == "completed"
           and job["conclusion"] not in ("success", "skipped", "neutral")]
    lines += [f"- [{job['name']}]({job['html_url']}) {job['conclusion']}" for job in red]
    if listed is None:
        lines.append("- The jobs could not be read.")
    elif suites.complete_suite(NIGHTLY, listed) is None:
        lines.append("- The complete Metal suite did not run.")
    elif not red:
        lines.append("- None is listed, although the run did not pass.")
    return "\n".join([*lines, "", *history(head), "", "The next green nightly run closes this issue. So does a rerun of "
                      "the failed jobs that passes, as long as no later nightly run has a result."]) + "\n"


def open_issues():
    listed = suites.api(f"issues?labels={LABEL}&state=open&per_page=100")
    return sorted(int(issue["number"]) for issue in listed if "pull_request" not in issue)


def report_red(body):
    repository = suites.repository()
    with tempfile.TemporaryDirectory() as folder:
        text = Path(folder) / "body.md"
        text.write_text(body, encoding="utf-8")
        if numbers := open_issues():
            suites.gh("issue", "comment", str(numbers[0]), "--repo", repository, "--body-file", str(text))
            return f"The run is red. Issue #{numbers[0]} has a new comment."
        suites.gh("label", "create", LABEL, "--repo", repository, "--color", "b60205", "--force",
                  "--description", "The nightly Mac run is red. The next green one closes the issue.")
        created = suites.gh("issue", "create", "--repo", repository, "--title", TITLE, "--label", LABEL,
                            "--label", "kind/backlog", "--label", "confidence/lead", "--body-file", str(text))
        return f"The run is red. It opened {created.strip()}."


def report(_args):
    """Returns 1 for a run that is red although each call passed, so that the run itself shows it."""
    run_id, attempt = int(os.environ["GITHUB_RUN_ID"]), int(os.environ["GITHUB_RUN_ATTEMPT"])
    head = os.environ["GITHUB_SHA"]
    calls_passed = os.environ["GREEN"] == "true"
    try:
        listed = suites.jobs(run_id, attempt)
    except UNREADABLE:
        if calls_passed:
            raise
        listed = None
    green = calls_passed and suites.passed(suites.complete_suite(NIGHTLY, listed))
    code = int(calls_passed and not green)
    if later := later_result(run_id):
        summarize(f"The later nightly run {url(later['id'])} has a result, so this one changes no issue.")
        return code
    if not green:
        summarize(report_red(red_body(run_id, attempt, head, listed)))
        return code
    numbers = open_issues()
    for number in numbers:
        suites.gh("issue", "close", str(number), "--repo", suites.repository(), "--reason", "completed", "--comment",
                  f"The nightly Mac run {url(run_id, attempt)} at {head[:10]} is green.")
    summarize("The run is green." + "".join(f" It closed issue #{number}." for number in numbers))
    return 0


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(required=True)
    commands.add_parser("due", help="Write run=false when the last green run tested this commit").set_defaults(run=due)
    commands.add_parser("report", help="Open, extend or close the issue of the nightly run").set_defaults(run=report)
    args = parser.parse_args()
    return args.run(args)


if __name__ == "__main__":
    sys.exit(main())
