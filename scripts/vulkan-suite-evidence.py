#!/usr/bin/env python3
"""Validate and retain evidence from one Vulkan provider and validation tier."""

import argparse
from collections import Counter
import hashlib
import json
from pathlib import Path
import re
import shutil
import subprocess
import xml.etree.ElementTree as ET

TRX = "{http://microsoft.com/schemas/VisualStudio/TeamTest/2010}"
PROVIDERS = {
    "control": ("VulkanBackendProvider", "VulkanGpuDevice"),
    "candidate": ("CppVulkanProvider", "CppGpuDevice"),
}
ERROR_LINE = re.compile(r"Vulkan validation \[Error\]|Validation Error:")
CAPABILITIES = {"GpuCapabilities.SupportsCompletionFences", "SupportedMsaaSampleCounts"}
PACKAGES = ["mesa-vulkan-drivers", "libvulkan1", "vulkan-validationlayers"]


def stage_hosts(source, checkout):
    hosts = sorted({path.parent for path in checkout.glob("**/bin/Release/**/testhost.dll")})
    if not hosts:
        raise ValueError("No Release test hosts to stage")
    for host in hosts:
        if not (host / "KhaozEngine.Gpu.Vulkan.dll").exists() and not (host / "KhaozEngine.Native.dll").exists():
            continue
        runtime = host / "runtimes/linux-x64/native"
        runtime.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(source, runtime / source.name)


def result_rows(paths):
    for path in paths:
        root = ET.parse(path).getroot()
        for result in root.iter(TRX + "UnitTestResult"):
            output = result.find(TRX + "Output")
            if output is None:
                output = ET.Element("Output")
            error = output.find(TRX + "ErrorInfo")
            message = "" if error is None else error.findtext(TRX + "Message", "")
            stack = "" if error is None else error.findtext(TRX + "StackTrace", "")
            reason = message or output.findtext(TRX + "StdOut", "").strip()
            yield {"test": result.attrib["testName"], "outcome": result.attrib["outcome"],
                   "reason": reason, "stack": stack}


def count_discovered(path):
    if not path.is_file():
        return 0
    count, listing = 0, False
    for line in path.read_text(errors="replace").splitlines():
        if line.strip() == "The following Tests are available:":
            listing = True
        elif line.startswith("    ") and line.strip():
            count += int(listing)
        elif line.strip():
            listing = False
    return count


def receipt(provider, observations, results, log, digest, discovery):
    problems = []
    devices = [json.loads(path.read_text()) for path in sorted(observations.glob("device-*.json"))]
    if not devices:
        problems.append("DEVICE_PROOF_MISSING")
    for proof in devices:
        if (proof["Provider"], proof["Device"]) != PROVIDERS[provider]:
            problems.append("PROVIDER_SUBSTITUTION")
        if not (proof["Software"] and "llvmpipe" in proof["Adapter"].lower()):
            problems.append("ADAPTER_MISMATCH")
        if proof["Armed"] is not True:
            problems.append("VALIDATION_NOT_ARMED")
        if proof["NativeSha256"] != digest:
            problems.append("NATIVE_DIGEST_MISMATCH")
        if not proof["CompletionFences"] or (provider == "control" and not proof["MsaaFour"]):
            problems.append("REFERENCE_CAPABILITY_MISSING")
    tests = list(result_rows(sorted(results.glob("*.trx"))))
    totals = Counter(row["outcome"] for row in tests)
    discovered = count_discovered(discovery)
    if not discovered or not (totals["Passed"] or totals["Failed"]):
        problems.append("EMPTY_SELECTION")
    skipped = [{"test": row["test"], "reason": row["reason"]} for row in tests if row["outcome"] == "NotExecuted"]
    for skip in skipped:
        for capability in CAPABILITIES:
            if capability in skip["reason"] and not (provider == "candidate" and capability == "SupportedMsaaSampleCounts"
                                                       and devices and all(not proof["MsaaFour"] for proof in devices)):
                problems.append("UNEXPECTED_CAPABILITY_SKIP")
    errors = sum(proof["Errors"] for proof in devices)
    if not log.is_file():
        problems.append("VALIDATION_LOG_MISSING")
    else:
        with log.open(errors="replace") as lines:
            errors += sum(ERROR_LINE.search(line) is not None for line in lines)
    if errors:
        problems.append("VALIDATION_ERRORS")

    records = [json.loads(line) for path in sorted(observations.glob("refusals-*.jsonl"))
               for line in path.read_text().splitlines()]
    refusals = []
    for row in tests:
        if row["outcome"] != "Failed":
            continue
        for entry in records:
            # VSTest carries the exception text and source stack, while the observed object carries the identifiers.
            if (entry["site"] and entry["site"] in row["stack"] and entry["type"] in row["reason"]
                    and entry["message"] in row["reason"]):
                item = {"test": row["test"], **{key: entry[key] for key in
                       ("call", "family", "type", "reason", "identifiers")}}
                if item not in refusals:
                    refusals.append(item)
    return {"provider": provider, "devices": devices, "discovered": discovered,
            "executed": totals["Passed"] + totals["Failed"], "outcomes": dict(totals),
            "skipped": skipped, "validation_errors": errors, "refusals": refusals, "problems": sorted(set(problems))}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    stage = commands.add_parser("stage")
    stage.add_argument("library", type=Path)
    stage.add_argument("--checkout", type=Path, default=Path.cwd())
    probe = commands.add_parser("probe")
    probe.add_argument("results", type=Path)
    check = commands.add_parser("check")
    check.add_argument("provider", choices=PROVIDERS)
    check.add_argument("observations", type=Path)
    check.add_argument("results", type=Path)
    check.add_argument("log", type=Path)
    check.add_argument("output", type=Path)
    check.add_argument("--library", type=Path)
    check.add_argument("--discovery", type=Path, required=True)
    check.add_argument("--validation", choices=["strict", "sync"], required=True)
    args = parser.parse_args()
    if args.command == "stage":
        stage_hosts(args.library, args.checkout)
        return 0

    if args.command == "probe":
        rows = list(result_rows(args.results.glob("*.trx")))
        if len(rows) != 1 or rows[0]["outcome"] != "Passed":
            print("::error::The Vulkan device identity probe did not pass.")
            return 1
        return 0

    if (args.provider == "candidate") != bool(args.library):
        parser.error("A verified library is required for the candidate")
    digest = hashlib.sha256(args.library.read_bytes()).hexdigest() if args.library else None
    result = receipt(args.provider, args.observations, args.results, args.log, digest, args.discovery)
    result["native_sha256"] = digest
    result["validation_mode"] = args.validation
    result["tree"] = subprocess.check_output(["git", "rev-parse", "HEAD^{tree}"], text=True).strip()
    result["native_inputs"] = subprocess.check_output(["git", "rev-parse", "HEAD:native"], text=True).strip()
    result["packages"] = subprocess.check_output(["dpkg-query", "-W", "-f=${Package}=${Version}\n", *PACKAGES],
                                                  text=True).splitlines()
    args.output.write_text(json.dumps(result, indent=2, sort_keys=True) + "\n")
    print(f"Vulkan {args.provider} {args.validation}: {result['outcomes']}, "
          f"{result['validation_errors']} errors, {len(result['refusals'])} classified refusals")
    for problem in result["problems"]:
        print(f"::error::{problem}")
    return bool(result["problems"])


if __name__ == "__main__":
    raise SystemExit(main())
