#!/usr/bin/env python3
"""Validate and retain evidence from one Vulkan provider and validation tier."""

import argparse
from collections import Counter
import hashlib
import json
from pathlib import Path
import runpy
import subprocess
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent))
from gpu_suite_stage import check_qualification, stage_hosts as stage_gpu_hosts
from native_source import pack_source_identity
from vulkan_suite_findings import validation_findings
from vulkan_suite_lifecycle import SUITE, check_lifecycle
from vulkan_suite_attribution import case_outcomes, classify, compiled_by, compiler_skip_approvals, skip_approvals
from vulkan_suite_results import census_errors, discoveries, reconcile, result_rows

PROVIDERS = {
    "control": ("VulkanBackendProvider", "VulkanGpuDevice"),
    "candidate": ("CppVulkanProvider", "CppGpuDevice"),
}
# A run without a provider variable registers the C++ provider like the candidate, only nobody asked for it.
PROVIDERS["stock"] = PROVIDERS["candidate"]
PACKAGES = ["mesa-vulkan-drivers", "libvulkan1", "vulkan-validationlayers"]
ROSTER = Path(__file__).with_name("vulkan-suite-roster.json")
SHARDS = runpy.run_path(str(Path(__file__).resolve().with_name("gpu-test-shards.py")))
LINUX = SHARDS["LINUX_VULKAN"]
WINDOWS = SHARDS["WINDOWS_VULKAN"]
PIN = json.loads(Path(__file__).resolve().with_name("windows-vulkan-leg-driver.json").read_text())


def stage_hosts(source, checkout, rid="linux-x64"):
    stage_gpu_hosts(source, checkout, rid)


def required_rows(roster, scope, leg=LINUX, *, provider="stock"):
    """The required rows and theory rows of one shard. The roster lists them by the Linux leg's shards."""
    rows, theories = roster["required"], roster.get("required_theory_rows", {})
    candidate = roster.get("candidate_required", {})
    if provider == "control":
        candidate_only = {tuple(row) for group in candidate.values() for row in group}
        theories = {name: [row for row in group if (row["assembly"], row["method"]) not in candidate_only]
                    for name, group in theories.items()}
    else:
        rows = {name: rows.get(name, []) + candidate.get(name, []) for name in rows | candidate}
    if leg == LINUX or scope not in SHARDS["shards"](leg):
        return rows.get(scope, []), theories.get(scope, [])
    planned = [name for name in rows if name in SHARDS["shards"](LINUX)]

    def here(assembly, method):
        return SHARDS["test_shard"](leg, assembly, method) == scope

    facts = [row for name in planned for row in rows[name] if here(*row)]
    if leg == WINDOWS:
        facts.extend(row for row in roster.get("windows_required", []) if here(*row))
    return facts, [row for name in planned for row in theories.get(name, []) if here(row["assembly"], row["method"])]


def observations(directory, provider, digest, validation, hosts, problems):
    records = []
    for path in sorted(directory.glob("*.device.json")):
        host = path.name.removesuffix(".device.json")
        assembly, process = host.rsplit("-", 1)
        proof = json.loads(path.read_text())
        audit_path = directory / f"{host}.audit.jsonl"
        pumps_path = directory / f"{host}.pumps.json"
        trace = [json.loads(line) for line in audit_path.read_text().splitlines()] if audit_path.is_file() else []
        pumps = json.loads(pumps_path.read_text()) if pumps_path.is_file() else []
        full_audit = directory / f"vulkan-{process}.jsonl"
        full_trace = [json.loads(line) for line in full_audit.read_text().splitlines()] if full_audit.is_file() else []
        suite_pumps = [pump for pump in pumps if pump["Purpose"] == SUITE]
        lifetimes, lifecycle_problems = check_lifecycle(full_trace, validation, suite_pumps)
        problems.extend(lifecycle_problems)
        armed_instances = [event for event in trace
                           if event["kind"] == "instance" and event["purpose"] == SUITE and event["layer"]]
        drivers = [event for event in trace if event["kind"] == "device"]
        armed = validation != "off"
        mode = {"off": "", "strict": "Strict", "sync": "Sync"}[validation]

        if (proof["Provider"], proof["Device"]) != PROVIDERS[provider]:
            problems.append("PROVIDER_SUBSTITUTION")
        if not (proof["Software"] and "llvmpipe" in proof["Adapter"].lower()):
            problems.append("ADAPTER_MISMATCH")
        if proof["Armed"] is not armed:
            problems.append("VALIDATION_NOT_ARMED" if armed else "VALIDATION_TIER_MISMATCH")
        if armed and (len(armed_instances) != 1 or armed_instances[0]["sync"] != (validation == "sync")
                or not suite_pumps or any(pump["Mode"] != mode for pump in suite_pumps)):
            problems.append("VALIDATION_TIER_MISMATCH")
        if armed and not pumps or any(not pump["Closed"] for pump in pumps):
            problems.append("VALIDATION_TEARDOWN_MISSING")
        if not drivers or not drivers[-1]["driver_id"] or armed and (
                not armed_instances or not armed_instances[-1]["layer_spec"]):
            problems.append("ACTIVE_VULKAN_VERSIONS_MISSING")
        if proof["NativeSha256"] != digest:
            problems.append("NATIVE_DIGEST_MISMATCH")
        if not (proof["CompletionFences"] and proof["MsaaFour"]):
            problems.append("REFERENCE_CAPABILITY_MISSING")
        records.append({"assembly": assembly, "host": host, "device": proof, "instances": armed_instances,
                        "driver": drivers[-1] if drivers else None, "pumps": pumps, "lifetimes": lifetimes})
    observed = {entry["assembly"] for entry in records}
    if hosts - observed:
        problems.append("SUITE_HOST_PROOF_MISSING")
    if not records:
        problems.append("DEVICE_PROOF_MISSING")
    return records


def stock_hosts(rows, inventory, witnesses, problems):
    """The hosts that ignore the provider variable, each with the provider its witness test printed."""
    hosts = []
    for assembly in sorted({assembly for assembly, _, _, _ in inventory} & set(witnesses)):
        witness = witnesses[assembly]
        ran = [row for row in rows if row["assembly"] == assembly]
        seen = {name for row in ran if (row["method"], row["outcome"]) == (witness, "Passed")
                for name in row["stock_providers"]}
        selected = any((name, method) == (assembly, witness) for name, method, _, _ in inventory)
        if selected and seen != {PROVIDERS["stock"][0]}:
            problems.append("STOCK_HOST_PROVIDER_UNPROVEN")
        hosts.append({"assembly": assembly, "provider": " ".join(sorted(seen)) or None,
                      "outcomes": dict(Counter(row["outcome"] for row in ran))})
    return hosts


def pinned_driver(devices):
    """Whether every device of the Windows leg came from the lavapipe build its setup pins."""
    versions = {device.get("driver_version") for entry in devices
                for device in [entry["driver"] or {}, *(row for instance in entry["lifetimes"] for row in instance["devices"])]}
    return versions == {PIN["driver_version"]} and all(
        compiled_by(entry["device"]["Adapter"], PIN["compiler"]) for entry in devices)


def receipt(provider, directory, results, discovery, digest, validation, scope, roster, *, differential=False,
            windows=sys.platform == "win32", leg=LINUX):
    problems = []
    implementation = "candidate" if provider == "stock" else provider
    inventory = discoveries(discovery)
    assemblies = {row[0].casefold(): row[0] for row in inventory} if windows else None
    rows = list(result_rows(sorted(results.glob("*.trx")), assemblies=assemblies))
    totals = Counter(row["outcome"] for row in rows)
    if not inventory or not (totals["Passed"] or totals["Failed"]):
        problems.append("EMPTY_SELECTION")
    census = reconcile(inventory, rows)
    if any(census.values()):
        problems.append("TEST_CENSUS_MISMATCH")

    declared, theories = required_rows(roster, scope, leg, provider=provider)
    discovered_assemblies = {assembly for assembly, _, _, _ in inventory}
    hosts = discovered_assemblies & set(roster["gpu_hosts"])
    hosts.update(assembly for assembly, _ in declared)
    stock = roster.get("stock_hosts", {})
    hosts -= set(stock)
    devices = observations(directory, provider, digest, validation, hosts, problems)
    if provider != "stock" and scope not in ("probe", "contracts") and any(
            entry["device"].get("Renderer") != "managed" for entry in devices):
        problems.append("COMPARISON_RENDERER_MISMATCH")
    if leg == WINDOWS and not pinned_driver(devices):
        problems.append("PINNED_DRIVER_MISMATCH")
    if any(device["assembly"] in stock for device in devices) or any(
            row["hosts"] for row in rows if row["assembly"] in stock):
        problems.append("STOCK_HOST_INSTRUMENTED")
    consumer_hosts = stock_hosts(rows, inventory, stock, problems)
    host_keys = {(device["assembly"], device["host"].rsplit("-", 1)[1]) for device in devices}
    missing_hosts = [row["test"] for row in rows if row["assembly"] in hosts and row["outcome"] != "NotExecuted"
                     and (len(row["hosts"]) != 1 or (row["assembly"], row["hosts"][0]) not in host_keys)]
    if missing_hosts:
        problems.append("SUITE_RESULT_HOST_UNPROVEN")

    outcomes = {}
    passed_cases = set()
    for row in rows:
        method = (row["assembly"], row["method"])
        outcomes.setdefault(method, []).append(row["outcome"])
        case = (*method, row["test"])
        if row["outcome"] == "Passed" and (*case, row["case_id"]) in inventory:
            passed_cases.add(case)
    required = set(map(tuple, declared))
    anchors = set(map(tuple, roster["positive"]))
    required.update(anchors & {(assembly, method) for assembly, method, _, _ in inventory})
    missing = {key for key in required if not outcomes.get(key)
               or "NotExecuted" in outcomes[key] or ((differential or key in anchors) and set(outcomes[key]) != {"Passed"})}
    required_cases = {
        (theory["assembly"], theory["method"], theory["method"] + suffix)
        for theory in theories
        for suffix in theory["suffixes"]
    }
    missing.update(required_cases - passed_cases)
    if missing:
        problems.append("REQUIRED_FACT_MISSING")

    if any(not row.get("assembly") for row in roster["skips"]):
        problems.append("SKIP_APPROVAL_ASSEMBLY_MISSING")
    allowed = skip_approvals(roster["skips"], {None, implementation})
    allowed_cases = compiler_skip_approvals(roster["skips"], devices) if windows else set()
    skipped = [{key: row[key] for key in ("assembly", "test", "method", "reason")}
               for row in rows if row["outcome"] == "NotExecuted"]
    unexpected = [row for row in skipped if (row["assembly"], row["method"], row["reason"]) not in allowed
                  and (row["assembly"], row["test"], row["reason"]) not in allowed_cases]
    if unexpected:
        problems.append("UNRECOGNIZED_SKIP")

    errors, expected_errors, findings = validation_findings(
        devices, rows, provider, roster.get("known_control_findings", []))
    if errors:
        problems.append("VALIDATION_ERRORS")
    rules = roster.get("parity_families", []) if implementation == "candidate" else []
    refusals, unattributed, failures = classify(rows, rules, roster.get("shared_shader_helpers", []))
    cases = {}
    if differential:
        try:
            cases["case_outcomes"] = case_outcomes(rows)
        except (ValueError, TypeError, KeyError) as error:
            problems.append("CASE_OUTCOME_UNPROVEN")
            cases["case_outcome_error"] = str(error)
    return {**cases, "provider": provider, "devices": devices, "stock_hosts": consumer_hosts, "discovered": sum(inventory.values()),
            "executed": totals["Passed"] + totals["Failed"], "outcomes": dict(totals), "census": census,
            "required_capabilities": {"completion_fences": True, "sample_mask": 5},
            "unproven_result_hosts": missing_hosts, "missing_required": sorted(missing),
            "skipped": skipped, "unexpected_skips": unexpected,
            "validation_errors": errors, "expected_validation_errors": expected_errors,
            "known_control_findings": findings, "refusals": refusals, "unattributed_failures": unattributed,
            "failure_attribution": failures,
            "parity_family_counts": dict(Counter(row["family"] for row in failures)),
            "parity_owner_counts": dict(Counter(row["owner"] for row in failures)),
            "problems": sorted(set(problems))}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    stage = commands.add_parser("stage")
    stage.add_argument("library", type=Path)
    stage.add_argument("--checkout", type=Path, default=Path.cwd())
    stage.add_argument("--qualification", type=Path)
    stage.add_argument("--rid", default="linux-x64")
    check = commands.add_parser("check")
    check.add_argument("provider", choices=PROVIDERS)
    check.add_argument("observations", type=Path)
    check.add_argument("results", type=Path)
    check.add_argument("output", type=Path)
    check.add_argument("--library", type=Path)
    check.add_argument("--discovery", type=Path, required=True)
    check.add_argument("--validation", choices=["off", "strict", "sync"], required=True)
    check.add_argument("--leg", default=LINUX)
    check.add_argument("--scope", required=True)
    check.add_argument("--profile", type=Path)
    check.add_argument("--differential-test-exit", type=int)
    args = parser.parse_args()
    if args.command == "stage":
        if args.qualification:
            qualified = json.loads(args.qualification.read_text(encoding="utf-8"))
            check_qualification(qualified, pack_source_identity(), args.library, qualified["rid"])
            stage_gpu_hosts(args.library, args.checkout, qualified["rid"])
        else:
            stage_hosts(args.library, args.checkout, args.rid)
        return 0
    if (args.provider != "control") != bool(args.library):
        parser.error("A verified library is required for the C++ provider")
    digest = hashlib.sha256(args.library.read_bytes()).hexdigest() if args.library else None
    test_exit = args.differential_test_exit
    result = receipt(args.provider, args.observations, args.results, args.discovery, digest,
                     args.validation, args.scope, json.loads(ROSTER.read_text()), differential=test_exit is not None, leg=args.leg)
    if test_exit is not None:
        result["test_exit"] = test_exit
        if test_exit != int(bool(result["outcomes"].get("Failed", 0))):
            result["problems"].append("TEST_PROCESS_EXIT_MISMATCH")
    result["native_sha256"] = digest
    result["validation_mode"] = args.validation
    result["tree"] = subprocess.check_output(["git", "rev-parse", "HEAD^{tree}"], text=True).strip()
    result["native_inputs"] = subprocess.check_output(["git", "rev-parse", "HEAD:native"], text=True).strip()
    if args.profile:
        result["profile"] = json.loads(args.profile.read_text(encoding="utf-8"))
    else:
        result["packages"] = subprocess.check_output(["dpkg-query", "-W", "-f=${Package}=${Version}\n", *PACKAGES],
                                                      text=True).splitlines()
    args.output.write_text(json.dumps(result, indent=2, sort_keys=True) + "\n")
    print(f"Vulkan {args.provider} {args.validation}: {result['outcomes']}, "
          f"{result['validation_errors']} errors, {len(result['refusals'])} classified refusals")
    if args.provider != "control":
        print(f"Parity families {result['parity_family_counts']}, owners {result['parity_owner_counts']}")
    for problem in result["problems"]:
        print(f"::error::{problem}")
    for error in census_errors(result["census"]):
        print(error)
    return bool(result["problems"])


if __name__ == "__main__":
    raise SystemExit(main())
