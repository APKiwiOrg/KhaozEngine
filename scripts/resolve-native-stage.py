#!/usr/bin/env python3
"""Resolve a verified four-RID stage for the current packing tree."""

import argparse
from datetime import datetime, timedelta, timezone
import errno
from functools import lru_cache
import hashlib
from http.client import parse_headers
import json
import os
from pathlib import Path
import re
import runpy
import shlex
import shutil
import stat
import subprocess
import sys
import tempfile
from time import monotonic, sleep, time
from zipfile import BadZipFile, ZipFile

ROOT = Path(__file__).resolve().parents[1]
NATIVE_SCRIPTS = ROOT / "native/scripts"
sys.path.insert(0, str(NATIVE_SCRIPTS))
sys.path.insert(0, str(ROOT / "scripts"))
from native_archive import canonical_entries
from native_source import NATIVE, git_command, pack_source_identity
from native_stage import (LIBRARIES, StageRefusal, domain_set, read_inventory, require_fresh_objects,
                          sha256, validate)
from gpu_suite_stage import qualification
from gpu_test_library import GpuTestLibrary, started_by_hand
from github_checkout_log import checkout_log_sha, job_log_rows

REPO = "APKiwiOrg/KhaozEngine"
WORKFLOW = "product-ci.yml"
PACKAGE_JOB = "Package: native"
PACKAGE_ARTIFACT = "khaoz-native-package"
JOBS_PER_PAGE = 100
RID_ARTIFACTS = {f"Build: native-{rid}": f"khaoz-native-stage-{rid}" for rid in LIBRARIES}
# The builds of these platforms leave the world data tests to a job of their own. macOS runs them in its build job.
WORLD_DATA_JOBS = tuple(f"Test: native-worlddata-{rid}" for rid in LIBRARIES if rid != "osx-arm64")
# The step name that scripts/tests-without-a-run.py looks for. The job listing shows it instead of the upload action.
KEEPS_RESULTS = "Keep test results: "
INVALID_INVENTORY = (OSError, ValueError, TypeError, KeyError, AttributeError)
# These are faults of this machine, so an older run would not help.
LOCAL_FAULTS = {errno.ENOSPC, errno.EDQUOT, errno.EROFS, errno.EACCES, errno.EPERM, errno.EMFILE}
GITHUB_REQUEST_SECONDS = 60
GITHUB_RETRY_SECONDS = 180
GITHUB_RETRY_DELAYS = (2, 4, 8)


class StageUnavailable(Exception):
    pass


class ArtifactUnavailable(subprocess.CalledProcessError):
    pass


class ForeignRun(ValueError):
    pass


class GitHubTransientFailure(RuntimeError):
    pass


def rate_limit_delay(headers, attempt):
    retry_after = headers.get("Retry-After", "")
    if retry_after.isdecimal():
        return int(retry_after)
    reset = headers.get("X-RateLimit-Reset", "")
    if headers.get("X-RateLimit-Remaining") == "0" and reset.isdecimal():
        return max(0, int(reset) - time())
    return 60 * 2 ** attempt


def transient_github_error(detail, status_line, headers, attempt):
    code_pattern = r"\bHTTP(?:/\d(?:\.\d)?)?\s+([45]\d{2})\b"
    status = re.match(code_pattern, status_line) or re.search(code_pattern, detail)
    if status:
        code = int(status[1])
        if code == 429 or (code == 403 and (
            headers.get("X-RateLimit-Remaining") == "0" or "Retry-After" in headers
            or re.search(r"\brate[- ]limit\b", detail, re.IGNORECASE)
        )):
            return status[0], rate_limit_delay(headers, attempt)
        return (status[0] if 500 <= code <= 599 else None), None
    dropped = re.search(
        r"\b(?:connection (?:reset|refused|aborted|(?:was )?(?:forcibly )?closed)"
        r"|server closed idle connection|client connection lost|broken pipe|(?:unexpected )?EOF"
        r"|TLS handshake timeout|i/o timeout|Client\.Timeout exceeded)\b",
        detail, re.IGNORECASE,
    )
    return (dropped[0] if dropped else None), None


def response_headers(stream):
    stream.seek(0)
    status = stream.readline(128).decode(errors="replace").strip()
    if status.startswith("HTTP/"):
        return status, parse_headers(stream)
    stream.seek(0)
    return "", {}


class GitHubRequests:
    def __init__(self):
        self.retry_seconds = GITHUB_RETRY_SECONDS

    def run(self, command, endpoint, *, stdout=subprocess.PIPE, text=False, reset=None, response=None,
            request_seconds=GITHUB_REQUEST_SECONDS):
        timeout = request_seconds
        for attempt, delay in enumerate((*GITHUB_RETRY_DELAYS, None)):
            started = monotonic()
            rate_wait = None
            try:
                result = subprocess.run(command, stdout=stdout, stderr=subprocess.PIPE, text=text, timeout=timeout)
                status, headers = response_headers(response) if response else ("", {})
                if result.returncode == 0:
                    return result
                detail = result.stderr if text else result.stderr.decode(errors="replace")
                reason, rate_wait = transient_github_error(detail, status, headers, attempt)
                if reason is None:
                    if detail:
                        print(detail.rstrip(), file=sys.stderr)
                    print(f"native-stage: GitHub request failed (exit {result.returncode}): {endpoint}",
                          file=sys.stderr)
                    return result
            except subprocess.TimeoutExpired:
                reason = f"request timed out after {timeout:g}s"
            finally:
                if attempt:
                    self.retry_seconds -= monotonic() - started

            if rate_wait is not None:
                reason = f"{reason}, rate-limit wait {rate_wait:g}s"
                if delay is not None:
                    delay = max(delay, rate_wait)
            failure = GitHubTransientFailure(f"GitHub retries exhausted for {endpoint}: {reason}")
            if delay is None or self.retry_seconds <= delay:
                raise failure
            print(f"native-stage: retrying {endpoint} in {delay}s: {reason}", file=sys.stderr)
            started = monotonic()
            sleep(delay)
            if reset:
                reset()
            self.retry_seconds -= max(delay, monotonic() - started)
            if self.retry_seconds <= 0:
                raise failure
            timeout = min(request_seconds, self.retry_seconds)


GITHUB = GitHubRequests()


def run_window_start():
    # Product CI retains the stage for seven days. Include a day for the run to finish.
    return datetime.now(timezone.utc).date() - timedelta(days=8)


def successful_runs():
    return listed_runs("success")


def listed_runs(status):
    since = run_window_start()
    try:
        response = GITHUB.run([
            "gh", "run", "list", "--repo", REPO, "--workflow", WORKFLOW, "--status", status,
            "--created", f">={since}", "--limit", "1000", "--json", "databaseId,createdAt,event,headSha",
        ], f"gh run list {REPO}/{WORKFLOW}", text=True)
        response.check_returncode()
        return sorted(json.loads(response.stdout), key=lambda run: (run["createdAt"], run["databaseId"]), reverse=True)
    except (*INVALID_INVENTORY, subprocess.CalledProcessError) as error:
        raise StageUnavailable(f"Could not list Product CI runs with status {status}: {error}") from error


def trusted_run(run, native=NATIVE):
    return trusted_head(run["event"], run.get("headSha", ""), native)


@lru_cache(maxsize=None)
def trusted_head(event, head, native):
    if event in {"push", "schedule", "workflow_dispatch"}:
        return True
    if event not in {"pull_request", "merge_group"} or not re.fullmatch(r"[0-9a-f]{40}", head):
        return False

    # A public pull request can change the workflow that produces its artifacts.
    git = git_command(native)
    if subprocess.run([*git, "merge-base", "--is-ancestor", head, "HEAD"], stderr=subprocess.DEVNULL).returncode == 0:
        return True
    if event == "merge_group":
        return False
    origin = subprocess.run([*git, "config", "--get", "remote.origin.url"], capture_output=True, text=True)
    if origin.stdout.strip().removesuffix(".git") not in {f"https://github.com/{REPO}", f"git@github.com:{REPO}"}:
        return False
    refs = subprocess.run([
        *git, "for-each-ref", "--contains", head, "--format=%(refname)", "refs/remotes/origin",
    ], capture_output=True, text=True)
    return refs.returncode == 0 and bool(refs.stdout.strip())


def github_api(path, *options, destination=None, request_seconds=GITHUB_REQUEST_SECONDS):
    endpoint = f"repos/{REPO}/{path}"
    with tempfile.TemporaryFile() as output:
        def reset():
            output.seek(0)
            output.truncate()

        response = GITHUB.run(["gh", "api", "--include", *options, endpoint], endpoint,
                              stdout=output, response=output, reset=reset, request_seconds=request_seconds)
        if response.returncode and re.fullmatch(r"actions/artifacts/[0-9]+/zip", path):
            status, _ = response_headers(output)
            detail = response.stderr.decode(errors="replace")
            if re.match(r"HTTP/\S+ (404|410)\b", status) or re.search(r"\(HTTP (404|410)\)", detail):
                raise ArtifactUnavailable(response.returncode, response.args, stderr=response.stderr)
        response.check_returncode()
        if destination is not None:
            shutil.copyfileobj(output, destination)
            return None
        return output.read().decode()


def github_object(path):
    return json.loads(github_api(path))


def checkout_identity(commit, native=NATIVE):
    git = git_command(native)
    local = subprocess.run([*git, "rev-parse", "--verify", f"{commit}^{{tree}}"],
                           capture_output=True, text=True)
    if local.returncode == 0:
        tree = local.stdout.strip()
        native_inputs = subprocess.run([*git, "rev-parse", "--verify", "--quiet", f"{commit}:native"],
                                       capture_output=True, text=True, check=True).stdout.strip()
        parents = subprocess.check_output([*git, "show", "-s", "--format=%P", commit], text=True).split()
    else:
        entry = github_object(f"git/commits/{commit}")
        if entry["sha"] != commit:
            raise ValueError("GitHub returned a different checkout commit")
        tree = entry["tree"]["sha"]
        parents = [parent["sha"] for parent in entry["parents"]]
        children = github_object(f"git/trees/{tree}")["tree"]
        native_inputs, = [item["sha"] for item in children if item["path"] == "native" and item["type"] == "tree"]
    return {"commit": commit, "tree": tree, "native_inputs": native_inputs}, parents


def exactly(native_inputs):
    return lambda tree: tree == native_inputs


def merged_heads(accepts, native):
    git = git_command(native)
    merges = subprocess.check_output([*git, "rev-list", "--min-parents=2", "--parents",
                                      f"--since={run_window_start().isoformat()}T00:00:00Z", "HEAD"], text=True)
    rows = [line.split() for line in merges.splitlines()]
    trees = subprocess.run([*git, "cat-file", "--batch-check=%(objectname)"], capture_output=True, text=True,
                           check=True, input="".join(f"{row[0]}:native\n" for row in rows)).stdout.splitlines()
    return {parent for row, tree in zip(rows, trees) if accepts(tree) for parent in row[1:]}


def main_tip_at(created_at, native):
    if not created_at:
        return None
    base = subprocess.run([*git_command(native), "rev-list", "--first-parent", "-1", f"--before={created_at}",
                           "refs/remotes/origin/main"], capture_output=True, text=True)
    return (base.stdout.strip() or None) if base.returncode == 0 else None


@lru_cache(maxsize=512)
def predicted_native_tree(base, head, native):
    git = git_command(native)
    merge_bases = subprocess.run([*git, "merge-base", "--all", base, head], capture_output=True, text=True)
    ancestors = merge_bases.stdout.splitlines()
    if merge_bases.returncode or len(ancestors) != 1:
        return None
    trees = subprocess.run([*git, "cat-file", "--batch-check=%(objecttype) %(objectname)"],
                           input="".join(f"{commit}:native\n" for commit in (base, head, ancestors[0])),
                           capture_output=True, text=True, env={**os.environ, "GIT_NO_LAZY_FETCH": "1"})
    entries = trees.stdout.splitlines()
    if trees.returncode or len(entries) != 3 or any(not entry.startswith("tree ") for entry in entries):
        return None
    base_tree, head_tree, ancestor_tree = (entry.removeprefix("tree ") for entry in entries)
    if head_tree == ancestor_tree:
        return base_tree
    if base_tree == ancestor_tree:
        return head_tree
    return None


def producer_candidate(run, accepts, native, merged):
    head = run.get("headSha", "")
    if not isinstance(head, str) or not re.fullmatch(r"[0-9a-f]{40}", head):
        return False
    if run["event"] != "pull_request":
        try:
            return accepts(checkout_identity(head, native)[0]["native_inputs"])
        except (*INVALID_INVENTORY, subprocess.CalledProcessError):
            return False
    # Product CI pull requests package GitHub's merge into main, which can change native inputs since the head.
    git = git_command(native)
    if subprocess.run([*git, "cat-file", "-e", f"{head}^{{commit}}"], stderr=subprocess.DEVNULL).returncode:
        return True
    tree = subprocess.run([*git, "rev-parse", "--verify", "--quiet", f"{head}:native"], capture_output=True, text=True)
    if accepts(tree.stdout.strip()) or head in merged:
        return True
    base = main_tip_at(run.get("createdAt"), native)
    prediction = predicted_native_tree(base, head, native) if base else None
    return prediction is None or accepts(prediction)


def github_text(path):
    # Job logs contain runner escape sequences. They are parsed without displaying them.
    return github_api(path, "--allow-escape-sequences")


def same_repository(metadata):
    # A fork's pull request runs the fork's workflow, so its logged checkout and uploads cannot be trusted.
    head = metadata.get("head_repository") or {}
    base = metadata.get("repository") or {}
    return base.get("full_name") == REPO and type(base.get("id")) is int and head.get("id") == base.get("id")


def other_repository(metadata):
    ids = [(metadata.get(key) or {}).get("id") for key in ("repository", "head_repository")]
    return all(type(value) is int for value in ids) and ids[0] != ids[1]


def identifies_run(metadata, run):
    expected = {"id": run["databaseId"], "head_sha": run["headSha"], "event": run["event"],
                "path": f".github/workflows/{WORKFLOW}"}
    if "headBranch" in run:
        expected["head_branch"] = run["headBranch"]
    return all(metadata.get(key) == value for key, value in expected.items()) and same_repository(metadata)


def matches_run(metadata, run):
    return identifies_run(metadata, run) and (metadata.get("status"), metadata.get("conclusion")) == ("completed", "success")


def attempt_jobs(run):
    run_id = run["databaseId"]
    if type(run_id) is not int or run_id <= 0:
        return None
    path = f"actions/runs/{run_id}"
    info = github_object(path)
    if other_repository(info):
        raise ForeignRun(f"Product CI run {run_id} comes from another repository")
    attempt = info.get("run_attempt")
    if not matches_run(info, run) or type(attempt) is not int or attempt <= 0:
        return None

    attempt_path = f"{path}/attempts/{attempt}"
    selected = github_object(attempt_path)
    if not matches_run(selected, run) or selected.get("run_attempt") != attempt:
        return None
    # A rerun of the failed jobs lists the others again under this attempt, with their first log.
    jobs = jobs_in_attempt(run_id, attempt, run["headSha"])
    return [job for job in jobs if successful_job(job)]


def jobs_in_attempt(run_id, attempt, head_sha):
    endpoint = f"actions/runs/{run_id}/attempts/{attempt}/jobs?per_page={JOBS_PER_PAGE}"
    # While a run is still adding jobs GitHub can count a job before it lists it, so re-read briefly.
    for delay in (*GITHUB_RETRY_DELAYS, None):
        jobs, total = listed_jobs(endpoint)
        if total == len(jobs) == len({job.get("id") for job in jobs}):
            break
        if delay is None or GITHUB.retry_seconds <= delay:
            raise ValueError("Product CI job listing is incomplete")
        print(f"native-stage: re-reading {endpoint} in {delay}s: {len(jobs)} of {total} jobs listed", file=sys.stderr)
        sleep(delay)
        GITHUB.retry_seconds -= delay
    expected = {"run_id": run_id, "run_attempt": attempt, "head_sha": head_sha}
    for job in jobs:
        for field, value in expected.items():
            if job.get(field) != value:
                raise StageRefusal(field.upper(), "Product CI job does not belong to the selected run attempt",
                                   job=job.get("id"), expected=value, actual=job.get(field))
        if type(job.get("id")) is not int or job["id"] <= 0:
            raise ValueError("Product CI jobs do not have valid IDs")
    return jobs


def listed_jobs(endpoint):
    """The jobs of every page and the highest count that a page named, because the count can fall between two pages."""
    jobs, total, page = [], 0, 1
    while True:
        listing = github_object(endpoint if page == 1 else f"{endpoint}&page={page}")
        jobs.extend(listing["jobs"])
        total = max(total, listing["total_count"])
        if len(listing["jobs"]) < JOBS_PER_PAGE or len(jobs) >= total:
            return jobs, total
        page += 1


def successful_job(job):
    return job.get("status") == "completed" and job.get("conclusion") == "success"


def producer(jobs, name):
    matched = [job for job in jobs or () if job["name"] == name]
    if len(matched) != 1:
        raise ValueError(f"Expected one successful {name} job in the selected attempt")
    return matched[0]


def checkout_from_job(job, rows):
    checkout = [step for step in job["steps"] if step["number"] == 2]
    following = [step for step in job["steps"] if step["number"] == 3]
    if len(checkout) != 1 or len(following) != 1:
        return None
    step = checkout[0]
    if (step["status"] != "completed" or step["conclusion"] != "success"
            or not re.fullmatch(r"Run actions/checkout@[0-9a-f]{40}", step["name"])
            or not re.fullmatch(r"Run actions/setup-dotnet@[0-9a-f]{40}", following[0]["name"])):
        return None
    return checkout_log_sha(rows, step["name"], REPO, next_step=following[0]["name"])


def rows_for_job(job):
    return job_log_rows(github_text(f"actions/jobs/{job['id']}/logs"))


def verified_checkout(run, origin, checkout, native):
    commit = origin["commit"]
    head = run.get("headSha", "")
    if not all(re.fullmatch(r"[0-9a-f]{40}", value) for value in (commit, head)):
        return False
    pull_request = run["event"] == "pull_request"
    if commit != checkout or (not pull_request and checkout != head):
        return False
    actual, parents = checkout_identity(commit, native)
    return origin == actual and (not pull_request or (len(parents) == 2 and head in parents))


def logged_upload(job, rows, name):
    action = r"Run actions/upload-artifact@[0-9a-f]{40}"
    uploads = [step for step in sorted(job["steps"], key=lambda step: step["number"])
               if (re.fullmatch(action, step["name"]) or step["name"].startswith(KEEPS_RESULTS))
               and step.get("status") == "completed" and step.get("conclusion") in {"success", "failure"}]
    starts = [index for index, row in enumerate(rows) if re.fullmatch(r"##\[group\]" + action, row)]
    logged = [rows[index].removeprefix("##[group]") for index in starts]
    if len(logged) != len(uploads) or any(step["name"] != row and not step["name"].startswith(KEEPS_RESULTS)
                                         for step, row in zip(uploads, logged)):
        raise ValueError(f"Upload steps and job log disagree for {name}")

    matches = []
    for start, step in zip(starts, uploads):
        if step["conclusion"] != "success":
            continue
        end = next((index for index in range(start + 1, len(rows))
                    if rows[index].startswith("##[group]Run ") or rows[index] == "Post job cleanup."),
                   len(rows))
        block = rows[start + 1:end]
        if "##[endgroup]" not in block:
            continue
        inputs_end = block.index("##[endgroup]")
        if [row for row in block[:inputs_end] if row.startswith("  name: ")] != [f"  name: {name}"]:
            continue
        output = block[inputs_end + 1:]
        digests = [(i, match[1]) for i, row in enumerate(output)
                   if (match := re.fullmatch(r"SHA256 digest of uploaded artifact is ([0-9a-f]{64})", row))]
        ids = [(i, int(match[1])) for i, row in enumerate(output)
               if (match := re.fullmatch(
                   rf"Artifact {re.escape(name)} has been successfully uploaded! Final size is "
                   r"[0-9]+ bytes\. Artifact ID is ([1-9][0-9]*)", row))]
        if len(digests) != 1 or len(ids) != 1 or ids[0][0] <= digests[0][0]:
            raise ValueError(f"Incomplete upload evidence for {name}")
        matches.append((ids[0][1], digests[0][1]))
    if len(matches) != 1:
        raise ValueError(f"Expected one logged upload for {name}")
    return matches[0]


def github_archive(artifact_id, path, **options):
    with path.open("wb") as stream:
        github_api(f"actions/artifacts/{artifact_id}/zip", "--allow-escape-sequences", destination=stream, **options)


def download_verified(artifact, destination, **options):
    artifact_id, digest = artifact
    with tempfile.TemporaryDirectory(prefix=".artifact-", dir=destination.parent) as temp:
        path = Path(temp) / "artifact.zip"
        github_archive(artifact_id, path, **options)
        actual = sha256(path)
        if actual != digest:
            raise StageRefusal("ARTIFACT_DIGEST", f"Artifact {artifact_id} differs from its producer's logged digest",
                               artifact=artifact_id, expected=digest, actual=actual)
        with ZipFile(path) as archive:
            entries = canonical_entries(archive)
            if len({entry.filename for entry in entries}) != len(entries) or any(
                    stat.S_IFMT(entry.external_attr >> 16) not in {0, stat.S_IFDIR, stat.S_IFREG}
                    for entry in entries):
                raise ValueError(f"Artifact {artifact_id} contains duplicate or unsupported entries")
            destination.mkdir()
            archive.extractall(destination, entries)
        return path.stat().st_size


def recorded_stage_job(run_id, attempt, head_sha, name):
    for number in range(attempt, 0, -1):
        matching = [job for job in jobs_in_attempt(run_id, number, head_sha) if job["name"] == name]
        if matching:
            job = producer(matching, name)
            if not successful_job(job):
                raise ValueError(f"The most recent {name} producer did not succeed")
            return job
    raise ValueError(f"No {name} producer in this run")


def recorded_physics_stage(stage, rid, receipt, *, retained, allow_reused_objects=False):
    from native_host_stage import shipping_library

    run_id = int(os.environ["GITHUB_RUN_ID"])
    attempt = int(os.environ["GITHUB_RUN_ATTEMPT"])
    run = github_object(f"actions/runs/{run_id}/attempts/{attempt}")
    event = json.loads(Path(os.environ["GITHUB_EVENT_PATH"]).read_text())
    if event.get("action") == "checks_requested":
        event_name, head = "merge_group", event["merge_group"]["head_sha"]
    elif "pull_request" in event:
        event_name, head = "pull_request", event["pull_request"]["head"]["sha"]
    elif "after" in event:
        event_name, head = "push", event["after"]
    else:
        raise ValueError("Native producer lookup needs a pull request, merge group or push event")
    expected = {"id": run_id, "run_attempt": attempt, "head_sha": head,
                "path": f".github/workflows/{WORKFLOW}", "event": event_name}
    if not all(run.get(key) == value for key, value in expected.items()) or run["repository"]["full_name"] != REPO:
        raise ValueError("Native producer does not belong to the consuming Product CI run")
    name = "Scope" if retained else f"Build: native-{rid}"
    job = recorded_stage_job(run_id, attempt, run["head_sha"], name)
    rows = rows_for_job(job)
    artifact = logged_upload(job, rows, f"physics-retained-stage-{rid}" if retained else RID_ARTIFACTS[name])
    download_verified(artifact, stage)
    source = pack_source_identity(NATIVE)
    domains = domain_set(subprocess.check_output(
        [sys.executable, "-B", str(NATIVE_SCRIPTS / "check-native-abi.py"), "--list-domains"], text=True,
    ).strip())
    path = shipping_library(stage, rid, domains, source, NATIVE, same_run=not retained,
                            allow_reused_objects=allow_reused_objects)
    if retained:
        proof_artifact = logged_upload(job, rows, "physics-retained-stage-qualification")
        with tempfile.TemporaryDirectory(prefix=".qualification-", dir=receipt.parent) as temp:
            proof = Path(temp) / "proof"
            download_verified(proof_artifact, proof)
            shutil.copyfile(proof / f"{rid}.json", receipt)
        return path
    provenance = dict(repository=REPO, workflow=WORKFLOW, run=run_id, attempt=job["run_attempt"],
                      job=job["id"], artifact=artifact[0], archive_sha256=artifact[1])
    proof = qualification(rid, read_inventory(stage)[rid], source, provenance)
    receipt.write_text(json.dumps(proof, indent=2) + "\n")
    return path


def resolve_physics_stage(args, stage, *, retained):
    from native_host_stage import resolve_host

    try:
        return recorded_physics_stage(stage, args.rid, args.physics_qualification, retained=retained,
                                      allow_reused_objects=args.allow_reused_objects)
    except ArtifactUnavailable:
        if int(os.environ["GITHUB_RUN_ATTEMPT"]) <= 1:
            raise
    source = "retained" if retained else "current"
    print(f"native-stage: recorded {source} artifact unavailable on this retry, resolving by native tree.",
          file=sys.stderr)
    path = resolve_host(args, None, hosted_stage, StageUnavailable, GitHubTransientFailure)
    receipt = args.physics_qualification
    proof = json.loads(receipt.read_text())
    proof["recovered_from"] = source
    receipt.write_text(json.dumps(proof, indent=2) + "\n")
    return path


def matching_inventory(package, accepts):
    try:
        entries = read_inventory(package)
        origin = next(entry["source"] for entry in entries.values() if accepts(entry["source"]["native_inputs"]))
        return entries, origin
    except (*INVALID_INVENTORY, StopIteration):
        return None


def names_other_inputs(package, accepts):
    try:
        entries = read_inventory(package).values()
        return bool(entries) and not any(accepts(entry["source"]["native_inputs"]) for entry in entries)
    except INVALID_INVENTORY:
        return False


def check_stage(stage, domains, source):
    inventory = validate(stage, domains, set(LIBRARIES), source)
    require_fresh_objects(inventory, allow_carried=False)
    return stage


def immutable_stage_inputs(run, scratch, native_inputs, *, rid=None, native=NATIVE, provenance=None,
                           pinned_jobs=None, authenticate_upload=None, allow_reused_objects=False, refused=None,
                           whole_package=False, accepts=None, other_trees=None):
    matches = accepts or exactly(native_inputs)
    builds = {job: name for job, name in RID_ARTIFACTS.items() if rid is None or name == f"khaoz-native-stage-{rid}"}
    jobs = attempt_jobs(run) if pinned_jobs is None else pinned_jobs

    def unread(reason):
        if refused is not None:
            refused.append({"run": run["databaseId"], "reason": reason})

    # A successful run without a package job built no library.
    if pinned_jobs is None and jobs is not None and all(job["name"] != PACKAGE_JOB for job in jobs):
        if other_trees is not None:
            other_trees[run["databaseId"]] = None
        return None
    pack_job = producer(jobs, PACKAGE_JOB)
    build_jobs = {name: producer(jobs, job) for job, name in builds.items()}
    if pinned_jobs is None:
        for name in WORLD_DATA_JOBS:
            producer(jobs, name)
    rows = rows_for_job(pack_job)
    checkout = checkout_from_job(pack_job, rows)
    if not checkout or (run["event"] != "pull_request" and checkout != run["headSha"]):
        if pinned_jobs is not None:
            raise StageRefusal("SOURCE", "Product CI pack job checked out another commit",
                               job=pack_job["id"], expected=run["headSha"], actual=checkout)
        unread("The package job log does not name the checkout of the run")
        return None
    # A GPU test run asks twice about the same runs, so it reads the tree before it fetches a whole package.
    if accepts and not accepts(tree := checkout_identity(checkout, native)[0]["native_inputs"]):
        other_trees[run["databaseId"]] = tree
        return None
    package_artifact = logged_upload(pack_job, rows, PACKAGE_ARTIFACT)
    if authenticate_upload is not None:
        authenticate_upload(pack_job, PACKAGE_ARTIFACT, package_artifact)
    package = scratch / "package"
    download_verified(package_artifact, package)
    match = matching_inventory(package, matches)
    if match is None or not verified_checkout(run, match[1], checkout, native):
        if pinned_jobs is not None:
            entries = read_inventory(package)
            raise StageRefusal("SOURCE", "Product CI inventory does not describe the selected checkout",
                               job=pack_job["id"], artifact=package_artifact[0], expected=run["headSha"],
                               actual={rid: entry["source"] for rid, entry in entries.items()})
        if match is not None or not names_other_inputs(package, matches):
            unread("The package inventory does not describe the checkout of the run")
        return None

    if not allow_reused_objects:
        require_fresh_objects(match[0] if rid is None or whole_package else {rid: match[0][rid]},
                              allow_carried=rid is not None and not whole_package)
    parts = scratch / "parts"
    parts.mkdir()
    artifacts = {}
    artifact_jobs = {}
    used_ids = {package_artifact[0]}
    for name, job in build_jobs.items():
        artifact = logged_upload(job, rows_for_job(job), name)
        if authenticate_upload is not None:
            authenticate_upload(job, name, artifact)
        if artifact[0] in used_ids:
            raise ValueError("The same artifact ID names multiple native stage uploads")
        used_ids.add(artifact[0])
        artifacts[name] = artifact
        artifact_jobs[name] = job["id"]
        if rid is not None and provenance is not None:
            provenance.update(job=job["id"], artifact=artifact[0], archive_sha256=artifact[1])
    transport_bytes = {name: download_verified(artifact, parts / name) for name, artifact in artifacts.items()}
    print(f"native-stage: verified attempt {pack_job['run_attempt']} package {package_artifact} RID parts {artifacts}",
          file=sys.stderr)
    if provenance is not None:
        provenance.update(repository=REPO, workflow=WORKFLOW, run=run["databaseId"],
                          attempt=pack_job["run_attempt"],
                          rid_artifacts={name: {"id": artifact_id, "sha256": digest}
                                         for name, (artifact_id, digest) in artifacts.items()})
        if rid == "osx-arm64":
            provenance["package_archive"] = {"id": package_artifact[0], "sha256": package_artifact[1]}
        if pinned_jobs is not None:
            versions = re.findall(r"^KHAOZ_NATIVE_PACK_SDK=(\d+\.\d+\.\d+)$", "\n".join(rows), re.M)
            if len(versions) != 1:
                raise ValueError("Expected one SDK version from the pinned native pack job")
            provenance["pack_sdk"] = versions[0]
            provenance["package_archive"] = {"id": package_artifact[0], "sha256": package_artifact[1],
                                             "job": pack_job["id"]}
            for name, artifact in provenance["rid_artifacts"].items():
                artifact["job"] = artifact_jobs[name]
                artifact["bytes"] = transport_bytes[name]
    return match


def qualified_package(scratch, destination, rid, entry, origin):
    directory = scratch / "package"
    package = directory / "feed" / destination.name
    verify = runpy.run_path(str(NATIVE_SCRIPTS / "check-native-package.py"))["verify_receipt"]
    verify(package, directory / "receipt.json", origin)
    asset = f"runtimes/{rid}/native/{LIBRARIES[rid]}"
    with ZipFile(package) as archive:
        packaged = archive.read(asset)
    if len(packaged) != entry["library"]["size"] or hashlib.sha256(packaged).hexdigest() != entry["library"]["sha256"]:
        raise ValueError("The packaged image differs from the qualified RID stage")
    return package


def hosted_stage(cache, domains, source, *, rid=None, native=NATIVE, gpu_suite=None,
                 physics_qualification=None, gpu_package=None, gpu_product_run=None, gpu_run=None,
                 allow_reused_objects=False, candidates=None, tree=None, refused=None, accepts=None, other_trees=None):
    matches = accepts or exactly(source["native_inputs"])
    if gpu_product_run:
        run_id, branch = gpu_product_run
        runs = [{"databaseId": run_id, "headSha": source["commit"], "headBranch": branch,
                 "event": "workflow_dispatch"}]
    else:
        merged = merged_heads(matches, native)
        listed = successful_runs() if candidates is None else candidates
        runs = (run for run in listed if trusted_run(run, native)
                and producer_candidate(run, matches, native, merged)
                and gpu_run in (None, run["databaseId"]))
    for run in runs:
        run_id = run["databaseId"]
        cache.parent.mkdir(parents=True, exist_ok=True)
        with tempfile.TemporaryDirectory(prefix=".stage-", dir=cache.parent) as temp:
            scratch = Path(temp)
            try:
                provenance = {}
                match = immutable_stage_inputs(run, scratch, source["native_inputs"], rid=rid, native=native,
                                               provenance=provenance, allow_reused_objects=allow_reused_objects,
                                               refused=refused, whole_package=gpu_package is not None,
                                               accepts=accepts, other_trees=other_trees)
                if match is None:
                    continue
                inventory, origin = match
                if gpu_product_run and origin != source or tree and origin["tree"] != tree:
                    continue
                if rid is None:
                    stage = scratch / "verified"
                    merge = runpy.run_path(str(NATIVE_SCRIPTS / "check-stage.py"))["merge"]
                    merge(scratch / "parts", stage, domains, origin)
                    expected = inventory
                else:
                    stage = scratch / "parts" / f"khaoz-native-stage-{rid}"
                    validate(stage, domains, {rid}, origin, require_current_commit=True, native=native)
                    expected = {rid: inventory[rid]}
                if read_inventory(stage) != expected:
                    raise ValueError("RID parts differ from the Product CI package inventory")
                package = None
                if gpu_package:
                    if origin["tree"] != source["tree"]:
                        continue
                    package = qualified_package(scratch, gpu_package, rid, inventory[rid], origin)
                if rid is None:
                    check_stage(stage, domains, source)
            except (*INVALID_INVENTORY, BadZipFile, subprocess.CalledProcessError) as error:
                if isinstance(error, OSError) and error.errno in LOCAL_FAULTS:
                    raise
                # An expired artifact is a library that no longer exists, and one from a fork is never taken.
                if refused is not None and not isinstance(error, (ArtifactUnavailable, ForeignRun)):
                    refused.append({"run": run_id, "reason": str(error)})
                continue
            print(f"native-stage: using Product CI run https://github.com/{REPO}/actions/runs/{run_id}", file=sys.stderr)
            try:
                stage.rename(cache)
            except OSError:
                if not cache.is_dir():
                    raise
                cached = validate(cache, domains, {rid} if rid else set(LIBRARIES), source, native=native)
                if not allow_reused_objects:
                    require_fresh_objects(cached, allow_carried=rid is not None)
            if gpu_suite:
                suite_rid, output = gpu_suite
                if gpu_product_run:
                    provenance["branch"] = run["headBranch"]
                if package:
                    provenance["package"] = {"name": package.name, "sha256": sha256(package)}
                    shutil.copyfile(package, gpu_package)
                receipt = qualification(suite_rid, inventory[suite_rid], source, provenance)
                output.write_text(json.dumps(receipt, indent=2) + "\n")
            if physics_qualification:
                receipt = qualification(rid, inventory[rid], source, provenance)
                physics_qualification.write_text(json.dumps(receipt, indent=2) + "\n")
            return cache
    if gpu_product_run:
        raise StageUnavailable(f"Product CI run {run_id} cannot qualify {branch} at {source['commit']}.")
    if gpu_run:
        raise StageUnavailable(f"Product CI run {gpu_run} has no available stage for {source['native_inputs']}.")
    if gpu_package:
        raise StageUnavailable(f"No successful Product CI run has the requested package for tree {source['tree']}.")
    raise StageUnavailable(f"No successful Product CI run has an available stage for {source['native_inputs']}.")


def resolve(explicit, *, hosted_only=False, gpu_suite=None, rid=None, gpu_package=None, gpu_product_run=None,
            gpu_run=None, allow_reused_objects=False, gpu_test=None):
    source = pack_source_identity()
    domains = domain_set(subprocess.check_output(
        [sys.executable, "-B", str(NATIVE_SCRIPTS / "check-native-abi.py"), "--list-domains"], text=True,
    ).strip())
    if gpu_test:
        return gpu_test.find(domains, source, rid, NATIVE, gpu_suite[1])
    if hosted_only:
        destination = Path(tempfile.mkdtemp(prefix="verified-native-stage-")) / "stage"
        return hosted_stage(destination, domains, source, gpu_suite=gpu_suite, rid=rid,
                            gpu_package=gpu_package, gpu_product_run=gpu_product_run, gpu_run=gpu_run,
                            allow_reused_objects=allow_reused_objects)
    if explicit:
        return check_stage(Path(explicit).resolve(strict=True), domains, source)
    cache_home = Path(os.environ.get("XDG_CACHE_HOME") or Path.home() / ".cache")
    cache = cache_home.resolve() / "khaozengine/native-stage" / source["native_inputs"]
    if cache.exists() or cache.is_symlink():
        try:
            return check_stage(cache, domains, source)
        except INVALID_INVENTORY as error:
            raise ValueError(f"{error}. Remove the invalid cache entry at {cache} to resolve it again") from error
    return hosted_stage(cache, domains, source)


def dispatch_ref():
    """The ref the reader is on, or the branch of a pull request, whose merge ref GitHub cannot dispatch."""
    if os.environ.get("GITHUB_ACTIONS") == "true" and (
            ref := os.environ.get("GITHUB_HEAD_REF") or os.environ.get("GITHUB_REF_NAME")):
        return ref
    branch = subprocess.run([*git_command(NATIVE), "symbolic-ref", "--short", "-q", "HEAD"], capture_output=True, text=True)
    return branch.stdout.strip() or "<branch>"


def gpu_test_library(parser, args, explicit, gpu_suite):
    """The looser rules of a GPU run that somebody started by hand, or None. A package never gets them."""
    if args.gpu_test_run is None and args.gpu_test_inputs is None:
        return None
    if not started_by_hand():
        parser.error("Only a cross-platform-gpu run that was started by hand may use the GPU test options")
    if args.gpu_test_run and args.gpu_test_inputs or not args.allow_reused_objects:
        parser.error("The GPU test options exclude each other and require --allow-reused-objects")
    if (args.gpu_suite_package or args.gpu_suite_product_run or args.gpu_suite_run or args.physics_qualification
            or args.current_physics_stage or args.retained_physics_stage or args.same_run_stage or args.checkout
            or args.allow_ci_build or args.allow_local_build):
        parser.error("The GPU test options take no package, pinned run, recorded stage, other checkout or build")
    if args.gpu_test_inputs and not (args.host and explicit):
        parser.error("--gpu-test-inputs requires --host and KHAOZ_NATIVE_STAGE")
    if args.gpu_test_run and (explicit or not (args.host and args.rid or args.single_rid and gpu_suite)):
        parser.error("--gpu-test-run requires a host RID or a single qualified GPU stage, and no KHAOZ_NATIVE_STAGE")
    return GpuTestLibrary(globals(), args.gpu_test_run, args.gpu_test_inputs)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--hosted-only", action="store_true", help="Resolve a fresh same-repository Product CI stage")
    mode.add_argument("--explicit-only", action="store_true", help="Require KHAOZ_NATIVE_STAGE")
    mode.add_argument("--host", action="store_true", help="Resolve the verified library directory for one RID")
    parser.add_argument("--rid", help="Resolve this RID instead of detecting the host")
    parser.add_argument("--checkout", type=Path, help="Verify the stage against this checkout's committed native inputs")
    parser.add_argument("--same-run-stage", type=Path, help="Validate an artifact from this build commit")
    parser.add_argument("--world-data", action="store_true", help="Require the worlddata domain for host tests")
    parser.add_argument("--render", action="store_true", help="Require the render domain for host tests")
    parser.add_argument("--allow-reused-objects", action="store_true",
                        help="Allow host and GPU suite tests to use reused objects or a legacy inventory")
    parser.add_argument("--allow-ci-build", action="store_true", help="Qualify the current runner's library on a hosted miss")
    recorded = parser.add_mutually_exclusive_group()
    recorded.add_argument("--current-physics-stage", type=Path, help="Download this Product CI run's own stage")
    recorded.add_argument("--retained-physics-stage", type=Path, help="Download this Product CI run's retained stage")
    parser.add_argument("--physics-qualification", type=Path, help="Write the producer qualification for a host stage")
    parser.add_argument("--allow-local-build", action="store_true",
                        help="Build locally on a hosted miss, using the native gate's dev preset with --allow-reused-objects")
    parser.add_argument("--gpu-suite-rid", choices=LIBRARIES)
    parser.add_argument("--gpu-suite-qualification", type=Path)
    parser.add_argument("--single-rid", action="store_true", help="Download only the GPU suite's verified RID part")
    parser.add_argument("--gpu-suite-package", type=Path, help="Keep the matching verified Native nupkg at this path")
    parser.add_argument("--gpu-suite-product-run", nargs=2, metavar=("RUN_ID", "BRANCH"),
                        help="Require this successful Product CI dispatch and exact checkout")
    parser.add_argument("--gpu-suite-run", type=int, metavar="RUN_ID",
                        help="Take the stage from this successful Product CI run with the checkout's native inputs")
    parser.add_argument("--gpu-test-run", type=Path, metavar="STEP_OUTPUT",
                        help="In a GPU run started by hand, also take a library with the same compile inputs or from a "
                             "run that still works, and add its source and native tree to the step's outputs")
    parser.add_argument("--gpu-test-inputs", metavar="TREE",
                        help="Check KHAOZ_NATIVE_STAGE against the native tree that the stage job of this GPU run recorded")
    parser.add_argument("--gpu-test-qualification", type=Path, help="Write the producer proof for a GPU test host stage")
    args = parser.parse_args()
    stage = args.current_physics_stage or args.retained_physics_stage
    if (args.rid or args.checkout or args.same_run_stage or args.allow_local_build or args.physics_qualification
            or args.allow_ci_build or args.world_data or args.render or stage) and not args.host:
        parser.error("Host options require --host")
    if args.physics_qualification and (not args.rid or args.checkout or args.same_run_stage):
        parser.error("Physics qualification requires the consumer checkout and its explicit RID")
    if args.gpu_test_qualification and not (args.gpu_test_run and args.host and args.rid):
        parser.error("GPU test host qualification requires --gpu-test-run, --host and --rid")
    if stage and not args.physics_qualification:
        parser.error("The recorded Product CI physics stage requires a qualification output")
    if bool(args.gpu_suite_rid) != bool(args.gpu_suite_qualification) or args.gpu_suite_rid and not args.hosted_only:
        parser.error("GPU suite qualification requires its RID, output path and --hosted-only")
    gpu_suite = (args.gpu_suite_rid, args.gpu_suite_qualification) if args.gpu_suite_rid else None
    if args.allow_reused_objects and not (
            args.host or (gpu_suite and not args.gpu_suite_package and not args.gpu_suite_product_run)):
        parser.error("--allow-reused-objects requires a host or a GPU test stage without a packed package or Product CI pin")
    if args.single_rid and gpu_suite is None:
        parser.error("--single-rid requires GPU suite qualification")
    if args.gpu_suite_package and (not args.single_rid or args.gpu_suite_rid != "osx-arm64"):
        parser.error("The GPU package output requires a single qualified osx-arm64 stage")
    if args.gpu_suite_run and (not args.single_rid or args.gpu_suite_product_run):
        parser.error("--gpu-suite-run requires a single qualified GPU stage and no --gpu-suite-product-run")
    gpu_product_run = None
    if args.gpu_suite_product_run:
        run_id, branch = args.gpu_suite_product_run
        if not args.single_rid or not re.fullmatch(r"[1-9][0-9]{0,19}", run_id) or not branch:
            parser.error("A Product CI run requires a run ID, branch and single qualified GPU stage")
        gpu_product_run = (int(run_id), branch)
    explicit = os.environ.get("KHAOZ_NATIVE_STAGE")
    gpu_test = gpu_test_library(parser, args, explicit, gpu_suite)
    if args.physics_qualification and (explicit or args.allow_local_build or args.allow_ci_build):
        parser.error("Physics qualification requires a Product CI stage")
    if args.explicit_only and not explicit:
        print("native-stage: set KHAOZ_NATIVE_STAGE to a verified four-RID stage.", file=sys.stderr)
        return 20
    try:
        if args.host:
            from native_host_stage import HostStageRefusal, resolve_host

            try:
                library = (resolve_physics_stage(args, stage, retained=args.retained_physics_stage is not None)
                           if stage else resolve_host(args, explicit, hosted_stage, StageUnavailable,
                                                     GitHubTransientFailure, gpu_test))
                print(library.as_posix())
            except HostStageRefusal as error:
                if error.code == 22:
                    raise StageUnavailable(str(error)) from error
                print(f"native-stage: {error}", file=sys.stderr)
                return error.code
        else:
            stage = resolve(explicit, hosted_only=args.hosted_only, gpu_suite=gpu_suite,
                            rid=args.gpu_suite_rid if args.single_rid else None, gpu_package=args.gpu_suite_package,
                            gpu_product_run=gpu_product_run, gpu_run=args.gpu_suite_run,
                            allow_reused_objects=args.allow_reused_objects, gpu_test=gpu_test)
            print(stage.as_posix())
    except GitHubTransientFailure as error:
        print(f"native-stage: {error}", file=sys.stderr)
        return 26
    except StageUnavailable as error:
        print(f"native-stage: {error}", file=sys.stderr)
        if args.allow_reused_objects or args.gpu_suite_rid:
            print(f"Dispatch Product CI ({WORKFLOW}) on the ref to regenerate the four-RID stage.", file=sys.stderr)
        else:
            # A branch name can hold what a shell would run.
            dispatch = f"gh workflow run {WORKFLOW} --ref {shlex.quote(dispatch_ref())}"
            print(f"Make a library from nothing with: {dispatch} -f native-library=true\n"
                  f"If that run is red on a byte difference, run: {dispatch}", file=sys.stderr)
        return 22
    except (*INVALID_INVENTORY, subprocess.CalledProcessError) as error:
        print(f"native-stage: refused: {error}", file=sys.stderr)
        if isinstance(error, StageRefusal) and error.reason in {"KHAOZ_STAGE_REUSED_OBJECTS", "KHAOZ_STAGE_CARRIED_STAGE"}:
            print(f"Make a library from nothing with: gh workflow run {WORKFLOW} --ref "
                  f"{shlex.quote(dispatch_ref())} -f native-library=true", file=sys.stderr)
        else:
            print(f"Select a verified stage or dispatch Product CI ({WORKFLOW}) on the ref.", file=sys.stderr)
        return 21
    return 0


if __name__ == "__main__":
    sys.exit(main())
