#!/usr/bin/env python3
"""Verify paired hosted Vulkan receipts and the frozen managed golden reference."""

import argparse
from collections import Counter
import json
import os
from pathlib import Path
import subprocess

from gpu_suite_stage import sha256
from vulkan_suite_attribution import skip_approvals
from vulkan_suite_results import discoveries

RENDER = Path("KhaozEngine.Render.Tests/Gpu")
GRID_PATTERN = "*.vulkan-native.txt"
ROSTER = Path(__file__).with_name("vulkan-suite-roster.json")


def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def write(path, record):
    path.write_text(json.dumps(record, indent=2, sort_keys=True) + "\n", encoding="utf-8")


def profile(output):
    def binary(manifest, section):
        return manifest.parent / read(manifest)[section]["library_path"]

    if os.name == "nt":
        icd = Path(os.environ["KE_WSI_LAVAPIPE_ICD"])
        layer = Path(os.environ["KE_WSI_VALIDATION_MANIFEST"])
    else:
        icd = Path(os.environ["VK_DRIVER_FILES"])
        layer = Path(os.environ["VK_LAYER_PATH"]) / "VkLayer_khronos_validation.json"
    files = {"driver": binary(icd, "ICD"), "validation": binary(layer, "layer"),
             "loader": Path(os.environ["KE_VULKAN_SUITE_SYSTEM_LOADER"])}
    write(output, {role: sha256(path) for role, path in files.items()})


def golden_filter():
    sources = subprocess.check_output(
        ["git", "grep", "-l", "-F", "GoldenCompare.AssertOrUpdate(", "--", f"{RENDER.parent}/*.cs"],
        text=True,
    ).splitlines()
    classes = {Path(source).name.split(".")[0] for source in sources}
    classes.discard("GoldenEvidenceTests")
    print("(" + "|".join(f"FullyQualifiedName~.{name}." for name in sorted(classes)) + ")&Category!=Diagnostic")


def device_identity(receipt):
    if receipt["problems"]:
        raise ValueError("Vulkan suite receipt failed")
    identities = set()
    for entry in receipt["devices"]:
        driver = entry["driver"]
        if driver["driver_id"] != 13:
            raise ValueError("Expected the Mesa llvmpipe driver")
        layer, = entry["instances"] or [{"layer_spec": None, "layer_version": None}]
        identities.add((entry["device"]["Adapter"], driver["driver_id"], driver["driver_version"],
                        driver["api_version"], layer["layer_spec"], layer["layer_version"]))
    if len(identities) != 1:
        raise ValueError("Vulkan suite devices disagree on the adapter, driver or validation layer")
    return list(identities.pop())


def grids(root):
    expected = {path.name for path in (RENDER / "goldens").glob(GRID_PATTERN)}
    actual = {path.name for path in (root / "grids").iterdir()}
    if not expected or actual != expected:
        raise ValueError(f"Incomplete hosted Vulkan golden reference. Missing {sorted(expected - actual)}, "
                         f"unexpected {sorted(actual - expected)}")
    return {name: sha256(root / "grids" / name) for name in sorted(actual)}


def freeze(root, receipt_path):
    receipt = read(receipt_path)
    if receipt["provider"] != "control" or receipt["validation_mode"] != "strict":
        raise ValueError("A strict managed Vulkan receipt must produce the hosted reference")
    write(root / "reference.json", {"tree": receipt["tree"], "profile": receipt["profile"],
                                    "device": device_identity(receipt), "grids": grids(root),
                                    "provider": receipt["provider"], "outcomes": receipt["outcomes"],
                                    "suite_sha256": sha256(receipt_path)})


def verify_reference(root, runtime_profile, manifest_sha256, suite_sha256):
    manifest = root / "reference.json"
    if sha256(manifest) != manifest_sha256:
        raise ValueError("The hosted Vulkan golden reference manifest differs from the producer output")
    reference = read(manifest)
    if reference["suite_sha256"] != suite_sha256:
        raise ValueError("The hosted Vulkan golden reference differs from the managed bake receipt")
    tree = subprocess.check_output(["git", "rev-parse", "HEAD^{tree}"], text=True).strip()
    if (reference["tree"] != tree or reference["provider"] != "control"
            or reference["profile"] != read(runtime_profile) or reference["grids"] != grids(root)):
        raise ValueError("The hosted Vulkan golden reference differs from the qualified grid, tree or driver")
    return reference


def indexed_cases(receipt, discovery):
    cases = receipt.get("case_outcomes", [])
    keys = Counter(tuple(row["case"]) for row in cases)
    if (keys != discovery or len(keys) != len(cases)
            or Counter(row["outcome"] for row in cases) != receipt["outcomes"]):
        raise ValueError("Vulkan differential evidence does not account for every discovered case")
    for row in cases:
        signature = row.get("signature")
        if row["outcome"] not in {"Passed", "Failed", "NotExecuted"} or (row["outcome"] == "Failed" and
                (not signature or not all(entry.get("type") for entry in signature))):
            raise ValueError(f"Unsupported outcome or missing failure type for {row['case']}")
    return {tuple(row["case"]): row for row in cases}


def provider_skip(key, control, candidate, approvals):
    for provider, skipped, other in (("control", control, candidate), ("candidate", candidate, control)):
        if (skipped["outcome"] == "NotExecuted" and other["outcome"] == "Passed"
                and (*key[:2], skipped.get("message")) in approvals[provider]):
            return {"provider": provider, **skipped}
    return None


def match_cases(control, candidate, discovery, approvals):
    first = indexed_cases(control, discovery)
    second = indexed_cases(candidate, discovery)
    failures, skips, differences = [], [], []
    for key in sorted(first):
        if first[key] == second[key]:
            if first[key]["outcome"] == "Failed":
                failures.append(first[key])
        elif skip := provider_skip(key, first[key], second[key], approvals):
            skips.append(skip)
        else:
            differences.append(key)
    if differences:
        for key in differences:
            print(f"Vulkan parity difference {key}: control={first[key]}, candidate={second[key]}")
        raise ValueError(f"Vulkan outcomes differ on {len(differences)} discovered cases")
    return failures, skips


def pair(results, scope, frozen):
    control, candidate = (read(results / provider / "suite.json") for provider in ("control", "candidate"))
    device = device_identity(control)
    if (control["provider"], candidate["provider"]) != ("control", "candidate"):
        raise ValueError("Vulkan provider pair is incomplete")
    validation = "sync" if scope == "sync" else "strict"
    if (device != device_identity(candidate) or control["profile"] != candidate["profile"]
            or control["tree"] != candidate["tree"] or control["native_inputs"] != candidate["native_inputs"]
            or control["validation_mode"] != validation or candidate["validation_mode"] != validation):
        raise ValueError("Vulkan provider receipts disagree on the route or validation tier")
    control_cases, candidate_cases = (discoveries(results / provider / "discovery.jsonl")
                                      for provider in ("control", "candidate"))
    if not control_cases or control_cases != candidate_cases:
        raise ValueError("Vulkan provider receipts disagree on the discovered cases")
    roster = read(ROSTER)
    approvals = {provider: skip_approvals(roster["skips"], {provider}) for provider in ("control", "candidate")}
    failures, skips = match_cases(control, candidate, control_cases, approvals)
    frozen_digest = None
    if frozen:
        root, frozen_digest, suite_digest = frozen
        reference = verify_reference(Path(root), results / "profile.json", frozen_digest, suite_digest)
        if reference["device"] != device or reference["profile"] != candidate["profile"]:
            raise ValueError("The providers used a different Vulkan driver than the frozen reference")
    write(results / "pair.json", {"scope": scope, "validation": validation, "tree": candidate["tree"],
                                  "native_inputs": candidate["native_inputs"], "device": device,
                                  "profile": candidate["profile"], "cases": sum(control_cases.values()),
                                  "matched_failures": failures, "approved_provider_skips": skips,
                                  "outcomes": {row["provider"]: row["outcomes"] for row in (control, candidate)},
                                  "native_sha256": candidate["native_sha256"], "reference_sha256": frozen_digest})


def summarize(results, scopes):
    receipts = [read(path) for path in results.glob("*/pair.json")]
    actual = sorted(row["scope"] for row in receipts)
    if not scopes or actual != sorted(scopes):
        raise ValueError(f"Expected paired scopes {sorted(scopes)}, found {actual}")
    for key in ("tree", "native_inputs", "device", "profile", "native_sha256", "reference_sha256"):
        if any(row[key] != receipts[0][key] for row in receipts):
            raise ValueError(f"Vulkan paired scopes disagree on {key}")
    summary = Path(os.environ["GITHUB_STEP_SUMMARY"])
    with summary.open("a", encoding="utf-8") as stream:
        print("\n| Scope | Qualified cases | Matched failures | Provider skips | Control | Candidate |\n"
              "| --- | ---: | ---: | ---: | --- | --- |", file=stream)
        for row in sorted(receipts, key=lambda entry: entry["scope"]):
            outcomes = row["outcomes"]
            print(f"| {row['scope']} | {row['cases']} | {len(row['matched_failures'])} | "
                  f"{len(row['approved_provider_skips'])} | {outcomes['control']} | {outcomes['candidate']} |",
                  file=stream)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    commands.add_parser("golden-filter")
    commands.add_parser("profile").add_argument("output", type=Path)
    for name in ("freeze", "verify-reference"):
        command = commands.add_parser(name)
        command.add_argument("reference", type=Path)
        command.add_argument("input", type=Path)
        if name == "verify-reference":
            command.add_argument("manifest_sha256")
            command.add_argument("suite_sha256")
    comparison = commands.add_parser("pair")
    comparison.add_argument("results", type=Path)
    comparison.add_argument("scope")
    comparison.add_argument("--reference", nargs=3, metavar=("ROOT", "MANIFEST_SHA256", "SUITE_SHA256"))
    summary = commands.add_parser("summarize")
    summary.add_argument("results", type=Path)
    summary.add_argument("scopes", type=json.loads)
    args = parser.parse_args()
    match args.command:
        case "golden-filter":
            golden_filter()
        case "profile":
            profile(args.output)
        case "freeze":
            freeze(args.reference, args.input)
        case "verify-reference":
            verify_reference(args.reference, args.input, args.manifest_sha256, args.suite_sha256)
        case "pair":
            pair(args.results, args.scope, args.reference)
        case "summarize":
            summarize(args.results, args.scopes)


if __name__ == "__main__":
    main()
