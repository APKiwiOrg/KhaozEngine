#!/usr/bin/env python3
"""Fetch the Windows Vulkan fixtures and reconcile their managed contract results."""

import argparse
from collections import Counter
import json
import os
from pathlib import Path
import runpy
import tempfile

from stage_fixture_artifact import build_uploads, fetch_upload, origin
from vulkan_suite_results import census_errors, discoveries, reconcile, result_rows

RID = "win-x64"
PAIR = {"khaoz_gpu_wait_fixture.dll", "khaoz_gpu_window_fixture.dll"}
STALE = "khaoz_native_stale_abi_fixture.dll"
PARTIAL_CASES = {
    ("CandidateNativeAssetRefusalsCarryTheirIdentifiers", "missing-loader-bootstrap"),
    ("CandidateNativeAssetRefusalsCarryTheirIdentifiers", "missing-pipeline-export"),
    ("PinnedStartupReportsLibraryAndDriverRefusals", "missing-pipeline-export"),
}


def fetch(receipt, library, destination):
    run, attempt = origin(receipt, library.parents[1], RID)
    job, rows = build_uploads(run, attempt, RID)
    with tempfile.TemporaryDirectory(prefix="windows-vulkan-", dir=destination.parent) as temporary:
        scratch = Path(temporary)
        pair = scratch / "pair"
        artifact = fetch_upload(job, rows, "windows-vulkan-test-fixtures", pair, PAIR)
        archive = scratch / "managed" / "native-managed-fixtures.tar"
        managed = fetch_upload(job, rows, "native-managed-fixtures-win-x64", archive.parent, {archive.name})
        script = Path(__file__).resolve().parents[1] / "native/scripts/managed-test-fixtures.py"
        runpy.run_path(str(script))["unpack"](RID, scratch / "unpacked", archive)
        (scratch / "unpacked" / STALE).rename(pair / STALE)
        (pair / "provenance.json").write_text(json.dumps({
            "run": run, "attempt": attempt, "job": job["id"], "stage_sha256": receipt["sha256"],
            "fixtures": {"id": artifact[0], "sha256": artifact[1]},
            "managed_fixtures": {"id": managed[0], "sha256": managed[1]},
        }, indent=2) + "\n", encoding="utf-8")
        pair.rename(destination)
    print(f"Windows Vulkan fixtures of run {run}, attempt {attempt}, artifact {artifact[0]}")


def omitted_case(row):
    _, method, display, _ = row
    name = method.rsplit(".", 1)[-1]
    prefix = f'{method}(scenario: "'
    if not display.startswith(prefix) or not display.endswith('")'):
        return None
    key = (name, display[len(prefix):-2])
    return key if key in PARTIAL_CASES else None


def check(results, fixtures):
    complete = discoveries(results / "all-contracts-discovery.jsonl")
    primary = discoveries(results / "discovery.jsonl")
    selected = discoveries(results / "fixture-discovery.jsonl")
    excluded = Counter({row: count for row, count in complete.items() if omitted_case(row)})
    covered = primary + selected
    expected = complete - excluded
    missing = sorted((expected - covered).elements())
    unexpected = sorted((covered - expected).elements())
    assemblies = {row[0].casefold(): row[0] for row in selected}
    paths = [results / "windows-vulkan-wait.trx", results / "windows-vulkan-additional.trx"]
    rows = list(result_rows((path for path in paths if path.is_file()), assemblies=assemblies))
    outcomes = Counter(row["outcome"] for row in rows)
    census = reconcile(selected, rows)
    problems = []
    if not all(path.is_file() for path in paths):
        problems.append("FIXTURE_TRX_MISSING")
    if not selected or not primary or Counter(map(omitted_case, excluded.elements())) != Counter(PARTIAL_CASES):
        problems.append("FIXTURE_DISCOVERY_INCOMPLETE")
    if missing or unexpected:
        problems.append("FIXTURE_SELECTION_MISMATCH")
    if any(census.values()):
        problems.append("TEST_CENSUS_MISMATCH")
    failures = [{"test": row["test"], "outcome": row["outcome"]} for row in rows if row["outcome"] != "Passed"]
    if failures:
        problems.append("FIXTURE_CASE_NOT_PASSED")
    receipt = {
        "provenance": json.loads((fixtures / "provenance.json").read_text(encoding="utf-8")),
        "discovered": sum(selected.values()), "outcomes": dict(outcomes), "census": census,
        "selection": {"excluded": sorted(excluded.elements()), "missing": missing, "unexpected": unexpected},
        "failure_attribution": failures, "problems": problems,
    }
    (results / "fixture-receipt.json").write_text(json.dumps(receipt, indent=2) + "\n", encoding="utf-8")
    print(f"Windows Vulkan fixtures: {sum(selected.values())} discovered, {dict(outcomes)}")
    for problem in problems:
        print(f"::error::{problem}")
    for error in census_errors(census):
        print(error)
    return bool(problems)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    download = commands.add_parser("fetch")
    download.add_argument("library", type=Path)
    download.add_argument("destination", type=Path)
    validate = commands.add_parser("check")
    validate.add_argument("results", type=Path)
    validate.add_argument("fixtures", type=Path)
    args = parser.parse_args()
    if args.command == "check":
        return check(args.results, args.fixtures)
    if path := os.environ.get("KE_PHYSICS_STAGE_QUALIFICATION"):
        receipt = Path(path).read_text(encoding="utf-8")
    else:
        receipt = os.environ["WINDOWS_STAGE_QUALIFICATION"]
    fetch(json.loads(receipt), args.library, args.destination)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
