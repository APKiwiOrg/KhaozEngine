#!/usr/bin/env python3
"""Decide whether either nightly suite has work and keep its issue in step with the result."""

import argparse
from dataclasses import dataclass
from datetime import datetime, time, timedelta, timezone
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile

import metal_suite_runs as suites
from metal_suite_runs import UNREADABLE, summarize, url

LISTED = 100
CUTOFF = time(12)
STRICT_HEADER = "Strict header"
READ_ERRORS = (*UNREADABLE, IndexError)


@dataclass(frozen=True)
class Platform:
    name: str
    workflow: str
    label: str
    suite: str
    job_prefix: str
    start: time

    @property
    def title(self):
        return f"The nightly {self.name} run is red"

    def complete_suite(self, jobs):
        return suites.named_suite(jobs, self.job_prefix + "full suite", self.job_prefix + "rest")


PLATFORMS = {
    "mac": Platform("Mac", suites.NIGHTLY, "nightly-mac-red", "Metal", "Metal / macos-26 / metal-native / ", time(21, 10)),
    "windows": Platform("Windows", "nightly-windows.yml", "nightly-windows-red", "Windows Vulkan",
                        "Vulkan / windows-latest / vulkan-native / ", time(21, 25)),
}


def timestamp(value):
    return value.isoformat().replace("+00:00", "Z")


def last_green(platform, *, before=None, run_id=None):
    query = "branch=main&status=success"
    if before is not None:
        query += f"&created=<{timestamp(before)}"
    for run in suites.runs(platform.workflow, query):
        if run["head_branch"] != "main" or run["conclusion"] != "success":
            continue
        if before is not None and run["updated_at"] > timestamp(before):
            continue
        if run_id is not None and run["id"] >= run_id:
            continue
        if suites.passed(platform.complete_suite(suites.jobs(run["id"], run["run_attempt"]))):
            return run
    return None


def due(platform):
    head = os.environ["GITHUB_SHA"]
    try:
        green = last_green(platform)
    except READ_ERRORS as error:
        summarize(f"{platform.name} runs, because the last green nightly run could not be read: {error}")
        needed = True
    else:
        needed = green is None or green["head_sha"] != head
        if green is None:
            summarize(f"{platform.name} runs, because no nightly run on main is green yet.")
        elif needed:
            summarize(f"{platform.name} runs, because main changed since the green nightly run {url(green['id'])}.")
        else:
            summarize(f"Nothing to do. {url(green['id'])} was green at this commit.")
    with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as stream:
        stream.write(f"run={str(needed).lower()}\n")


def later_result(platform, run_id):
    for run in suites.runs(platform.workflow, "branch=main&status=completed"):
        if run["id"] <= run_id:
            continue
        if run["conclusion"] in ("failure", "cancelled") or run["conclusion"] == "success" and (
                platform.complete_suite(suites.jobs(run["id"], run["run_attempt"]))):
            return run
    return None


def landings(good, head):
    """The commits of main after the good one with their pull request numbers."""
    log = subprocess.check_output(["git", "log", "--first-parent", "--format=%H%x09%s", f"{good}..{head}"], text=True)
    rows = [row.partition("\t") for row in log.splitlines()]
    lines = [f"- {commit[:10]} {' '.join(re.findall(r'#[0-9]{1,7}(?![0-9])', subject))}".rstrip()
             for commit, _, subject in rows[:LISTED]]
    if len(rows) > LISTED:
        lines.append(f"- and {len(rows) - LISTED} more")
    return lines


def history(head, green):
    if green is None:
        return ["No nightly run on main was green before."]
    good = green["head_sha"]
    compare = f"https://github.com/{suites.repository()}/compare/{good}...{head}"
    lines = [f"Commits since the green nightly run {url(green['id'])} at {good[:10]} ([compare]({compare}))", ""]
    try:
        return [*lines, *(landings(good, head) or ["- none"])]
    except subprocess.CalledProcessError as error:
        return [*lines, f"They could not be listed: {error}"]


def current_history(platform, head, run_id):
    try:
        green = last_green(platform, run_id=run_id)
    except READ_ERRORS as error:
        return [f"The last green nightly run could not be read: {error}"]
    return history(head, green)


def red_body(platform, run_id, attempt, head, listed, cancelled=False):
    state = "cancelled" if cancelled else "red"
    lines = [f"The nightly {platform.name} run {url(run_id, attempt)} at {head[:10]} was {state}.", "", "Red or stopped jobs", ""]
    failures = []
    for job in listed or ():
        result = job["conclusion"]
        if job["status"] != "completed":
            if not cancelled or job["name"] == "Report":
                continue
            result = "stopped" if job["status"] == "in_progress" else "did not start"
        if result not in ("success", "skipped", "neutral"):
            failures.append(f"- [{job['name']}]({job['html_url']}) {result}")
            if platform.name == "Windows" and job["name"] == platform.job_prefix + "rest" and any(
                    step["name"] == "Test: Windows Vulkan provider contracts" and step["conclusion"] == "failure"
                    for step in job.get("steps", ())):
                failures.extend(windows_vulkan_failures(run_id, attempt))
            if platform.name == "Mac" and job["name"] == STRICT_HEADER:
                failures.extend(strict_header_findings(run_id, attempt))
    if listed is None:
        failures.append("- The jobs could not be read.")
    elif platform.complete_suite(listed) is None:
        failures.append(f"- The complete {platform.suite} suite did not run.")
    elif not failures:
        failures.append("- None is listed, although the run did not pass.")
    return [*lines, *failures, "", *current_history(platform, head, run_id)]


def in_code(text):
    return "`" + " ".join(text.split()).replace("`", "'")[:300] + "`"


def strict_header_findings(run_id, attempt):
    with tempfile.TemporaryDirectory() as folder:
        try:
            suites.gh("run", "download", str(run_id), "--repo", suites.repository(),
                      "--name", f"strict-header-{attempt}", "--dir", folder)
            findings = json.loads(Path(folder, "findings.json").read_text(encoding="utf-8"))
            lines = [f"  - {in_code(row['function']) + ' in ' if row['function'] else ''}"
                     f"{in_code('native/' + row['source'])} {row['problem']}." for row in findings]
        except READ_ERRORS:
            return ["  - Its findings could not be read."]
    if len(lines) > 10:
        lines[10:] = [f"  - {len(lines) - 10} more in the log of the job."]
    advice = f"https://github.com/{suites.repository()}/blob/main/native/README.md#strict-header-check"
    return [*lines, f"  - [What to do]({advice})"]


def windows_vulkan_failures(run_id, attempt):
    with tempfile.TemporaryDirectory() as folder:
        try:
            suites.gh("run", "download", str(run_id), "--repo", suites.repository(),
                      "--name", f"windows-vulkan-contracts-{attempt}", "--dir", folder)
        except READ_ERRORS:
            return ["  - The Windows Vulkan receipts could not be read."]
        failed, missing, problems, lines = set(), set(), set(), []
        for name, label in (("receipt.json", "provider"), ("fixture-receipt.json", "fixture")):
            try:
                receipt = json.loads(Path(folder, name).read_text(encoding="utf-8"))
                read = ({row["test"] for row in receipt["failure_attribution"]},
                        {row[2] for row in receipt["census"]["missing"]}, set(receipt["problems"]))
            except READ_ERRORS:
                lines.append(f"  - The Windows Vulkan {label} receipt could not be read.")
                continue
            for known, found in zip((failed, missing, problems), read):
                known.update(found)
    results = [(name, "failed") for name in sorted(failed)] + [(name, "gave no result") for name in sorted(missing)]
    for name, status in results[:10]:
        lines.append(f"  - {in_code(name)} {status}.")
    if len(results) > 10:
        lines.append(f"  - {len(results) - 10} more in the Windows Vulkan receipts.")
    lines.extend(f"  - `{problem}`" for problem in sorted(problems) if re.fullmatch(r"[A-Z_]{1,80}", problem))
    return lines


def issue_pages(path):
    return [entry for page in suites.api(path, "--paginate", "--slurp") for entry in page]


def issues(platform, state, since=None):
    since_filter = f"&since={timestamp(since)}" if since is not None else ""
    return sorted((issue for issue in issue_pages(f"issues?labels={platform.label}&state={state}{since_filter}&per_page=100")
                   if "pull_request" not in issue), key=lambda issue: issue["number"])


def bot_wrote(entry, marker):
    return (entry.get("user") or {}).get("login") == "github-actions[bot]" and marker in (entry.get("body") or "").splitlines()


def already_reported(platform, marker, since):
    for issue in issues(platform, "all", since):
        if bot_wrote(issue, marker):
            return True
        if issue.get("comments", 0) and any(bot_wrote(comment, marker) for comment in
                issue_pages(f"issues/{issue['number']}/comments?since={timestamp(since)}&per_page=100")):
            return True
    return False


def report_red(platform, lines, key, since):
    marker = f"<!-- nightly:{key} -->"
    if already_reported(platform, marker, since):
        return
    lines += ["", "The next green nightly run closes this issue. So does a rerun of the failed jobs that passes, "
              "as long as no later nightly run has a result."]
    if platform.name == "Windows":
        lines += ["", "When a project fails here due to a real fault while Linux is green, remove it from the Windows "
                  "pull request exclusions in `.github/ci-projects.json` so future pull requests run it on Windows."]
    repository = suites.repository()
    with tempfile.TemporaryDirectory() as folder:
        body = Path(folder) / "body.md"
        body.write_text("\n".join([*lines, "", marker, ""]), encoding="utf-8")
        if open_issues := issues(platform, "open"):
            number = str(open_issues[0]["number"])
            suites.gh("issue", "comment", number, "--repo", repository, "--body-file", str(body))
            summarize(f"The run is red. Issue #{number} has a new comment.")
            return
        suites.gh("label", "create", platform.label, "--repo", repository, "--color", "b60205", "--force",
                  "--description", f"{platform.title}. The next green one closes the issue.")
        created = suites.gh("issue", "create", "--repo", repository, "--title", platform.title, "--label", platform.label,
                            "--label", "kind/backlog", "--label", "confidence/lead", "--body-file", str(body))
        summarize(f"The run is red. It opened {created.strip()}.")


def report_result(platform):
    run_id, attempt = int(os.environ["GITHUB_RUN_ID"]), int(os.environ["GITHUB_RUN_ATTEMPT"])
    head = os.environ["GITHUB_SHA"]
    cancelled = os.environ.get("CANCELLED") == "true"
    due = os.environ.get("DUE")
    if due == "false":
        return 0
    if cancelled and due != "true":
        try:
            green = last_green(platform, run_id=run_id)
        except READ_ERRORS:
            green = None
        if green is not None and green["head_sha"] == head:
            return 0
    calls_passed = os.environ["GREEN"] == "true" and not cancelled
    try:
        listed = suites.jobs(run_id, attempt, may_be_empty=cancelled)
    except READ_ERRORS:
        if calls_passed:
            raise
        listed = None
    green = calls_passed and suites.passed(platform.complete_suite(listed))
    code = int(calls_passed and not green)
    if later := later_result(platform, run_id):
        summarize(f"The later nightly run {url(later['id'])} has a result, so this one changes no issue.")
        return code
    if not green:
        record_run(platform, run_id, attempt, head, listed, cancelled)
        return code
    close_issues(platform, run_id, attempt, head)
    return 0


def close_issues(platform, run_id, attempt, head):
    numbers = [issue["number"] for issue in issues(platform, "open")]
    for number in numbers:
        suites.gh("issue", "close", str(number), "--repo", suites.repository(), "--reason", "completed", "--comment",
                  f"The nightly {platform.name} run {url(run_id, attempt)} at {head[:10]} is green.")
    summarize("The run is green." + "".join(f" It closed issue #{number}." for number in numbers))


def record_run(platform, run_id, attempt, head, listed, cancelled, since=None):
    if since is None:
        since = datetime.fromisoformat(suites.api(f"actions/runs/{run_id}")["created_at"])
    report_red(platform, red_body(platform, run_id, attempt, head, listed, cancelled), f"{run_id}/{attempt}", since)


def scheduled_head(start, platform):
    head = subprocess.check_output(["git", "rev-list", "-1", "--first-parent", f"--before={timestamp(start)}",
                                    "refs/remotes/origin/main"], text=True).strip()
    if head and subprocess.check_output(["git", "ls-tree", "--name-only", head, f".github/workflows/{platform.workflow}"],
                                        text=True).strip():
        return head
    return None


def audit_night(platform, start, end):
    head = scheduled_head(start, platform)
    if head is None:
        return
    query = f"branch=main&event=schedule&created={timestamp(start)}..{timestamp(end)}"
    scheduled = [run for run in suites.runs(platform.workflow, query, every=True)
                 if run["event"] == "schedule" and run["head_branch"] == "main"
                 and timestamp(start) <= run["created_at"] < timestamp(end)]
    if scheduled:
        run = scheduled[0]
        if run["status"] != "completed":
            return
        run_id, attempt, head = run["id"], run["run_attempt"], run["head_sha"]
        jobs = suites.jobs(run_id, attempt, may_be_empty=True)
        conclusion = run["conclusion"]
        report = next((job for job in jobs if job["name"] == "Report"), None)
        if conclusion != "cancelled" and (suites.passed(report) or
                                         conclusion == "success" and suites.passed(platform.complete_suite(jobs))):
            return
        if conclusion in ("failure", "cancelled") and platform.complete_suite(jobs):
            record_run(platform, run_id, attempt, head, jobs, conclusion == "cancelled", start)
            return
    green = last_green(platform, before=start)
    if green is not None and head == green["head_sha"]:
        return
    if scheduled and run["conclusion"] in ("failure", "cancelled"):
        record_run(platform, run_id, attempt, head, jobs, run["conclusion"] == "cancelled", start)
        return
    date = start.date().isoformat()
    lines = [f"The scheduled nightly {platform.name} run for {date} UTC is missing at {head[:10]}.",
             "", *history(head, green)]
    report_red(platform, lines, date, start)


def audit_nights(now):
    end = datetime.combine(now.date(), CUTOFF, timezone.utc)
    if now < end:
        end -= timedelta(days=1)
    failures = 0
    for platform in PLATFORMS.values():
        start = datetime.combine(end.date() - timedelta(days=1), platform.start, timezone.utc)
        try:
            audit_night(platform, start, end)
        except READ_ERRORS as error:
            summarize(f"Could not verify the scheduled {platform.name} night of {start.date()}: {error}")
            failures += 1
    return int(failures != 0)


def report(platform):
    if os.environ["GITHUB_REF"] != "refs/heads/main":
        return 0
    audit = audit_nights(datetime.now(timezone.utc))
    return max(report_result(platform), audit)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("platform", choices=PLATFORMS)
    parser.add_argument("command", choices=("due", "report"))
    args = parser.parse_args()
    return {"due": due, "report": report}[args.command](PLATFORMS[args.platform])


if __name__ == "__main__":
    sys.exit(main())
