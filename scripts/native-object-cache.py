#!/usr/bin/env python3
"""Decide what a Product CI run may reuse and take over of the native builds, and what main may save of them."""

import argparse
from datetime import datetime, timedelta, timezone
from functools import cache
from importlib import import_module
import json
import os
from pathlib import Path
import re
import runpy
import shutil
import subprocess
import sys
import tempfile
from urllib.parse import quote
from zipfile import BadZipFile

RESOLVER = runpy.run_path(str(Path(__file__).with_name("resolve-native-stage.py")))
from native_object_policy import (CACHE_ENTRIES, CLEAN_TITLE, COMPARE_JOB, FILL_RECORD, LANDING_RIDS, LIBRARY_RUNS,
                                  MAC_RID, NO_PARTNER_STEP, REUSE_EVENTS, SAVED_STATUSES, STORE_JOBS, STORED_RIDS, SWITCH_LABEL,
                                  TAKEOVER_RIDS, WINDOWS_RID, byte_check_passed, cache_prefix, library_runs, store_artifacts,
                                  store_key, switched_off)
from native_source import NATIVE, git_command, pack_source_identity
from native_object_cache import mac_cache_digest
from native_stage import (domain_set, inventory_files, object_reuse_count, read_inventory, require_fresh_objects, sha256, validate,
                          write_inventory)

REPO = RESOLVER["REPO"]
STORES = import_module("compare-object-stores")
StageUnavailable = RESOLVER["StageUnavailable"]
MAC_RECEIPT_MAX_BYTES = 256 * 1024
MAC_OBJECT_ROW = re.compile(r"([0-9a-f]{64})  ((?:[A-Za-z0-9_.+-]+/)*[A-Za-z0-9_.+-]+\.(?:o|pch))")


def shipping_domains():
    return domain_set(subprocess.check_output(
        [sys.executable, "-B", str(NATIVE / "scripts/check-native-abi.py"), "--list-domains"], text=True,
    ).strip())


def summarize(text):
    print(text, file=sys.stderr)
    if path := os.environ.get("GITHUB_STEP_SUMMARY"):
        with open(path, "a", encoding="utf-8") as stream:
            stream.write(text + "\n")


def run_url(run):
    return f"https://github.com/{REPO}/actions/runs/{run}"


def output(name, value):
    print(f"{name}={value if isinstance(value, str) else json.dumps(value, separators=(',', ':'))}")


@cache
def library_listing():
    return RESOLVER["github_object"](LIBRARY_RUNS)


@cache
def library_jobs(run_id, attempt, head):
    return RESOLVER["jobs_in_attempt"](run_id, attempt, head)


def confirmed_rids():
    """The platforms that the newest library run of main found nothing wrong with. Without any there is no cache."""
    listing = library_listing()
    for run in library_runs(listing["workflow_runs"], REPO):
        if run["status"] != "completed":
            # A rerun takes back the verdict of its run, and an older green run must not stand in for it.
            if run["run_attempt"] > 1:
                return set()
            continue
        jobs = library_jobs(run["id"], run["run_attempt"], run["head_sha"])
        # A run that a newer one replaced while it waited has no job and judged nothing.
        if not jobs and run["conclusion"] == "cancelled" and run["run_attempt"] == 1:
            continue
        return {rid for rid in STORED_RIDS if byte_check_passed(jobs, rid, run["conclusion"])}
    if listing["total_count"] > len(listing["workflow_runs"]):
        raise ValueError("The newest library run is older than the listed runs")
    return set(STORED_RIDS)


def mac_comparison(run, attempt):
    """The status and age of the finished comparison of one attempt."""
    for job in library_jobs(run["id"], attempt, run["head_sha"]):
        if job["name"] != COMPARE_JOB + MAC_RID or job["conclusion"] not in {"success", "failure"}:
            continue
        steps = {step["name"] for step in job["steps"] if step["conclusion"] == "success"}
        if NO_PARTNER_STEP in steps:
            continue
        status = ("equal" if job["conclusion"] == "success" else
                  "different" if "Record a Mac object difference" in steps else "unreadable")
        return status, datetime.now(timezone.utc) - datetime.fromisoformat(job["completed_at"])
    return None, None


def mac_comparisons():
    for run in library_runs(library_listing()["workflow_runs"], REPO):
        if run["display_title"] != CLEAN_TITLE:
            continue
        last = run["run_attempt"]
        if run["status"] != "completed":
            # A rerun takes back the verdict of its run, and an older equal one must not stand in for it.
            if last > 1:
                yield run, "open", None
            continue
        for attempt in range(last, 0, -1):
            status, age = mac_comparison(run, attempt)
            # Of a cancelled run or a replaced attempt only a red comparison counts.
            if status and (status != "equal" or attempt == last and run["conclusion"] != "cancelled"):
                yield run, status, age
                break


def mac_verdict():
    red = None
    for run, status, age in mac_comparisons():
        if status == "equal":
            return run, age, red
        red = red or (run, status)
    return None, None, red


def mac_reuse_refusal(passing, age, red):
    if red:
        run, status = red
        return f"[Product CI]({run_url(run['id'])}) {'is being rerun' if status == 'open' else 'had a red Mac comparison'}"
    if passing is None:
        return "no equal Mac comparison"
    if age > timedelta(days=7):
        return "the last equal comparison is more than seven days old"


def mac_night(args):
    if args.report:
        passing, age, red = mac_verdict()
        last = f"[Product CI]({run_url(passing['id'])}), {age.total_seconds() / 86400:.1f} days old" if passing else "none"
        reason = mac_reuse_refusal(passing, age, red)
        if MAC_RID in read_switch_issues():
            reason = f"{reason}; the Mac switch issue is open" if reason else "the Mac switch issue is open"
        summarize(f"Last passing Mac object comparison: {last}. Reuse {'off: ' + reason if reason else 'on'}.")
        landing = native_landing()
        runs = RESOLVER["github_object"](f"actions/workflows/native-library.yml/runs?head_sha={landing}&event=push&branch=main")
        keys = RESOLVER["github_object"](f"actions/caches?key={cache_prefix(MAC_RID)}&ref=refs/heads/main")
        if not {str(run['id']) for run in runs['workflow_runs']} & {entry['key'].rsplit('-', 1)[-1] for entry in keys['actions_caches']}:
            summarize(f"::warning::The newest native landing {landing[:12]} has no Mac object cache entry.")
        return
    run, status, age = next((found for found in mac_comparisons() if found[1] != "open"), (None, None, None))
    # The artifacts of a landing live seven days, so an equal comparison is refreshed while its partner still exists.
    output("build", status in {None, "unreadable"} or status == "equal" and age > timedelta(days=4)
           or RESOLVER["checkout_identity"](run["head_sha"])[0]["native_inputs"] != pack_source_identity()["native_inputs"])


def foreign_refs():
    """The refs with an object cache entry that GitHub restores in this run before one of main."""
    refs = {os.environ["GITHUB_REF"]}
    if base := os.environ.get("GITHUB_BASE_REF"):
        refs.add(f"refs/heads/{base}")
    return sorted(ref for ref in refs - {"refs/heads/main"}
                  if RESOLVER["github_object"](CACHE_ENTRIES + quote(ref))["total_count"])


def read_switch_issues():
    return switched_off(RESOLVER["github_object"](f"issues?labels={SWITCH_LABEL}&state=open&per_page=100"))


def switch(_args):
    off = set(STORED_RIDS)
    mac_reuse = False
    if os.environ["GITHUB_EVENT_NAME"] in REUSE_EVENTS:
        try:
            issues = read_switch_issues()
            unconfirmed = set(STORED_RIDS) - confirmed_rids()
            if unconfirmed:
                summarize(f"The newest library run on main did not confirm {', '.join(sorted(unconfirmed))}, "
                          "so it compiles everything.")
            foreign = foreign_refs()
            if foreign:
                summarize(f"Main did not save the object cache entries of {', '.join(foreign)}, so this run compiles "
                          "everything until they are deleted.")
            off = set(STORED_RIDS) if foreign else issues | unconfirmed
        except Exception as error:  # Any doubt about the switch compiles everything.
            summarize(f"The object cache switch could not be read, so this run compiles everything: {error}")
        else:
            if not foreign and MAC_RID not in issues:
                try:
                    mac_reuse = mac_reuse_refusal(*mac_verdict()) is None
                except (*RESOLVER["INVALID_INVENTORY"], RESOLVER["GitHubTransientFailure"],
                        subprocess.CalledProcessError) as error:
                    summarize(f"The Mac object verdict could not be read: {error}")
    output("reuse", [rid for rid in STORED_RIDS if rid not in off])
    output("mac-reuse", mac_reuse)
    output("hash", os.environ["IMAGE_HASH"])


def hosted_stage(cache, domains, source, rid, proof, candidates, **options):
    """A stage of one platform from the candidate runs that the resolver accepts, with its producer record."""
    stage = RESOLVER["hosted_stage"](cache, domains, source, rid=rid, physics_qualification=proof,
                                     candidates=candidates, **options)
    return stage, json.loads(proof.read_text(encoding="utf-8"))


def differing_files(fresh, partner, rid):
    listed = [inventory_files(rid, read_inventory(stage)[rid]) for stage in (fresh, partner)]
    return sorted(path for path in listed[0].keys() | listed[1].keys()
                  if path not in listed[0] or path not in listed[1] or sha256(fresh / path) != sha256(partner / path))


def mac_objects(folder, source, reused):
    receipt, manifest = (folder / name for name in ("qualified-build.json", "shipping-objects.txt"))
    if receipt.stat().st_size > MAC_RECEIPT_MAX_BYTES or manifest.stat().st_size > 2 * 1024 * 1024:
        raise ValueError("Mac object evidence is too large")
    record = json.loads(receipt.read_text())
    if record["rid"] != MAC_RID or record["source"] != source or object_reuse_count(MAC_RID, record) != reused:
        raise ValueError("Mac build receipt differs from the qualified stage")
    toolchain = record["mac_toolchain"]
    for field, pattern in (("digest", r"[0-9a-f]{64}"), ("compiler", r"[A-Za-z0-9 .()+/-]{1,160}"),
                           ("sdk", r"[A-Za-z0-9 .()+/-]{1,160}")):
        if not re.fullmatch(pattern, toolchain[field]):
            raise ValueError("Invalid Mac toolchain")
    objects = {}
    for line in manifest.read_text().splitlines():
        match = MAC_OBJECT_ROW.fullmatch(line)
        if not match or ".." in match[2] or "." in match[2].split("/") or match[2] in objects:
            raise ValueError("Invalid Mac object digest list")
        objects[match[2]] = match[1]
    objects = {path: digest for path, digest in objects.items() if path.endswith(".o")}
    if not objects:
        raise ValueError("Mac object digest list contains no shipping objects")
    return toolchain, objects


def mac_upload(folder, record, name, *, request_seconds=60):
    producer = record["producer"]
    job = RESOLVER["github_object"](f"actions/jobs/{producer['job']}")
    if (job["id"], job["run_id"], job["name"], job["conclusion"]) != (
            producer["job"], producer["run"], f"Build: native-{MAC_RID}", "success"):
        raise ValueError("Mac artifact does not come from the qualified stage job")
    upload = RESOLVER["logged_upload"](job, RESOLVER["rows_for_job"](job), name)
    return RESOLVER["download_verified"](upload, folder, request_seconds=request_seconds)


def mac_differences(folder, fresh, record):
    mac_upload(folder, record, f"native-results-{MAC_RID}")
    toolchain, objects = mac_objects(folder, record["producer_source"], record["reused_objects"])
    clean, expected = fresh
    if clean["digest"] != toolchain["digest"]:
        summarize(f"Mac toolchains differ: clean {clean['compiler']} with {clean['sdk']} ({clean['digest'][:12]}), "
                  f"landing {toolchain['compiler']} with {toolchain['sdk']} ({toolchain['digest'][:12]}).")
        return None
    return sorted(f"objects/{MAC_RID}/{path}" for path in objects.keys() | expected.keys()
                  if objects.get(path) != expected.get(path))[:32]


def commit_and_parents(commit):
    return set(subprocess.check_output([*git_command(NATIVE), "rev-list", "--parents", "-n", "1", commit],
                                       text=True).split())


def native_landing():
    # HEAD can be a later commit that left native/ alone. A merge names main before it first, then its pull request.
    return subprocess.check_output([*git_command(NATIVE), "rev-list", "--first-parent", "-n", "1", "HEAD", "--", "native"],
                                   text=True).strip()


def landing_heads():
    """The heads of the runs that tested the landing of these native inputs."""
    commit, *parents = subprocess.check_output([*git_command(NATIVE), "rev-list", "--parents", "-n", "1", native_landing()],
                                              text=True).split()
    return {commit, *parents[1:]}


def rerun_runs(heads, listed):
    """The runs with these heads that a rerun took out of the listed ones, whose library may have landed."""
    since = RESOLVER["run_window_start"]().isoformat()
    for head in sorted(heads):
        listing = RESOLVER["github_object"](
            f"actions/workflows/{RESOLVER['WORKFLOW']}/runs?head_sha={head}&per_page=100")
        for run in listing["workflow_runs"]:
            if run["event"] not in REUSE_EVENTS or run["id"] in listed or run["created_at"] < since:
                continue
            attempts = (RESOLVER["github_object"](f"actions/runs/{run['id']}/attempts/{number}")
                        for number in range(1, run["run_attempt"]))
            if any(attempt["conclusion"] == "success" for attempt in attempts):
                yield {"run": run["id"], "reason": "It was rerun after it had passed"}


def library_of(runs, folder, domains, source, rid, refused):
    """The library of the newest of these runs that holds one, with its record. An unreadable run joins the refused."""
    folder = Path(tempfile.mkdtemp(dir=folder))
    try:
        return hosted_stage(folder / "stage", domains, source, rid, folder / "partner.json", runs,
                            allow_reused_objects=True, refused=refused)
    except StageUnavailable:
        return None
    except RESOLVER["GitHubTransientFailure"] as error:
        refused.append({"run": None, "reason": str(error)})
        return None


def compare(args):
    rid = args.rid
    source = pack_source_identity()
    domains = shipping_domains()
    fresh = args.stage.resolve(strict=True)
    require_fresh_objects(validate(fresh, domains, {rid}, source, require_current_commit=True))
    clean_objects = mac_objects(args.results, source, 0) if rid == MAC_RID else None
    # A listing that fails raises here, so it never reads as a run without a partner.
    runs = [run for run in RESOLVER["successful_runs"]() if run["event"] in REUSE_EVENTS]
    heads = landing_heads()
    landing = [run for run in runs if run["headSha"] in heads]
    others = [run for run in runs if run["headSha"] not in heads]
    finding = {"rid": rid, "status": "no-partner", "commit": source["commit"], "differences": [], "partner": None,
               "key": None, "artifacts": None}
    refused, compared = [], []
    with tempfile.TemporaryDirectory() as temp:
        # Another pull request can have built the same inputs, so a run beside the landing never speaks for it.
        libraries = [library_of([run], temp, domains, source, rid, refused) for run in landing]
        refused.extend(rerun_runs(heads, {run["databaseId"] for run in runs}))
        stands_in = not any(libraries) and not refused
        on_main = os.environ["GITHUB_REF"] == "refs/heads/main"
        if stands_in and on_main and rid != MAC_RID:
            libraries = [library_of(others, temp, domains, source, rid, refused)]
        for stage, record in filter(None, libraries):
            producer, reused = record["producer"], record["reused_objects"] or 0
            try:
                differences = (mac_differences(stage.parent / "results", clean_objects, record) if rid == MAC_RID
                               else differing_files(fresh, stage, rid))
            except RESOLVER["ArtifactUnavailable"]:
                continue
            except (*RESOLVER["INVALID_INVENTORY"], BadZipFile, RESOLVER["GitHubTransientFailure"],
                    subprocess.CalledProcessError) as error:
                refused.append({"run": producer["run"], "reason": str(error)})
                continue
            if differences is None:
                continue
            compared.append((differences, {
                "run": producer["run"], "attempt": producer["attempt"], "commit": record["producer_source"]["commit"],
                "reused_objects": reused}))
            verdict = f"differs in {', '.join(differences)}" if differences else "is byte for byte equal"
            summarize(f"`{rid}`: the library from nothing {verdict} to that of {run_url(producer['run'])}, "
                      f"which reused {reused} objects.")
    if compared:
        if stands_in:
            summarize(f"`{rid}`: that is not the library the landing tested. No run of the landing holds one.")
        differences, partner = max(compared, key=lambda item: (bool(item[0]), item[1]["reused_objects"]))
        finding.update(status="different" if differences else "equal", differences=differences, partner=partner)
    # A run that cannot be read may hold another library, so only a difference stands without it.
    if refused and finding["status"] != "different":
        finding["status"] = "unreadable"
        causes = "".join(f"\n- {run_url(item['run']) if item['run'] else 'GitHub'}: {item['reason']}" for item in refused)
        summarize(f"`{rid}`: not compared, because a library of these native inputs could not be read. Nothing is "
                  f"saved and no switch opens. Rerun this job to repair it.{causes}")
    elif finding["status"] == "no-partner":
        summarize(f"`{rid}`: " + ("no pull request or merge group run has this library to compare with." if on_main else
                                  "this branch has no landing to compare with."))
    if finding["status"] in SAVED_STATUSES and rid in STORED_RIDS:
        # A rerun replaces the objects of this attempt, so the finding says for which ones it stands.
        finding["artifacts"] = object_artifacts(rid)
        if finding["artifacts"] is None:
            summarize(f"`{rid}`: GitHub did not list the objects of this run, so they are not saved.")
        elif on_main:
            finding["key"] = store_key(rid, args.objects_hash, os.environ["GITHUB_RUN_ID"])
    # Only a comparison with a build of the landing that reused objects says something about the cache.
    output("reused", 0 if stands_in or not compared else finding["partner"]["reused_objects"])
    return write_finding(args.finding, finding)


def object_artifacts(rid):
    """The numbers of the artifacts in which the two jobs of this run hand over their objects, or nothing without both."""
    numbers = {}
    try:
        for job, name in zip(STORE_JOBS, store_artifacts(rid)):
            path = f"actions/runs/{os.environ['GITHUB_RUN_ID']}/artifacts?name={name}&per_page=100"
            numbers[job] = max(artifact["id"] for artifact in RESOLVER["github_object"](path)["artifacts"]
                               if artifact["expired"] is False)
    except (*RESOLVER["INVALID_INVENTORY"], RESOLVER["GitHubTransientFailure"], subprocess.CalledProcessError) as error:
        print(f"native-object-cache: {error}", file=sys.stderr)
        return None
    return numbers


def write_finding(path, finding):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(finding, indent=2) + "\n", encoding="utf-8")
    output("status", finding["status"])
    return 1 if finding["status"] in ("different", "unreadable") else 0


def windows_fills(folder):
    """What the two Windows jobs of this run say about their fill: the tools, the planted cases that failed, an error."""
    return [json.loads((folder / job / FILL_RECORD).read_text(encoding="utf-8")) for job in STORE_JOBS]


def common_tools(fills):
    """The tools with which both jobs filled a store, or nothing."""
    tools = {fill["tools"] for fill in fills}
    return tools.pop() if len(tools) == 1 and not any(fill["failed"] or fill["error"] for fill in fills) else ""


def windows_tools(args):
    tools = common_tools(windows_fills(args.fills))
    if tools:
        artifacts = object_artifacts(WINDOWS_RID)
        # The tools start the downloads, and a download without a number would fetch every artifact of the run.
        if artifacts is None:
            raise ValueError("GitHub does not list the objects of this run")
        for job, number in artifacts.items():
            output(job, number)
    output("tools", tools)


def windows_evidence(args):
    """What the finding says about the objects of this run, which were all compiled from nothing."""
    fills = windows_fills(args.fills)
    if planted := sorted({name for fill in fills for name in fill["failed"]}):
        summarize(f"`{WINDOWS_RID}`: ccache or the comparison did not see {', '.join(planted)} on the real cl. That job filled "
                  "nothing, and the library was built without ccache.")
        return {"status": "different", "differences": [f"planted/{name}" for name in planted]}
    if errors := [fill["error"] for fill in fills if fill["error"]]:
        raise ValueError(f"The planted cases could not run: {' '.join(errors)}")
    tools = common_tools(fills)
    if not tools:
        summarize(f"`{WINDOWS_RID}`: nothing was compared and nothing is kept, because the two jobs had other Visual C++ tools "
                  "or one of them could use no ccache.")
        return {"status": "no-partner"}
    if not all(args.artifacts):
        raise ValueError("The objects of this run were not fetched, because GitHub did not number them")
    artifacts = {job: int(number) for job, number in zip(STORE_JOBS, args.artifacts)}
    prefix = store_key(WINDOWS_RID, tools, "")
    if not args.restored and RESOLVER["github_object"](f"actions/caches?key={prefix}&ref=refs/heads/main")["total_count"]:
        raise ValueError("GitHub lists a stored copy for these tools, and this job could not restore it")
    result = STORES.compare(args.ccache, *(args.objects / job for job in STORE_JOBS), args.stored if args.restored else None)
    summarize(STORES.report(result))
    for warning in STORES.warnings(result):
        print(f"::warning::{warning}", file=sys.stderr)
    compared = {"stored": int(args.restored.removeprefix(prefix)) if args.restored else None,
                "stored_objects": result.stored, "job_objects": result.jobs}
    names = [re.sub(r"[^A-Za-z0-9._+/-]", "_", re.sub(r".*/native/out/build/[^/]+/", "", name)) for name in result.differences]
    kept = not names and os.environ["GITHUB_REF"] == "refs/heads/main"
    return {"status": "different" if names else "equal" if result.stored else "no-partner", "partner": compared,
            "differences": [f"objects/{WINDOWS_RID}/{name}" for name in names[:32]], "artifacts": artifacts,
            "key": store_key(WINDOWS_RID, tools, os.environ["GITHUB_RUN_ID"]) if kept else None}


def compare_windows(args):
    finding = {"rid": WINDOWS_RID, "status": "unreadable", "commit": pack_source_identity()["commit"], "differences": [],
               "partner": None, "key": None, "artifacts": None}
    try:
        finding.update(windows_evidence(args))
    except (*RESOLVER["INVALID_INVENTORY"], RESOLVER["GitHubTransientFailure"], subprocess.CalledProcessError) as error:
        summarize(f"`{WINDOWS_RID}`: not compared. Nothing is saved and no switch opens. {error}")
    return write_finding(args.finding, finding)


def landing_runs_first():
    """The successful runs, those of this commit and its parents first, where the run that tested a landing is."""
    near = commit_and_parents("HEAD")
    return sorted(RESOLVER["successful_runs"](), key=lambda run: run["headSha"] not in near)


def prepare_mac_cache(folder, record):
    size = mac_upload(folder, record, f"native-objects-build-{MAC_RID}", request_seconds=180)
    receipt = folder / "qualified-build.json"
    if receipt.stat().st_size > MAC_RECEIPT_MAX_BYTES:
        raise ValueError("Mac object receipt is too large")
    built = json.loads(receipt.read_text())
    if (built["rid"], built["source"], object_reuse_count(MAC_RID, built)) != (
            MAC_RID, record["producer_source"], record["reused_objects"]):
        raise ValueError("The Mac object folder does not describe the tested landing")
    toolchain = built["mac_toolchain"]["digest"]
    if not re.fullmatch(r"[0-9a-f]{64}", toolchain):
        raise ValueError("The Mac object folder lacks a toolchain digest")
    (folder / "cache.sha256").write_text(mac_cache_digest(folder))
    receipt.unlink()
    summarize(f"Verified {size:,} bytes of Mac objects from {run_url(record['producer']['run'])}.")
    return toolchain


def promote_mac(args):
    source = pack_source_identity()
    candidates = [run for run in landing_runs_first() if run["event"] in REUSE_EVENTS]
    destination = args.destination.resolve()
    destination.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=destination.parent) as temp:
        work = Path(temp)
        _, record = hosted_stage(work / "stage", shipping_domains(), source, MAC_RID, work / "proof.json", candidates,
                                 tree=source["tree"], allow_reused_objects=True)
        folder = work / "objects"
        toolchain = prepare_mac_cache(folder, record)
        producer = record["producer"]
        candidate = next(run for run in candidates if run["databaseId"] == producer["run"])
        job = RESOLVER["producer"](RESOLVER["attempt_jobs"](candidate), f"Build: native-{MAC_RID}")
        if job["id"] != producer["job"]:
            raise ValueError("A newer Product CI attempt replaced the Mac object producer")
        if RESOLVER["github_object"]("git/ref/heads/main")["object"]["sha"] != source["commit"]:
            raise ValueError("Main advanced before this Mac object folder could be promoted")
        folder.rename(destination)
    output("toolchain", toolchain)


def takeover(args):
    source = pack_source_identity()
    domains = shipping_domains()
    args.destination.mkdir(parents=True, exist_ok=True)
    producers = {}
    runs = landing_runs_first()
    for rid in TAKEOVER_RIDS:
        with tempfile.TemporaryDirectory(dir=args.destination) as temp:
            try:
                # The same tree is every source and script byte for byte, whichever commit and event built it.
                stage, record = hosted_stage(Path(temp) / "stage", domains, source, rid, Path(temp) / "proof.json",
                                             runs, tree=source["tree"], allow_reused_objects=True)
                object_reuse_count(rid, record)
            except (ValueError, StageUnavailable, RESOLVER["GitHubTransientFailure"]) as error:
                summarize(f"`{rid}`: no qualified library of this tree to take over, so it is built. {error}")
                continue
            shutil.move(stage, args.destination / rid)
            producer = record["producer"]
            producers[rid] = {"run": producer["run"], "attempt": producer["attempt"]}
            summarize(f"`{rid}`: taking over the stage of {run_url(producer['run'])}, attempt {producer['attempt']}.")
    output("rids", list(producers))
    output("producers", producers)


def verify_takeover(args):
    """Name this commit as the source of a stage that another commit of the same tree built, and keep the origin."""
    stage = args.stage.resolve(strict=True)
    source = pack_source_identity()
    domains = shipping_domains()
    entries = validate(stage, domains, {args.rid}, source)
    entry = entries[args.rid]
    object_reuse_count(args.rid, entry)
    origin = entry["source"]
    if (origin["tree"], origin["native_inputs"]) != (source["tree"], source["native_inputs"]):
        raise ValueError(f"The {args.rid} stage was built from another tree than {source['commit']}")
    producer = args.producers[args.rid]
    entry.setdefault("taken_over", {**producer, "commit": origin["commit"]})
    entry["source"] = source
    write_inventory(stage, entries)
    validate(stage, domains, {args.rid}, source, require_current_commit=True)
    summarize(f"`{args.rid}`: stage of {origin['commit']} from {run_url(producer['run'])} taken over.")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(required=True)

    def command(name, run):
        added = commands.add_parser(name)
        added.set_defaults(handler=run)
        return added

    command("switch", switch)
    added = command("compare", compare)
    added.add_argument("--rid", required=True, choices=LANDING_RIDS)
    added.add_argument("--stage", required=True, type=Path)
    added.add_argument("--results", type=Path)
    added.add_argument("--finding", required=True, type=Path)
    added.add_argument("--objects-hash", required=True, help="What the objects of this run depend on beside the sources")
    command("windows-tools", windows_tools).add_argument("fills", type=Path)
    added = command("compare-windows", compare_windows)
    added.add_argument("--fills", required=True, type=Path, help="The results of the build and the world data job")
    added.add_argument("--objects", required=True, type=Path, help="The objects of both jobs")
    added.add_argument("--artifacts", required=True, nargs=2, help="The numbers of the artifacts that held them")
    added.add_argument("--stored", required=True, type=Path, help="The folder of the restored copy")
    added.add_argument("--restored", required=True, help="The key of the restored copy, or nothing")
    added.add_argument("--ccache", required=True, type=Path)
    added.add_argument("--finding", required=True, type=Path)
    command("mac-night", mac_night).add_argument("--report", action="store_true")
    command("promote-mac", promote_mac).add_argument("destination", type=Path)
    command("takeover", takeover).add_argument("destination", type=Path)
    added = command("verify-takeover", verify_takeover)
    added.add_argument("--rid", required=True, choices=TAKEOVER_RIDS)
    added.add_argument("--producers", required=True, type=json.loads, help="The producers that takeover reported")
    added.add_argument("stage", type=Path)
    args = parser.parse_args()
    try:
        return args.handler(args) or 0
    except (*RESOLVER["INVALID_INVENTORY"], BadZipFile, StageUnavailable, RESOLVER["GitHubTransientFailure"],
            subprocess.CalledProcessError) as error:
        if args.handler == mac_night and args.report:
            summarize(f"Mac object cache status is unavailable: {error}")
        else:
            print(f"native-object-cache: {error}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())
