#!/usr/bin/env python3
"""Decide what a Product CI run may reuse, take over and save of the native builds."""

import argparse
import json
import os
from pathlib import Path
import runpy
import shutil
import subprocess
import sys
import tempfile

RESOLVER = runpy.run_path(str(Path(__file__).with_name("resolve-native-stage.py")))
from native_object_policy import (LIBRARY_RUNS, LINUX_RIDS, REUSE_EVENTS, SWITCH_LABEL, TAKEOVER_RIDS,
                                  byte_check_passed, library_runs, switched_off)
from native_source import NATIVE, git_command, pack_source_identity
from native_stage import (domain_set, inventory_files, read_inventory, require_fresh_objects, sha256, validate,
                          write_inventory)

REPO = RESOLVER["REPO"]
StageUnavailable = RESOLVER["StageUnavailable"]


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


def confirmed_rids():
    """The platforms that the newest library run of main found nothing wrong with. Without any there is no cache."""
    listing = RESOLVER["github_object"](LIBRARY_RUNS)
    for run in library_runs(listing["workflow_runs"], REPO):
        if run["status"] != "completed":
            # A rerun takes back the verdict of its run, and an older green run must not stand in for it.
            if run["run_attempt"] > 1:
                return set()
            continue
        jobs = RESOLVER["jobs_in_attempt"](run["id"], run["run_attempt"], run["head_sha"])
        # A run that a newer one replaced while it waited has no job and judged nothing.
        if not jobs and run["conclusion"] == "cancelled":
            continue
        return {rid for rid in LINUX_RIDS if byte_check_passed(jobs, rid, run["conclusion"])}
    if listing["total_count"] > len(listing["workflow_runs"]):
        raise ValueError("The newest library run is older than the listed runs")
    return set(LINUX_RIDS)


def switch(_args):
    off = set(LINUX_RIDS)
    if os.environ["GITHUB_EVENT_NAME"] in REUSE_EVENTS:
        try:
            issues = switched_off(RESOLVER["github_object"](f"issues?labels={SWITCH_LABEL}&state=open&per_page=100"))
            unconfirmed = set(LINUX_RIDS) - confirmed_rids()
            if unconfirmed:
                summarize(f"The newest library run on main did not confirm {', '.join(sorted(unconfirmed))}, "
                          "so it compiles everything.")
            off = issues | unconfirmed
        except Exception as error:  # Any doubt about the switch compiles everything.
            summarize(f"The object cache switch could not be read, so this run compiles everything: {error}")
    output("reuse", [rid for rid in LINUX_RIDS if rid not in off])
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


def compare(args):
    rid = args.rid
    source = pack_source_identity()
    domains = shipping_domains()
    fresh = args.stage.resolve(strict=True)
    require_fresh_objects(validate(fresh, domains, {rid}, source, require_current_commit=True))
    # A listing that fails raises here, so it never reads as a run without a partner.
    candidates = [run for run in RESOLVER["successful_runs"]() if run["event"] in REUSE_EVENTS]
    finding = {"rid": rid, "status": "no-partner", "commit": source["commit"], "differences": [], "partner": None}
    refused = []
    with tempfile.TemporaryDirectory() as temp:
        try:
            partner, record = hosted_stage(Path(temp) / "stage", domains, source, rid, Path(temp) / "partner.json",
                                           candidates, allow_reused_objects=True, refused=refused)
        except StageUnavailable:
            partner = None
        except RESOLVER["GitHubTransientFailure"] as error:
            partner = None
            refused.append({"run": None, "reason": str(error)})
        if partner:
            producer, reused = record["producer"], record["reused_objects"] or 0
            differences = differing_files(fresh, partner, rid)
            finding.update(status="different" if differences else "equal", differences=differences, partner={
                "run": producer["run"], "attempt": producer["attempt"], "commit": record["producer_source"]["commit"],
                "reused_objects": reused})
            verdict = f"differs in {', '.join(differences)}" if differences else "is byte for byte equal"
            summarize(f"`{rid}`: the library from nothing {verdict} to that of {run_url(producer['run'])}, "
                      f"which reused {reused} objects.")
    # A newer run that cannot be read may hold another library, so only a difference stands without it.
    if refused and finding["status"] != "different":
        finding["status"] = "unreadable"
        causes = "".join(f"\n- {run_url(item['run']) if item['run'] else 'GitHub'}: {item['reason']}" for item in refused)
        summarize(f"`{rid}`: not compared, because a library of these native inputs could not be read. Nothing is "
                  f"saved and no switch opens. Rerun this job to repair it.{causes}")
    elif finding["status"] == "no-partner":
        summarize(f"`{rid}`: no pull request or merge group run has this library to compare with.")
    args.finding.parent.mkdir(parents=True, exist_ok=True)
    args.finding.write_text(json.dumps(finding, indent=2) + "\n", encoding="utf-8")
    output("status", finding["status"])
    # Only a comparison with a build that reused objects says something about the cache.
    output("reused", finding["partner"]["reused_objects"] if finding["partner"] else 0)
    return 1 if finding["status"] in ("different", "unreadable") else 0


def landing_runs_first():
    """The successful runs, those of this commit and its parents first, where the run that tested a landing is."""
    near = set(subprocess.check_output([*git_command(NATIVE), "rev-list", "--parents", "-n", "1", "HEAD"],
                                       text=True).split())
    return sorted(RESOLVER["successful_runs"](), key=lambda run: run["headSha"] not in near)


def takeover(args):
    source = pack_source_identity()
    domains = shipping_domains()
    args.destination.mkdir(parents=True, exist_ok=True)
    producers = {}
    for rid in TAKEOVER_RIDS:
        with tempfile.TemporaryDirectory(dir=args.destination) as temp:
            try:
                # The same tree is every source and script byte for byte, whichever commit and event built it.
                stage, record = hosted_stage(Path(temp) / "stage", domains, source, rid, Path(temp) / "proof.json",
                                             landing_runs_first(), tree=source["tree"])
            except (StageUnavailable, RESOLVER["GitHubTransientFailure"]) as error:
                summarize(f"`{rid}`: no library from nothing of this tree to take over, so it is built. {error}")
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
    require_fresh_objects(validate(stage, domains, {args.rid}, source))
    entries = read_inventory(stage)
    entry = entries[args.rid]
    origin = entry["source"]
    if (origin["tree"], origin["native_inputs"]) != (source["tree"], source["native_inputs"]):
        raise ValueError(f"The {args.rid} stage was built from another tree than {source['commit']}")
    producer = args.producers[args.rid]
    entry.setdefault("taken_over", {**producer, "commit": origin["commit"]})
    entry["source"] = source
    write_inventory(stage, entries)
    validate(stage, domains, {args.rid}, source, require_current_commit=True)
    summarize(f"`{args.rid}`: stage of {origin['commit']} from {run_url(producer['run'])} taken over.")


def world_data(args):
    name = f"Test: native-worlddata-{args.rid}"
    run_id, attempt = (args.producers[args.rid][key] for key in ("run", "attempt"))
    run = RESOLVER["github_object"](f"actions/runs/{run_id}/attempts/{attempt}")
    if run.get("path") != f".github/workflows/{RESOLVER['WORKFLOW']}" or not RESOLVER["same_repository"](run):
        raise ValueError(f"{run_url(run_id)} is no Product CI run of this repository")
    jobs = [job for job in RESOLVER["jobs_in_attempt"](run_id, attempt, run["head_sha"]) if job["name"] == name]
    if len(jobs) != 1 or not RESOLVER["successful_job"](jobs[0]):
        raise ValueError(f"{name} did not pass in attempt {attempt} of {run_url(run_id)}")
    summarize(f"Taking over `{name}` from {run_url(run_id)}, attempt {attempt}.")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(required=True)

    def command(name, run):
        added = commands.add_parser(name)
        added.set_defaults(handler=run)
        return added

    command("switch", switch)
    added = command("compare", compare)
    added.add_argument("--rid", required=True, choices=LINUX_RIDS)
    added.add_argument("--stage", required=True, type=Path)
    added.add_argument("--finding", required=True, type=Path)
    command("takeover", takeover).add_argument("destination", type=Path)
    taken = {"verify-takeover": command("verify-takeover", verify_takeover), "world-data": command("world-data", world_data)}
    for added in taken.values():
        added.add_argument("--rid", required=True, choices=TAKEOVER_RIDS)
        added.add_argument("--producers", required=True, type=json.loads, help="The producers that takeover reported")
    taken["verify-takeover"].add_argument("stage", type=Path)
    args = parser.parse_args()
    try:
        return args.handler(args) or 0
    except (*RESOLVER["INVALID_INVENTORY"], StageUnavailable, RESOLVER["GitHubTransientFailure"],
            subprocess.CalledProcessError) as error:
        print(f"native-object-cache: {error}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())
