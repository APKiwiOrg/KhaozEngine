#!/usr/bin/env python3
"""Find tests which every job skipped or which no job selected in Product CI."""

import argparse
from collections import defaultdict
from concurrent.futures import ThreadPoolExecutor
from dataclasses import dataclass, field
from functools import cache
from http.client import HTTPException
import json
import os
from pathlib import Path
import re
import runpy
import shutil
import subprocess
import sys
import tempfile
from time import monotonic, sleep, time
from urllib.error import HTTPError
from urllib.parse import urlencode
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
PR_MISSING = "The results of this pull request run are not complete"
SETUP = "The check for tests without a run is not set up"
CTEST = "CTest"
SOLUTION = Path(__file__).resolve().parents[1] / "KhaozEngine.slnx"
# The switch that the skip reason of every test names which draws.
GPU_SWITCH = "KE_GPU_TESTS"
# What vstest leaves beside its results to name the last test of a crashed host.
BLAME = "TestSequence"
VERDICT = "CI passed"
SECONDS = 120
WAITS = (5, 15, 45)
# What GitHub asks for when it names no time for a rate limit.
RATE_LIMIT_SECONDS = 60
# The job has 15 minutes, and has to say what is missing before they end.
BUDGET_SECONDS = 720
PR_BUDGET_SECONDS = 180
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
    skipped: dict = field(default_factory=lambda: defaultdict(lambda: defaultdict(set)))
    ran_in: dict = field(default_factory=lambda: defaultdict(set))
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

    def __init__(self, budget=BUDGET_SECONDS):
        self.base = f"{os.environ.get('GITHUB_API_URL', 'https://api.github.com')}/repos/{os.environ['GITHUB_REPOSITORY']}/actions/"
        self.token = os.environ["GH_TOKEN"]
        self.end = monotonic() + budget

    def attempt(self, endpoint, take):
        start = monotonic()
        if start >= self.end:
            raise TimeoutError("no time left for another request")
        end = min(self.end, start + SECONDS)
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
            print(f"Repeating in {wait:.0f} seconds. " + " ".join(problem.splitlines()), file=sys.stderr)
            sleep(wait)

    def pages(self, endpoint, key, *, route=None, **query):
        found, number = set(), 1

        def page(content):
            answer = json.load(content)
            rows, total = list(answer[key]), int(answer["total_count"])
            if not {row["id"] for row in rows} - found and len(found) < total:
                raise ValueError(f"only {len(found)} of {total} {key} are listed")
            return rows, total

        while True:
            params = urlencode(dict(per_page=PAGE, page=number, **query))
            more, total = self.ask(f"{endpoint}/{route or key}?{params}", page)
            yield more, total
            found.update(row["id"] for row in more)
            number += 1
            if len(found) >= total:
                return

    def rows(self, endpoint, key):
        """The whole list. A list that changes between two pages can lack a row, so it is read again."""
        for wait in (*WAITS, None):
            pages = list(self.pages(endpoint, key))
            rows = [row for page, _ in pages for row in page]
            total, distinct = max(total for _, total in pages), len({row["id"] for row in rows})
            if len(rows) == distinct == total:
                return rows
            problem = f"{endpoint}: {len(rows)} rows with {distinct} of {total} {key}"
            if not wait or monotonic() + wait > self.end:
                raise Unavailable(problem)
            print(f"Repeating in {wait} seconds. {problem}", file=sys.stderr)
            sleep(wait)

    def full_landing(self, before):
        query = {"created": f"<={before}"} if before else {}
        for page, _ in self.pages("workflows/product-ci.yml", "workflow_runs", route="runs", event="merge_group", status="success", **query):
            for run in page:
                if before and run["updated_at"] > before:
                    continue
                artifacts = self.artifacts(run["id"])
                if any(name.startswith(FULL) and not item["expired"] for name, item in artifacts.items()):
                    return run["id"], artifacts
        raise Unavailable("No successful merge group has a full-pass marker.")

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


def fetch(github, run, folder, full, *, jobs=None, artifacts=None):
    """Put the result files of a run and the names of the jobs that kept them into the folder."""
    jobs = github.finished_jobs(run) if jobs is None else jobs
    kept = {step["name"].removeprefix(KEEP): job["name"] for job in jobs for step in job["steps"]
            if step["name"].startswith(KEEP) and step["conclusion"] == "success"}
    if any(not name or name in (".", "..", "run.json") or "/" in name or "\\" in name for name in kept):
        raise Unavailable(f"Run {run} has an invalid test result archive name.")
    artifacts = github.artifacts(run) if artifacts is None else artifacts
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
    elif root.tag != BLAME:
        raise ValueError(f"{root.tag} is no list of test results")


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
                        evidence.ran_in[test].add(job)
                    else:
                        evidence.skipped[test][job].add(" ".join(reason.split()))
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


def unlisted_tests(idle, entries):
    return [test for test in idle if not any(covers(entry, test) for entry in entries)]


def title_of(entry):
    return entry["test"] + (f" ({entry['project']})" if "project" in entry else "")


def ran_although_listed(evidence, entry):
    """What to do about an entry that covers a test which ran, or nothing."""
    ran = sorted(name for project, name in evidence.ran if covers(entry, (project, name)))
    return [f"{title_of(entry)} is on the list, but {ran[0]} ran. Remove the entry, name the other tests one by one "
            "or name the project."] if ran else []


def judge(evidence, entries):
    """The tests that nothing ran and no entry names, then the entries that say something untrue."""
    idle = sorted(evidence.known - evidence.ran)
    unlisted = unlisted_tests(idle, entries)
    stale = []
    for entry in entries:
        if untrue := ran_although_listed(evidence, entry):
            stale += untrue
        elif not any(covers(entry, test) for test in idle):
            stale.append(f"{title_of(entry)} is on the list, but no test has this name. Remove the entry.")
    return unlisted, stale


def describe(test, evidence):
    project, name = test
    skips = evidence.skipped.get(test)
    lines = [f"{name} ({project})"]
    if not skips:
        return [*lines, "  no job selects it"]
    by_reason = defaultdict(list)
    for job, reasons in sorted(skips.items()):
        for reason in sorted(reasons):
            by_reason[reason].append(job)
    return [*lines, *(f"  skipped by {', '.join(jobs)}. {reason}" for reason, jobs in by_reason.items())]


def escaped_annotation(text):
    return text.replace("%", "%25").replace("\r", "%0D").replace("\n", "%0A")


def report(title, lines, error):
    print(f"\n{title}")
    for line in lines:
        for part in line.split("\n"):
            print("| " + part if part.lstrip().startswith(("::", "##[")) else part)
    if summary := os.environ.get("GITHUB_STEP_SUMMARY"):
        with open(summary, "a", encoding="utf-8") as stream:
            stream.write(f"\n### {title}\n\n```text\n" + "\n".join(lines) + "\n```\n")
    if error:
        shown = [line for line in lines if not line.startswith("  ")][:SHOWN]
        print(f"::error title={title}::" + escaped_annotation("\n".join(shown)))


def gap_remedies():
    return [
        "1. Let a job run it. Change its filter, or give the job what the skip reason asks for.",
        f"2. Put it into scripts/{ROSTER.name} with the reason and where it runs instead.",
    ]


def missing_windows_projects(evidence, projects):
    passed = {project.casefold() for (project, _), jobs in evidence.ran_in.items()
              if any(re.fullmatch(r"Test: product Windows \([1-9][0-9]*\)", job) for job in jobs)}
    return sorted(project for project in projects if project.casefold() not in passed)


def windows_test_projects():
    planner = runpy.run_path(str(Path(__file__).with_name("ci-product-build.py")))
    return [Path(project).stem for project in planner["full_windows_test_projects"]()]


def check(folders, entries, *, windows_projects=()):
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
            *gap_remedies()], True)
    if stale:
        report(f"scripts/{ROSTER.name} is out of date", stale, True)
    windows_gaps = missing_windows_projects(evidence, windows_projects)
    if windows_gaps:
        report("Projects with no passing Windows product tests", windows_gaps, True)
    return int(bool(unlisted or stale or windows_gaps))


def landing_capabilities(landing):
    """For each skip reason, find the jobs that overcame it and the projects those jobs tested."""
    projects = defaultdict(set)
    overcame = defaultdict(set)
    still_skips = defaultdict(set)
    for (project, _), jobs in landing.ran_in.items():
        for job in jobs:
            projects[job].add(project)
    for test, skips in landing.skipped.items():
        for job, reasons in skips.items():
            projects[job].add(test[0])
            still_skips[job].update(reasons)
            overcame_for_test = reasons - {"", "no reason given"}
            for passing_job in landing.ran_in.get(test, ()):
                overcame[passing_job].update(overcame_for_test)
    by_reason = defaultdict(set)
    for job, reasons in overcame.items():
        for reason in reasons - still_skips[job]:
            by_reason[reason].update(projects[job])
    return by_reason


@cache
def drawing_projects():
    planner = runpy.run_path(str(Path(__file__).with_name("gpu-test-shards.py")))
    return {Path(path).stem for path in planner["gpu_test_projects"](SOLUTION)}


def landing_takes(reason, project):
    """Whether a landing draws the tests of this project. It finds them in the source, so the last one says nothing of a new one."""
    return GPU_SWITCH in reason and project in drawing_projects()


def warn(title, message):
    print(f"::warning title={title}::" + escaped_annotation(message))


def check_pull_request(current, landing, entries):
    capabilities = landing_capabilities(landing)
    projects = {project for project, _ in landing.known}
    gaps, dropped, unknown_projects = [], [], defaultdict(list)
    unlisted = unlisted_tests(sorted(current.known - current.ran - landing.ran), entries)
    for test in unlisted:
        project, name = test
        if project not in projects:
            unknown_projects[project].append(name)
        elif not any(project in capabilities[reason] or capabilities[reason] and landing_takes(reason, project)
                     for reasons in current.skipped.get(test, {}).values() for reason in reasons):
            gaps.append(test)
        elif test in landing.known:
            dropped.append(name)
    for project, tests in sorted(unknown_projects.items()):
        warn("Project missing from last full landing", f"{project} has no inventory in the last full landing. "
             f"Skipping {len(tests)} unlisted tests: {', '.join(tests[:SHOWN])}")
    # Its entry is gone. The condition that kept it from running may be gone too, which only the landing shows.
    for name in dropped:
        warn("Test taken off the list", f"No job of the last full landing ran {name}, and scripts/{ROSTER.name} "
             "no longer names it. The landing of this pull request must run it.")
    if gaps:
        report(f"Tests with no run in this pull request or its landing evidence: {len(gaps)}", [
            *(line for test in gaps for line in describe(test, current)), "", *gap_remedies()], True)
    if not gaps:
        print("No unlisted tests lack landing coverage.")
    return int(bool(gaps))


def check_listed_tests(current, entries):
    """A landing runs every job of a full pull request run, so it refuses these entries as well."""
    stale = [line for entry in entries for line in ran_although_listed(current, entry)]
    if stale:
        report(f"scripts/{ROSTER.name} is out of date", stale, True)
    return int(bool(stale))


def git(*args):
    return subprocess.run(["git", *args], capture_output=True, check=True).stdout


def names_source(entry, path, source):
    name = entry["test"]
    if path.suffix != ".cs":
        return bool(path.parts[:2] == ("native", "tests") and
                    re.search(r'\bTEST_CASE\s*\(\s*"' + re.escape(name.rsplit(".", 1)[-1]) + r'"', source))
    if "project" in entry and entry["project"] not in path.parts[:-1]:
        return False
    for namespace in re.findall(r"(?m)^\s*namespace\s+([\w.]+)", source):
        if namespace == name or namespace.startswith(name + "."):
            return bool(re.search(r"\[\s*(?:[\w.]+\.)?\w*(?:Fact|Theory)(?:Attribute)?\b", source))
        if not name.startswith(namespace + "."):
            continue
        owner, *members = name.removeprefix(namespace + ".").split(".")
        if re.search(r"\bclass\s+" + re.escape(owner) + r"\b", source) and (
                not members or re.search(r"\b" + re.escape(members[-1]) + r"\s*\(", source)):
            return True
    return False


def review_roster(head, entries):
    base = f"{head}^1"
    try:
        diff = git("diff", "--name-status", "--no-renames", "--diff-filter=AMDT", "-z", base, head, "--")
        changed = iter(os.fsdecode(diff).split("\0")[:-1])
        remaining = list(entries)
        for status, name in zip(changed, changed):
            path = Path(name)
            if path.suffix != ".cs" and path.parts[:2] != ("native", "tests"):
                continue
            revisions = ([base] if status == "D" else [head] if status == "A" else [head, base])
            for revision in revisions:
                source = git("show", f"{revision}:{name}").decode("utf-8", errors="replace")
                for entry in remaining[:]:
                    if names_source(entry, path, source):
                        message = (f"{name} changed. {title_of(entry)} is listed in scripts/{ROSTER.name}. "
                                   f"Reason: {entry['reason']} Runs: {entry['runs']} Does the entry still hold?")
                        print("::notice title=Review test roster entry::" + escaped_annotation(message))
                        remaining.remove(entry)
    except (OSError, subprocess.CalledProcessError):
        print("Could not read the pull request's changed source files for the roster review.")


def pull_request(args, entries):
    if args.head:
        review_roster(args.head, entries)
    if args.full != "true":
        print("This pull request ran only some suites. Skipping the gap check.")
        return 0
    if unset := [name for name in ("GH_TOKEN", "GITHUB_REPOSITORY") if not os.environ.get(name)]:
        report(SETUP, [f"It needs {' and '.join(unset)}.", "  This says nothing about a test."], True)
        return 1
    github = GitHub(PR_BUDGET_SECONDS)
    args.folder.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=args.folder) as scratch:
        own, reference = Path(scratch) / "pull-request", Path(scratch) / "landing"
        current, missing = None, []
        try:
            jobs = github.finished_jobs(args.run)
            missing = [f"The job {job['name']} ended as {job['conclusion']}." for job in jobs
                       if job["name"] != VERDICT and job["conclusion"] not in ("success", "skipped")]
            if not missing:
                fetch(github, args.run, own, True, jobs=jobs)
                current, missing = read([own])
                if not current.known:
                    missing.append(f"Run {args.run} kept no test results.")
        except (Unavailable, *FAULTS) as error:
            missing = [str(error)]
        if missing:
            report(PR_MISSING, [*missing, "  This says nothing about a test."], True)
            return 1
        stale = check_listed_tests(current, entries)
        # The author of a pull request cannot repair the results of a landing.
        try:
            run, artifacts = github.full_landing(args.before)
            print(f"Comparing pull request run {args.run} with full landing run {run}.")
            fetch(github, run, reference, True, artifacts=artifacts)
            landing, missing = read([reference])
            if not landing.known:
                missing.append(f"Run {run} kept no test results.")
        except (Unavailable, *FAULTS) as error:
            missing = [str(error)]
        if missing:
            warn("Not checked for tests that no landing runs",
                 "The results of a full landing cannot be read. " + "\n".join(missing[:SHOWN]))
            return stale
    return max(stale, check_pull_request(current, landing, entries))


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
    command = commands.add_parser("pull-request", help="Judge a pull request against the last full landing")
    command.add_argument("folder", type=Path)
    command.add_argument("--run", type=int, required=True)
    command.add_argument("--full", choices=("true", "false"), required=True, help="Whether the plan has every PR suite")
    command.add_argument("--head", help="The PR merge checkout SHA, for reviewing changed roster entries")
    command.add_argument("--before", help="Only consider landings completed by this UTC time when replaying old results")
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
    if args.command == "pull-request":
        if args.head and not re.fullmatch(r"[0-9a-f]{40}", args.head):
            parser.error("--head requires a full commit SHA")
        return pull_request(args, roster["tests"])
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
    windows = windows_test_projects() if judged else []
    return check([args.folder / str(run) for run, _ in runs], roster["tests"], windows_projects=windows)


if __name__ == "__main__":
    sys.exit(main())
