#!/usr/bin/env python3
"""Resolve a verified four-RID stage for the current packing tree."""

import argparse
from datetime import datetime, timedelta, timezone
import json
import os
from pathlib import Path
import re
import runpy
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[1]
NATIVE_SCRIPTS = ROOT / "native/scripts"
sys.path.insert(0, str(NATIVE_SCRIPTS))
from native_source import git_command, pack_source_identity
from native_stage import LIBRARIES, domain_set, read_inventory, validate

REPO = "APKiwiOrg/KhaozEngine"
WORKFLOW = "product-ci.yml"
INVALID_INVENTORY = (OSError, ValueError, TypeError, KeyError, AttributeError)


class StageUnavailable(Exception):
    pass


def successful_runs():
    # Product CI retains the stage for seven days. Include a day for the run to finish.
    since = datetime.now(timezone.utc).date() - timedelta(days=8)
    try:
        raw = subprocess.check_output([
            "gh", "run", "list", "--repo", REPO, "--workflow", WORKFLOW, "--status", "success",
            "--created", f">={since}", "--limit", "1000", "--json", "databaseId,createdAt,event,headSha",
        ], text=True)
        return sorted(json.loads(raw), key=lambda run: (run["createdAt"], run["databaseId"]), reverse=True)
    except (*INVALID_INVENTORY, subprocess.CalledProcessError) as error:
        raise StageUnavailable(f"Could not list successful Product CI runs: {error}") from error


def trusted_run(run):
    if run["event"] in {"push", "schedule", "workflow_dispatch"}:
        return True
    head = run.get("headSha", "")
    if run["event"] != "pull_request" or not re.fullmatch(r"[0-9a-f]{40}", head):
        return False

    # A public pull request can change the workflow that produces its artifacts.
    git = git_command(ROOT / "native")
    if subprocess.run([*git, "merge-base", "--is-ancestor", head, "HEAD"], stderr=subprocess.DEVNULL).returncode == 0:
        return True
    origin = subprocess.run([*git, "config", "--get", "remote.origin.url"], capture_output=True, text=True)
    if origin.stdout.strip().removesuffix(".git") not in {f"https://github.com/{REPO}", f"git@github.com:{REPO}"}:
        return False
    refs = subprocess.run([
        *git, "for-each-ref", "--contains", head, "--format=%(refname)", "refs/remotes/origin",
    ], capture_output=True, text=True)
    return refs.returncode == 0 and bool(refs.stdout.strip())


def github_object(path):
    return json.loads(subprocess.check_output(["gh", "api", f"repos/{REPO}/{path}"], text=True))


def checkout_identity(commit):
    git = git_command(ROOT / "native")
    local = subprocess.run([*git, "rev-parse", "--verify", f"{commit}^{{tree}}"],
                           capture_output=True, text=True)
    if local.returncode == 0:
        tree = local.stdout.strip()
        native = subprocess.check_output([*git, "rev-parse", "--verify", f"{commit}:native"], text=True).strip()
        parents = subprocess.check_output([*git, "show", "-s", "--format=%P", commit], text=True).split()
    else:
        entry = github_object(f"git/commits/{commit}")
        if entry["sha"] != commit:
            raise ValueError("GitHub returned a different checkout commit")
        tree = entry["tree"]["sha"]
        parents = [parent["sha"] for parent in entry["parents"]]
        children = github_object(f"git/trees/{tree}")["tree"]
        native, = [item["sha"] for item in children if item["path"] == "native" and item["type"] == "tree"]
    return {"commit": commit, "tree": tree, "native_inputs": native}, parents


def github_text(path):
    # Job logs contain runner escape sequences. They are parsed without displaying them.
    return subprocess.check_output(["gh", "api", "--allow-escape-sequences", f"repos/{REPO}/{path}"], text=True)


def checkout_log_sha(log, checkout_step, next_step):
    rows = []
    for line in log.splitlines():
        record = re.fullmatch(r"\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d+)?Z (.*)", line)
        if record:
            rows.append(record[1])
    starts = [index for index, row in enumerate(rows) if row == f"##[group]{checkout_step}"]
    if len(starts) != 1:
        return None
    start = starts[0]
    end = next((index for index in range(start + 1, len(rows)) if rows[index].startswith("##[group]Run ")), None)
    if end is None or rows[end] != f"##[group]{next_step}":
        return None
    checkout = rows[start + 1:end]
    if f"Syncing repository: {REPO}" not in checkout:
        return None
    values = [checkout[index + 1] for index in range(len(checkout) - 1)
              if checkout[index] == "[command]/usr/bin/git log -1 --format=%H"]
    if len(values) == 1 and re.fullmatch(r"[0-9a-f]{40}", values[0]):
        return values[0]
    return None


def matches_run(metadata, run):
    expected = {"id": run["databaseId"], "head_sha": run["headSha"], "event": "pull_request",
                "path": f".github/workflows/{WORKFLOW}", "status": "completed", "conclusion": "success"}
    return all(metadata.get(key) == value for key, value in expected.items())


def pull_request_checkout(run):
    run_id = run["databaseId"]
    if type(run_id) is not int or run_id <= 0:
        return None
    path = f"actions/runs/{run_id}"
    info = github_object(path)
    attempt = info.get("run_attempt")
    if not matches_run(info, run) or type(attempt) is not int or attempt <= 0:
        return None

    attempt_path = f"{path}/attempts/{attempt}"
    selected = github_object(attempt_path)
    if not matches_run(selected, run) or selected.get("run_attempt") != attempt:
        return None
    listing = github_object(f"{attempt_path}/jobs?per_page=100")
    if listing["total_count"] != len(listing["jobs"]):
        return None
    package_jobs = [job for job in listing["jobs"] if job["name"] == "Package: native"]
    if len(package_jobs) != 1:
        return None
    job = package_jobs[0]
    expected = {"run_id": run_id, "run_attempt": attempt, "head_sha": run["headSha"],
                "status": "completed", "conclusion": "success"}
    if any(job.get(key) != value for key, value in expected.items()):
        return None
    job_id = job.get("id")
    if type(job_id) is not int or job_id <= 0:
        return None

    checkout = [step for step in job["steps"] if step["number"] == 2]
    following = [step for step in job["steps"] if step["number"] == 3]
    if len(checkout) != 1 or len(following) != 1:
        return None
    step = checkout[0]
    if (step["status"] != "completed" or step["conclusion"] != "success"
            or not re.fullmatch(r"Run actions/checkout@[0-9a-f]{40}", step["name"])
            or not re.fullmatch(r"Run actions/setup-dotnet@[0-9a-f]{40}", following[0]["name"])):
        return None
    return checkout_log_sha(github_text(f"actions/jobs/{job_id}/logs"), step["name"], following[0]["name"])


def verified_checkout(run, origin):
    commit = origin["commit"]
    head = run.get("headSha", "")
    if not all(re.fullmatch(r"[0-9a-f]{40}", value) for value in (commit, head)):
        return False
    pull_request = run["event"] == "pull_request"
    expected = pull_request_checkout(run) if pull_request else head
    if commit != expected:
        return False
    actual, parents = checkout_identity(commit)
    return origin == actual and (not pull_request or (len(parents) == 2 and head in parents))


def download(run_id, selector, artifact, destination):
    destination.mkdir()
    return subprocess.run([
        "gh", "run", "download", str(run_id), "--repo", REPO,
        selector, artifact, "--dir", str(destination),
    ], stdout=subprocess.DEVNULL, stderr=subprocess.PIPE, text=True)


def matching_inventory(package, native_inputs):
    try:
        entries = read_inventory(package)
        origin = next(entry["source"] for entry in entries.values()
                      if entry["source"]["native_inputs"] == native_inputs)
        return entries, origin
    except (*INVALID_INVENTORY, StopIteration):
        return None


def check_stage(stage, domains, source):
    validate(stage, domains, set(LIBRARIES), source)
    return stage


def hosted_stage(cache, domains, source):
    for run in successful_runs():
        if not trusted_run(run):
            continue
        run_id = run["databaseId"]
        cache.parent.mkdir(parents=True, exist_ok=True)
        with tempfile.TemporaryDirectory(prefix=".stage-", dir=cache.parent) as temp:
            scratch = Path(temp)
            package = scratch / "package"
            if download(run_id, "--name", "khaoz-native-package", package).returncode:
                continue
            match = matching_inventory(package, source["native_inputs"])
            if match is None:
                continue
            inventory, origin = match
            try:
                if not verified_checkout(run, origin):
                    continue
            except (*INVALID_INVENTORY, subprocess.CalledProcessError):
                continue
            print(f"native-stage: using Product CI run https://github.com/{REPO}/actions/runs/{run_id}", file=sys.stderr)
            parts = scratch / "parts"
            result = download(run_id, "--pattern", "khaoz-native-stage-*", parts)
            if result.returncode:
                raise StageUnavailable(f"Could not download the matching RID parts: {result.stderr.strip()}")
            stage = scratch / "verified"
            merge = runpy.run_path(str(NATIVE_SCRIPTS / "check-stage.py"))["merge"]
            merge(parts, stage, domains, origin)
            if read_inventory(stage) != inventory:
                raise ValueError("RID parts differ from the Product CI package inventory")
            check_stage(stage, domains, source)
            try:
                stage.rename(cache)
            except OSError:
                if not cache.is_dir():
                    raise
                check_stage(cache, domains, source)
            return cache
    raise StageUnavailable(f"No successful Product CI run has an available stage for {source['native_inputs']}.")


def resolve(explicit):
    source = pack_source_identity()
    domains = domain_set(subprocess.check_output(
        [sys.executable, "-B", str(NATIVE_SCRIPTS / "check-native-abi.py"), "--list-domains"], text=True,
    ).strip())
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


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--explicit-only", action="store_true", help="Require KHAOZ_NATIVE_STAGE")
    args = parser.parse_args()
    explicit = os.environ.get("KHAOZ_NATIVE_STAGE")
    if args.explicit_only and not explicit:
        print("native-stage: set KHAOZ_NATIVE_STAGE to a verified four-RID stage.", file=sys.stderr)
        return 20
    try:
        print(resolve(explicit))
    except StageUnavailable as error:
        print(f"native-stage: {error}", file=sys.stderr)
        print(f"Dispatch Product CI ({WORKFLOW}) on the ref to regenerate the four-RID stage.", file=sys.stderr)
        return 22
    except (*INVALID_INVENTORY, subprocess.CalledProcessError) as error:
        print(f"native-stage: refused: {error}", file=sys.stderr)
        print(f"Select a verified stage or dispatch Product CI ({WORKFLOW}) on the ref.", file=sys.stderr)
        return 21
    return 0


if __name__ == "__main__":
    sys.exit(main())
