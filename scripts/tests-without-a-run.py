#!/usr/bin/env python3
"""Refuse a landing that has a test which every job skipped or which no job selected."""

import argparse
from collections import defaultdict
from concurrent.futures import ThreadPoolExecutor
from dataclasses import dataclass, field
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
from time import sleep
import xml.etree.ElementTree as ET
from zipfile import BadZipFile, ZipFile

ROSTER = Path(__file__).with_suffix(".json")
# A job names its archive in this step, so a run itself says which archives it must have.
KEEP = "Keep test results: "
FULL = "ci-passed-full-"
NAMES = "test-names.txt"
MISSING = "The result files of this landing are missing"
CTEST = "CTest"
SECONDS = 120
PAGE = 100
SHOWN = 10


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


def request(endpoint, stream=subprocess.PIPE):
    command = ["gh", "api", f"repos/{os.environ['GITHUB_REPOSITORY']}/actions/{endpoint}"]
    for last in (False, True):
        try:
            return subprocess.run(command, stdout=stream, stderr=subprocess.PIPE, timeout=SECONDS, check=True).stdout
        except subprocess.TimeoutExpired:
            problem = f"no answer in {SECONDS} seconds"
        except subprocess.CalledProcessError as error:
            problem = error.stderr.decode(errors="replace").strip()
        if last:
            raise Unavailable(f"{endpoint}: {problem}")
        print(f"Repeating {endpoint}: {problem}", file=sys.stderr)
        if stream is not subprocess.PIPE:
            stream.seek(0)
            stream.truncate()


def rows(endpoint, key):
    found = []
    while True:
        page = json.loads(request(f"{endpoint}/{key}?per_page={PAGE}&page={len(found) // PAGE + 1}"))
        found.extend(page[key])
        if len(found) >= page["total_count"] or not page[key]:
            return found


def finished_jobs(run):
    """The jobs of a run that is only waiting for this check, once GitHub shows their last steps."""
    for wait in (5, 10, 20, None):
        jobs = rows(f"runs/{run}", "jobs")
        open_steps = [job["name"] for job in jobs if job["conclusion"] and any(not step["conclusion"] for step in job["steps"])]
        if not open_steps or wait is None:
            return jobs
        sleep(wait)


def download(artifact, folder):
    with tempfile.TemporaryFile() as stream:
        request(f"artifacts/{artifact['id']}/zip", stream)
        try:
            with ZipFile(stream) as archive:
                archive.extractall(folder)
        except BadZipFile as error:
            raise Unavailable(f"{artifact['name']}: {error}") from error


def fetch(run, folder, full):
    """Put the result files of a run and the names of the jobs that kept them into the folder."""
    kept = {step["name"].removeprefix(KEEP): job["name"] for job in finished_jobs(run) for step in job["steps"]
            if step["name"].startswith(KEEP) and step["conclusion"] == "success"}
    # A rerun can leave an older archive with the same name.
    artifacts = {item["name"]: item for item in sorted(rows(f"runs/{run}", "artifacts"), key=lambda item: item["id"])}
    folder.mkdir(parents=True)
    full = full or any(name.startswith(FULL) for name in artifacts)
    (folder / "run.json").write_text(json.dumps(dict(run=run, full=full, kept=kept)))
    present = [artifacts[name] for name in kept if name in artifacts and not artifacts[name]["expired"]]
    with ThreadPoolExecutor(8) as pool:
        list(pool.map(lambda item: download(item, folder / item["name"]), present))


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
                except ET.ParseError as error:
                    missing.append(f"{name}/{path.name}, from the job {job}: {error}")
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
                evidence.listed.update(tuple(line.split("\t")) for line in path.read_text().splitlines())
    if evidence.judged and not evidence.listed:
        missing.append(f"{NAMES}, from the job Linux x64 product")
    return evidence, missing


def covers(entry, name):
    return name == entry["test"] or name.startswith(entry["test"] + ".")


def judge(evidence, entries):
    """The tests that nothing ran and no entry names, then the entries that say something untrue."""
    idle = sorted(evidence.known - evidence.ran)
    unlisted = [test for test in idle if not any(covers(entry, test[1]) for entry in entries)]
    stale = []
    for entry in entries:
        ran = sorted(name for _, name in evidence.ran if covers(entry, name))
        if ran:
            stale.append(f"{entry['test']} is on the list, but {ran[0]} ran. Remove the entry or name the other tests one by one.")
        elif not any(covers(entry, name) for _, name in idle):
            stale.append(f"{entry['test']} is on the list, but no test has this name. Remove the entry.")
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
    command.add_argument("--full", choices=("true", "false"), required=True, help="Whether this run had every suite")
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
    folders = []
    try:
        for run, full in ((args.run, args.full == "true"), (args.reused, False)):
            if run:
                folders.append(args.folder / str(run))
                fetch(run, folders[-1], full)
    except Unavailable as error:
        judged = args.full == "true" or args.reused is not None
        report(MISSING, [str(error), "  This says nothing about a test."], judged)
        return int(judged)
    return check(folders, roster["tests"])


if __name__ == "__main__":
    sys.exit(main())
