#!/usr/bin/env python3
"""Refuse a landing that has a test which every job skipped or which no job selected."""

import argparse
from collections import defaultdict
from concurrent.futures import ThreadPoolExecutor
from dataclasses import dataclass, field
from http.client import HTTPException
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
from time import monotonic, sleep, time
from urllib.error import HTTPError
from urllib.request import Request, urlopen
import xml.etree.ElementTree as ET
from zipfile import BadZipFile, ZipFile
import zlib

ROSTER = Path(__file__).with_suffix(".json")
# A job names its archive in this step, so a run itself says which archives it must have.
KEEP = "Keep test results: "
FULL = "ci-passed-full-"
NAMES = "test-names.txt"
MISSING = "The result files of this landing are missing"
SETUP = "The check for tests without a run is not set up"
CTEST = "CTest"
VERDICT = "CI passed"
SECONDS = 120
WAITS = (5, 15, 45)
# What GitHub asks for when it names no time for a rate limit.
RATE_LIMIT_SECONDS = 60
# The job has 15 minutes, and has to say what is missing before they end.
BUDGET_SECONDS = 720
CHUNK = 1 << 20
PAGE = 100
SHOWN = 10


# Every way in which an answer can be missing, broken off or damaged.
FAULTS = (OSError, HTTPException, ValueError, TypeError, LookupError, EOFError, RuntimeError, BadZipFile, zlib.error)
DAMAGED = (ET.ParseError, ValueError, LookupError, AttributeError)


class Unavailable(Exception):
    """Result files that this check needs and does not have."""


@dataclass
class Evidence:
    ran: set = field(default_factory=set)
    skipped: dict = field(default_factory=lambda: defaultdict(dict))
    listed: set = field(default_factory=set)
    judged: bool = False

    @property
    def known(self):
        return self.ran | self.skipped.keys() | self.listed


def names_a_rate_limit(error):
    try:
        return b"secondary rate" in error.read1(CHUNK)
    except FAULTS:
        return False


def rate_limit_wait(error):
    """The seconds until GitHub takes requests again, or None when the error is no rate limit."""
    if getattr(error, "code", None) not in (403, 429):
        return None
    headers = error.headers
    used_up = headers.get("x-ratelimit-remaining") == "0"
    named = [int(headers["retry-after"])] if (headers.get("retry-after") or "").isdecimal() else []
    if used_up and (headers.get("x-ratelimit-reset") or "").isdecimal():
        named.append(max(0, int(headers["x-ratelimit-reset"]) - time()) + 1)
    if named:
        return max(named)
    return RATE_LIMIT_SECONDS if used_up or error.code == 429 or names_a_rate_limit(error) else None


class GitHub:
    """The answers of GitHub about the runs of this repository, all of them within one budget of time."""

    def __init__(self):
        self.base = f"{os.environ.get('GITHUB_API_URL', 'https://api.github.com')}/repos/{os.environ['GITHUB_REPOSITORY']}/actions/"
        self.token = os.environ["GH_TOKEN"]
        self.end = monotonic() + BUDGET_SECONDS

    def attempt(self, endpoint, take):
        end = min(self.end, monotonic() + SECONDS)
        request = Request(self.base + endpoint, headers={"Accept": "application/vnd.github+json"})
        # An archive is a redirect to another host, which must not get the token.
        request.add_unredirected_header("Authorization", "Bearer " + self.token)
        with tempfile.TemporaryFile() as content:
            with urlopen(request, timeout=max(1, end - monotonic())) as answer:
                # Not read, which waits for a whole chunk however slowly it comes.
                while chunk := answer.read1(CHUNK):
                    if monotonic() > end:
                        raise TimeoutError("no whole answer in time")
                    content.write(chunk)
            content.seek(0)
            return take(content)

    def ask(self, endpoint, take):
        """Give the answer to `take`. A fault of either is repeated three times."""
        for wait in (*WAITS, None):
            try:
                return self.attempt(endpoint, take)
            except FAULTS as error:
                problem = f"{endpoint}: {type(error).__name__} {error}"
                wait = wait and max(wait, rate_limit_wait(error) or 0)
                if not wait or monotonic() + wait > self.end:
                    raise Unavailable(problem) from error
            print(f"Repeating in {wait:.0f} seconds. {problem}", file=sys.stderr)
            sleep(wait)

    def rows(self, endpoint, key):
        def page(content):
            answer = json.load(content)
            return list(answer[key]), int(answer["total_count"])

        found = []
        while True:
            more, total = self.ask(f"{endpoint}/{key}?per_page={PAGE}&page={len(found) // PAGE + 1}", page)
            found.extend(more)
            if len(found) >= total or not more:
                return found

    def artifacts(self, run):
        """The archives of a run. A repeated job can leave an older one with the same name, and the ids follow no order."""
        rows = sorted(self.rows(f"runs/{run}", "artifacts"), key=lambda item: item["created_at"])
        return {item["name"]: item for item in rows}

    def finished_jobs(self, run):
        """The jobs of a run in which only the verdict is still open, once GitHub shows how each one ended."""
        for wait in (5, 10, 20, None):
            jobs = self.rows(f"runs/{run}", "jobs")
            unsettled = [job["name"] for job in jobs if job["name"] != VERDICT and (not job["conclusion"] or any(
                step["name"].startswith(KEEP) and not step["conclusion"] for step in job["steps"]))]
            if not unsettled:
                return jobs
            if wait is None:
                raise Unavailable(f"GitHub does not show yet how these jobs of run {run} ended: {', '.join(unsettled)}")
            sleep(wait)

    def unpack(self, artifact, folder):
        def extract(content):
            with ZipFile(content) as archive:
                archive.extractall(folder)

        self.ask(f"artifacts/{artifact['id']}/zip", extract)


def fetch(github, run, folder, full):
    """Put the result files of a run and the names of the jobs that kept them into the folder."""
    kept = {step["name"].removeprefix(KEEP): job["name"] for job in github.finished_jobs(run) for step in job["steps"]
            if step["name"].startswith(KEEP) and step["conclusion"] == "success"}
    artifacts = github.artifacts(run)
    folder.mkdir(parents=True)
    (folder / "run.json").write_text(json.dumps(dict(run=run, full=full, kept=kept)))
    present = [artifacts[name] for name in kept if name in artifacts and not artifacts[name]["expired"]]
    with ThreadPoolExecutor(8) as pool:
        list(pool.map(lambda item: github.unpack(item, folder / item["name"]), present))


def trx_results(root):
    tests = {}
    for unit in root.iterfind("{*}TestDefinitions/{*}UnitTest"):
        method = unit.find("{*}TestMethod")
        name = method.get("name").split("(")[0].rsplit(".", 1)[-1]
        project = Path(method.get("codeBase").replace("\\", "/")).stem
        tests[unit.get("id")] = project, f"{method.get('className').split(',')[0]}.{name}"
    for result in root.iterfind("{*}Results/{*}UnitTestResult"):
        passed = result.get("outcome") == "Passed"
        yield tests[result.get("testId")], passed, result.findtext(".//{*}Message") or "no reason given"


def ctest_results(root):
    for case in root.iter("testcase"):
        skipped = case.find("skipped")
        passed = case.get("status") == "run" and all(case.find(tag) is None for tag in ("failure", "error", "skipped"))
        said = [line for line in (case.findtext("system-out") or "").splitlines() if line.startswith("Skipped: ")]
        reason = said[0].removeprefix("Skipped: ") if said else "" if skipped is None else skipped.get("message", "")
        yield (CTEST, case.get("name")), passed, reason


def results(path):
    root = ET.parse(path).getroot()
    if root.tag.endswith("}TestRun"):
        yield from trx_results(root)
    elif root.tag == "testsuite":
        yield from ctest_results(root)


def read(folders):
    evidence, missing = Evidence(), []
    for folder in folders:
        run = json.loads((folder / "run.json").read_text())
        evidence.judged |= run["full"]
        for name, job in sorted(run["kept"].items()):
            files = [path for pattern in ("*.trx", "*.xml") for path in sorted((folder / name).rglob(pattern))]
            found = 0
            for path in files:
                try:
                    tests = list(results(path))
                except DAMAGED as error:
                    missing.append(f"{name}/{path.name}, from the job {job}: {type(error).__name__} {error}")
                    continue
                found += len(tests)
                for test, passed, reason in tests:
                    if passed:
                        evidence.ran.add(test)
                    else:
                        evidence.skipped[test].setdefault(job, " ".join(reason.split()))
            if not found:
                missing.append(f"{name}, from the job {job}")
            for path in (folder / name).rglob(NAMES):
                try:
                    evidence.listed.update((project, test) for project, test in (
                        line.split("\t") for line in path.read_text(encoding="utf-8").splitlines()))
                except ValueError as error:
                    missing.append(f"{name}/{path.name}, from the job {job}: {error}")
    if evidence.judged and not evidence.listed:
        missing.append(f"{NAMES}, from the job Linux x64 product")
    return evidence, missing


def covers(entry, test):
    project, name = test
    return entry.get("project", project) == project and (name == entry["test"] or name.startswith(entry["test"] + "."))


def judge(evidence, entries):
    """The tests that nothing ran and no entry names, then the entries that say something untrue."""
    idle = sorted(evidence.known - evidence.ran)
    unlisted = [test for test in idle if not any(covers(entry, test) for entry in entries)]
    stale = []
    for entry in entries:
        title = entry["test"] + (f" ({entry['project']})" if "project" in entry else "")
        ran = sorted(name for project, name in evidence.ran if covers(entry, (project, name)))
        if ran:
            stale.append(f"{title} is on the list, but {ran[0]} ran. Remove the entry, name the other tests one by one "
                         "or name the project.")
        elif not any(covers(entry, test) for test in idle):
            stale.append(f"{title} is on the list, but no test has this name. Remove the entry.")
    return unlisted, stale


def describe(test, evidence):
    project, name = test
    skips = evidence.skipped.get(test)
    lines = [f"{name} ({project})"]
    if not skips:
        return [*lines, "  no job selects it"]
    by_reason = defaultdict(list)
    for job, reason in sorted(skips.items()):
        by_reason[reason].append(job)
    return [*lines, *(f"  skipped by {', '.join(jobs)}. {reason}" for reason, jobs in by_reason.items())]


def report(title, lines, error):
    print(f"\n{title}\n" + "\n".join(lines))
    if summary := os.environ.get("GITHUB_STEP_SUMMARY"):
        with open(summary, "a", encoding="utf-8") as stream:
            stream.write(f"\n### {title}\n\n```text\n" + "\n".join(lines) + "\n```\n")
    if error:
        shown = [line for line in lines if not line.startswith("  ")][:SHOWN]
        print(f"::error title={title}::" + "%0A".join(shown))


def check(folders, entries):
    evidence, missing = read(folders)
    if missing:
        report(MISSING, [*missing, "  This says nothing about a test."], evidence.judged)
        return int(evidence.judged)
    unlisted, stale = judge(evidence, entries)
    print(f"{len(evidence.known)} tests, {len(evidence.ran)} ran, {len(evidence.known) - len(evidence.ran)} did not, "
          f"{len(entries)} entries in {ROSTER.name}.")
    if not evidence.judged:
        if unlisted:
            report(f"Tests that ran in none of these jobs: {len(unlisted)}", [
                "This landing ran only some suites, so it is not judged. The next full landing is.",
                *(line for test in unlisted for line in describe(test, evidence))], False)
        return 0
    if unlisted:
        report(f"Tests that ran in no job: {len(unlisted)}", [
            *(line for test in unlisted for line in describe(test, evidence)), "",
            "An earlier landing that ran only some suites can have brought the test in. There are two ways out:",
            "1. Let a job run it. Change its filter, or give the job what the skip reason asks for.",
            f"2. Put it into scripts/{ROSTER.name} with the reason and where it runs instead."], True)
    if stale:
        report(f"scripts/{ROSTER.name} is out of date", stale, True)
    return int(bool(unlisted or stale))


def list_names(projects, groups, output):
    """Write each test of the built projects that no group of the roster leaves out."""
    selection = "&".join(group["filter"].replace("=", "!=") for group in groups)

    def names(project):
        assembly, = Path(project).parent.glob(f"bin/Release/*/{Path(project).stem}.dll")
        with tempfile.TemporaryDirectory() as scratch:
            listing = Path(scratch) / "names"
            subprocess.run(["dotnet", "vstest", str(assembly), "/ListFullyQualifiedTests", f"/ListTestsTargetPath:{listing}",
                            f"/TestCaseFilter:{selection}"], check=True, stdout=subprocess.DEVNULL)
            return {f"{assembly.stem}\t{line}" for line in listing.read_text(encoding="utf-8-sig").splitlines() if line}

    with ThreadPoolExecutor(os.cpu_count()) as pool:
        found = sorted(set().union(*pool.map(names, projects)))
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text("\n".join(found) + "\n")
    print(f"{len(found)} test names from {len(projects)} projects")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    command = commands.add_parser("list", help="Write the names of the tests of the built projects")
    command.add_argument("selection", type=Path, help="What ci-product-build.py selected")
    command.add_argument("output", type=Path)
    command = commands.add_parser("landing", help="Fetch the results of a landing and judge them")
    command.add_argument("folder", type=Path)
    command.add_argument("--run", type=int, required=True)
    command.add_argument("--full", choices=("true", "false"), required=True, help="Whether the plan has every suite")
    command.add_argument("--reused", type=int, help="The pull request run that this landing reused")
    command = commands.add_parser("check", help="Judge results that are here already")
    command.add_argument("folders", type=Path, nargs="+")
    args = parser.parse_args()
    roster = json.loads(ROSTER.read_text())
    if args.command == "list":
        selection = json.loads(args.selection.read_text())
        outside = [project for project in selection["outside_roots"] if project.endswith(".Tests.csproj")]
        list_names([*selection["test_roots"], *outside], roster["groups"], args.output)
        return 0
    if args.command == "check":
        return check(args.folders, roster["tests"])
    shutil.rmtree(args.folder, ignore_errors=True)
    judged = args.full == "true"
    if unset := [name for name in ("GH_TOKEN", "GITHUB_REPOSITORY") if not os.environ.get(name)]:
        report(SETUP, [f"It needs {' and '.join(unset)}.", "  This says nothing about a test."], judged)
        return int(judged)
    runs = [(args.run, judged and not args.reused)]
    github = GitHub()
    try:
        if args.reused:
            # The marker of the reused run comes first, because only a landing with every suite may turn red below.
            judged = any(name.startswith(FULL) for name in github.artifacts(args.reused))
            runs.append((args.reused, judged))
        for run, full in runs:
            fetch(github, run, args.folder / str(run), full)
    except Unavailable as error:
        report(MISSING, [str(error), "  This says nothing about a test."], judged)
        return int(judged)
    return check([args.folder / str(run) for run, _ in runs], roster["tests"])


if __name__ == "__main__":
    sys.exit(main())
