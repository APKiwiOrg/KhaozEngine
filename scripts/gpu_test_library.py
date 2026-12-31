#!/usr/bin/env python3
"""Find the native library of a GPU run that somebody started by hand, and look at its Product CI run once more."""

from functools import partial
import json
import os
from pathlib import Path
import re
import runpy
import subprocess
import sys
import tempfile
from time import monotonic, sleep
from zipfile import BadZipFile

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "native/scripts"))
from github_checkout_log import checkout_log_sha
from gpu_suite_stage import COMPILE_MATCH, EXACT_MATCH, qualification
from native_compile_inputs import same_compile_inputs
from native_source import NATIVE
from native_stage import read_inventory, validate

REPO = "APKiwiOrg/KhaozEngine"
GPU_WORKFLOW = f"{REPO}/.github/workflows/cross-platform-gpu.yml@"
UNFINISHED = ("in_progress", "queued")
# The runner images keep Git at these places, and the checkout action logs the path.
GIT = {"linux-x64": "/usr/bin/git", "linux-arm64": "/usr/bin/git", "osx-arm64": "/opt/homebrew/bin/git",
       "win-x64": r'"C:\Program Files\Git\bin\git.exe"'}
BEFORE_CHECKOUT = {"Set up job", "Start fetching desktop test packages"}
AFTER_CHECKOUT = re.compile(r"##\[group\](Run actions/(?:cache/restore|download-artifact)@[0-9a-f]{40})")
WAIT_SECONDS = 90 * 60
POLL_SECONDS = 60


class Unconfirmed(Exception):
    pass


def started_by_hand():
    """Whether this is a job of a cross-platform-gpu run that somebody started. A nightly run by hand has another name."""
    return (os.environ.get("GITHUB_EVENT_NAME") == "workflow_dispatch"
            and os.environ.get("GITHUB_WORKFLOW_REF", "").startswith(GPU_WORKFLOW))


def load_resolver():
    return runpy.run_path(str(Path(__file__).with_name("resolve-native-stage.py")))


def accepted_inputs(source):
    """What proves the other native tree of a library in a GPU run started by hand, or None in every other run."""
    if not started_by_hand():
        return None
    return lambda tree: same_compile_inputs(tree, source["native_inputs"], NATIVE, load_resolver()["github_object"])


def native_tests(rid):
    """The Product CI jobs that test the library of a platform. A Mac runs world data in the build and physics in managed."""
    parts = ("managed",) if rid == "osx-arm64" else ("worlddata", "physics", "managed")
    return (f"Build: native-{rid}", *(f"Test: native-{part}-{rid}" for part in parts))


def job_state(jobs, name, rid):
    """The conclusion of a job, or None while it is open. GitHub lists a skipped matrix under its unexpanded name."""
    unexpanded = {name + "${{ matrix.none }}", name.removesuffix(rid) + "${{ matrix.rid }}"}
    found = [job for job in jobs if job["name"] == name or job["name"] in unexpanded]
    if len(found) > 1:
        return "ambiguous"
    if not found:
        return "missing"
    return (found[0]["conclusion"] or "unknown") if found[0]["status"] == "completed" else None


def build_checkout(job, rows, rid):
    """The commit that a native build job checked out, from the rows that prove it in the package job."""
    steps = sorted(job["steps"], key=lambda step: step["number"])
    names = [step["name"] for step in steps]
    checkouts = [index for index, name in enumerate(names) if re.fullmatch(r"Run actions/checkout@[0-9a-f]{40}", name)]
    if len(checkouts) != 1 or not set(names[:checkouts[0]]) <= BEFORE_CHECKOUT:
        return None
    step = steps[checkouts[0]]
    if (step["status"], step["conclusion"]) != ("completed", "success") or f"##[group]{step['name']}" not in rows:
        return None
    later = rows[rows.index(f"##[group]{step['name']}") + 1:]
    following = AFTER_CHECKOUT.fullmatch(next((row for row in later if row.startswith("##[group]Run ")), ""))
    return following and checkout_log_sha(rows, step["name"], REPO, next_step=following[1], git=GIT[rid])


class GpuTestLibrary:
    def __init__(self, resolver, step_output=None, producer_inputs=None):
        self.resolver, self.step_output, self.producer_inputs = resolver, step_output, producer_inputs

    def producer_source(self, source, native):
        """This checkout under the native tree of its library, once both trees prove the same compile inputs."""
        if self.producer_inputs != source["native_inputs"] and not self.compiles_alike(source, native, self.producer_inputs):
            raise ValueError(f"The recorded native tree {self.producer_inputs} has other compile inputs than this checkout")
        return {**source, "native_inputs": self.producer_inputs}

    def compiles_alike(self, source, native, tree):
        own = source["native_inputs"]
        return tree != own and same_compile_inputs(tree, own, native, self.resolver["github_object"])

    def find(self, domains, source, rid, native, qualified=None):
        """A finished green run goes before one that still works, and in each the same tree before the same inputs."""
        destination = Path(tempfile.mkdtemp(prefix="gpu-test-stage-")) / "stage"
        matches = ((EXACT_MATCH, self.resolver["exactly"](source["native_inputs"])),
                   (COMPILE_MATCH, partial(self.compiles_alike, source, native)))
        search = dict(domains=domains, source=source, rid=rid, native=native)
        unavailable, transient = self.resolver["StageUnavailable"], self.resolver["GitHubTransientFailure"]
        looks, unread = [], []
        # The unfinished runs are listed first, so a run that turns green in the meantime is in one of the two lists.
        for listing in (self.unfinished, self.finished):
            try:
                looks.insert(0, listing())
            except (unavailable, transient) as error:
                print(f"native-stage: {error}", file=sys.stderr)
                unread.append(error)
        for candidates in looks:
            for match, accepts in matches:
                if found := candidates(destination, accepts, **search):
                    return self.keep(destination, *found, match, qualified)
        if unread:
            raise next((error for error in unread if isinstance(error, transient)), unread[0])
        raise self.resolver["StageUnavailable"](
            f"No Product CI run has an available {rid} stage for {source['native_inputs']}, neither a green one nor one "
            "whose native build is ready.")

    def finished(self):
        runs, trees = self.resolver["successful_runs"](), {}

        def candidates(destination, accepts, *, domains, source, rid, native):
            proof = destination.with_name("proof.json")
            # The first look read the tree of a run from its log, which takes seconds. None is a run without a library.
            left = (run for run in runs if run["databaseId"] not in trees
                    or trees[run["databaseId"]] and accepts(trees[run["databaseId"]]))
            try:
                self.resolver["hosted_stage"](destination, domains, source, rid=rid, native=native, candidates=left,
                                              physics_qualification=proof, allow_reused_objects=True, accepts=accepts,
                                              other_trees=trees)
            except self.resolver["StageUnavailable"]:
                return None
            return json.loads(proof.read_text(encoding="utf-8")), None
        return candidates

    def unfinished(self):
        listed = {run["databaseId"]: run for status in UNFINISHED for run in self.resolver["listed_runs"](status)}
        runs = [listed[number] for number in sorted(listed, reverse=True)]

        def candidates(destination, accepts, *, domains, source, rid, native):
            merged = self.resolver["merged_heads"](accepts, native)
            for run in runs:
                if not (self.resolver["trusted_run"](run, native)
                        and self.resolver["producer_candidate"](run, accepts, native, merged)):
                    continue
                with tempfile.TemporaryDirectory(dir=destination.parent) as scratch:
                    try:
                        found = self.built_stage(run, Path(scratch) / "stage", domains, source, accepts, rid, native)
                    except (*self.resolver["INVALID_INVENTORY"], BadZipFile, subprocess.CalledProcessError) as error:
                        if isinstance(error, OSError) and error.errno in self.resolver["LOCAL_FAULTS"]:
                            raise
                        print(f"native-stage: no library from {run_url(run['databaseId'])}: {error}", file=sys.stderr)
                        continue
                    if found:
                        (Path(scratch) / "stage").rename(destination)
                        return found
            return None
        return candidates

    def built_stage(self, run, stage, domains, source, accepts, rid, native):
        """The library of a run that still works. Its own build job proves the checkout and the upload."""
        resolver, run_id = self.resolver, run["databaseId"]
        info = resolver["github_object"](f"actions/runs/{run_id}")
        attempt = info.get("run_attempt")
        ended = info.get("status") == "completed"
        if (not resolver["identifies_run"](info, run) or type(attempt) is not int or attempt <= 0
                or ended and info.get("conclusion") != "success"):
            return None
        jobs = resolver["jobs_in_attempt"](run_id, attempt, run["headSha"])
        build_name, *tests = native_tests(rid)
        # A native test that is red or skipped already would turn this GPU run red at its end.
        if job_state(jobs, build_name, rid) != "success" or any(
                job_state(jobs, name, rid) not in ("success", "missing", None) for name in tests):
            return None
        build = resolver["producer"](jobs, build_name)
        rows = resolver["rows_for_job"](build)
        checkout = build_checkout(build, rows, rid)
        if not checkout:
            raise ValueError(f"The log of {build_name} does not name its checkout")
        if not accepts(resolver["checkout_identity"](checkout, native)[0]["native_inputs"]):
            return None
        name = resolver["RID_ARTIFACTS"][build_name]
        artifact, digest = resolver["logged_upload"](build, rows, name)
        resolver["download_verified"]((artifact, digest), stage)
        inventory = read_inventory(stage)
        origin = inventory[rid]["source"]
        if not accepts(origin["native_inputs"]) or not resolver["verified_checkout"](run, origin, checkout, native):
            raise ValueError(f"The inventory of {name} does not describe the checkout of its build job")
        validate(stage, domains, {rid}, origin, require_current_commit=True, native=native)
        producer = dict(repository=REPO, workflow=resolver["WORKFLOW"], run=run_id, attempt=attempt, job=build["id"],
                        artifact=artifact, archive_sha256=digest, rid_artifacts={name: {"id": artifact, "sha256": digest}})
        # GitHub may leave the status empty, and only a library of a finished green run goes without the last look.
        return qualification(rid, inventory[rid], source, producer), info.get("status") or "without a status"

    def keep(self, stage, receipt, state, match, qualified):
        """Tell the later jobs where the library came from. `open` asks the last job to look at its run once more."""
        producer, rid = receipt["producer"], receipt["rid"]
        record = dict(rid=rid, run=producer["run"], attempt=producer["attempt"], job=producer["job"], match=match,
                      open=state is not None)
        with self.step_output.open("a", encoding="utf-8") as stream:
            stream.write(f"source={json.dumps(record)}\ninputs={receipt['producer_source']['native_inputs']}\n")
        if qualified:
            qualified.write_text(json.dumps({**receipt, "native_match": match}, indent=2) + "\n", encoding="utf-8")
        print(f"native-stage: {rid} from {run_url(record['run'])}/attempts/{record['attempt']}, job {record['job']} "
              f"(Build: native-{rid}), {match}. The run was {state or 'finished and green'} at that moment.", file=sys.stderr)
        return stage


def run_url(run):
    return f"https://github.com/{REPO}/actions/runs/{run}"


def open_jobs(resolver, source):
    """The native jobs of the source run that have no result yet. Any result but green refuses the library."""
    run_id, attempt, rid = source["run"], source["attempt"], source["rid"]
    where = f"{run_url(run_id)}/attempts/{attempt}"
    info = resolver["github_object"](f"actions/runs/{run_id}")
    if (info.get("id"), info.get("path")) != (run_id, f".github/workflows/{resolver['WORKFLOW']}") or (
            not resolver["same_repository"](info)):
        raise Unconfirmed(f"{where} is no Product CI run of this repository")
    if info["run_attempt"] != attempt:
        raise Unconfirmed(f"Attempt {info['run_attempt']} replaced {where}, which built the {rid} library")
    ended = info["status"] == "completed"
    if ended and info["conclusion"] == "cancelled":
        raise Unconfirmed(f"{where}, which built the {rid} library, was cancelled")
    jobs = resolver["jobs_in_attempt"](run_id, attempt, info["head_sha"])
    waiting = []
    for name in native_tests(rid):
        state = job_state(jobs, name, rid)
        if state is None or state == "missing" and not ended:
            waiting.append(name)
        elif state != "success":
            raise Unconfirmed(f"{name} of {where} is {state}")
    build = [job["id"] for job in jobs if job["name"] == native_tests(rid)[0]]
    if build != [source["job"]]:
        raise Unconfirmed(f"The {rid} library came from job {source['job']}, and {where} now lists {build}")
    return waiting


def confirm(resolver, sources, *, wait=WAIT_SECONDS, poll=POLL_SECONDS):
    """Wait for the native tests of every library that came from an unfinished run, and refuse anything but green."""
    deadline = monotonic() + wait
    while True:
        waiting = []
        for source in sources:
            resolver["GITHUB"].retry_seconds = resolver["GITHUB_RETRY_SECONDS"]
            try:
                waiting.extend(f"{name} of {run_url(source['run'])}" for name in open_jobs(resolver, source))
            except (*resolver["INVALID_INVENTORY"], subprocess.CalledProcessError, resolver["GitHubTransientFailure"]) as error:
                waiting.append(f"{run_url(source['run'])}, which could not be read: {error}")
        if not waiting:
            return
        if monotonic() >= deadline:
            raise Unconfirmed(f"No result after {wait / 60:g} minutes: {', '.join(waiting)}")
        print(f"Waiting for {', '.join(waiting)}", flush=True)
        sleep(min(poll, max(0, deadline - monotonic())))


def recorded_sources(stages):
    """The source of every library. After a failed stage job a rerun can still test the archive of an earlier attempt."""
    sources = []
    for name, stage in stages.items():
        if stage["result"] not in ("success", "skipped"):
            raise Unconfirmed(f"The stage job {name} ended with '{stage['result']}'")
        source = stage["outputs"].get("source")
        if source:
            sources.append(json.loads(source))
        elif stage["outputs"].get("available") == "true":
            raise Unconfirmed(f"The stage job {name} does not say where its library came from")
    return sources


def main():
    stages = {name: json.loads(needs) for name, _, needs in (argument.partition("=") for argument in sys.argv[1:])}
    try:
        sources = recorded_sources(stages)
        for source in sources:
            print(f"{source['rid']}: {run_url(source['run'])}/attempts/{source['attempt']}, {source['match']}, "
                  f"{'taken before the run had a result' if source['open'] else 'taken from a finished green run'}.")
        confirm(load_resolver(), [source for source in sources if source["open"]])
    except Unconfirmed as error:
        print(f"::error title=Library source::{error}. The results of this GPU run do not count.")
        return 1
    print("The native tests of every library are green.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
