#!/usr/bin/env python3
"""Build and run the selected golden tests against the qualified desktop packages."""

import argparse
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
from zipfile import BadZipFile

from ci_product_pr_routes import DESKTOP_PACKED_GOLDEN_RECEIPT
from packed_gpu_assets import CellRefusal, LIBRARIES, check_hash, read_feed, read_json, require, sha256
from packed_gpu_golden_build import build, write_json
from packed_gpu_golden_evidence import (identity, packed_verdict, require_feed_stage, stage_feed, stage_inputs,
                                        verified_inputs)
from packed_gpu_workspace import ROOT, process_env, sdk_environment, workspace
from vulkan_suite_discovery import host_cases
from vulkan_suite_results import discoveries, reconcile, result_rows

WINDOWS_ENV = ("KE_VULKAN_SUITE_LOADER", "KE_VULKAN_SUITE_SYSTEM_LOADER", "KHAOZ_NATIVE_VULKAN_LOADER",
               "VK_DRIVER_FILES", "VK_ICD_FILENAMES", "VK_LAYER_PATH")
BASE_ENV = {"KE_GPU_TESTS": "1", "KE_RUNTIME_IMAGE_CODEC": "managed"}


def dotnet_path():
    executable = shutil.which("dotnet")
    require(executable, "SDK_MISSING")
    return Path(executable).resolve()


def prepare(args, dotnet):
    feed = args.feed.resolve()
    work = args.work.resolve()
    manifest_path = feed / "manifest.json"
    check_hash(manifest_path, args.feed_sha256, "FEED_MANIFEST_HASH")
    manifest, packages, digest = read_feed(feed, manifest_path, args.rid)
    if args.command == "windows":
        require_feed_stage(manifest, read_json(args.fixtures / "stage.json"), digest, args.rid)
    workspace(work, feed)
    write_json(work / "evidence/feed.json", manifest)
    return build(work, feed, manifest, packages, digest, args.rid, args.fixtures.resolve(), dotnet)


def test_process(dotnet, work, expected, selection, output, environment, *, discover=False):
    output.mkdir(parents=True, exist_ok=True)
    project = Path(expected["Project"])
    args = [dotnet, "test", project, "-c", "Release", "--no-build", "-m:1", "--filter", selection]
    if discover:
        args += ["--list-tests", "--diag", output / "discovery.log", "--", "xUnit.InternalDiagnosticMessages=true"]
        log = output / "list.log"
    else:
        args += ["--blame", "--logger", "trx;LogFileName=goldens.trx", "--logger", "console;verbosity=detailed",
                 "--results-directory", output, "--", "RunConfiguration.MaxCpuCount=1",
                 "xUnit.ParallelizeTestCollections=false"]
        log = output / "suite.log"
        environment = {**environment, "KE_PACKED_GOLDEN_EXPECTED": str(work / "evidence/expected.json"),
                       "KE_PACKED_GOLDEN_EVIDENCE": str(output)}
    with log.open("w", encoding="utf-8") as stream:
        print(subprocess.list2cmdline(list(map(str, args))), file=stream, flush=True)
        status = subprocess.run(args, cwd=project.parent, env={**sdk_environment(work), **BASE_ENV, **environment},
                                stdout=stream, stderr=subprocess.STDOUT).returncode
    if discover:
        require(status == 0, "DISCOVERY_EXIT", actual=status, log=str(log))
        cases = sorted(row for file in output.glob("discovery.host.*.log") for row in host_cases(file))
        require(cases and len(set(cases)) == len(cases), "DISCOVERY_CENSUS", log=str(log))
        (output / "discovery.jsonl").write_text("".join(json.dumps(row) + "\n" for row in cases), encoding="utf-8")
    return status


def tool(name, *args, check=True):
    return subprocess.run([sys.executable, "-B", ROOT / "scripts" / name, *args], cwd=ROOT, check=check,
                          text=True, capture_output=check)


def windows(args):
    dotnet = dotnet_path()
    work = args.work.resolve()
    results = args.results.resolve()
    frozen_args = (args.fixtures.resolve(), args.inputs_sha256, args.reference.resolve(), results / "profile.json",
                   args.reference_sha256, args.suite_sha256)
    frozen, bake = verified_inputs(*frozen_args)
    expected = prepare(args, dotnet)
    selection = tool("vulkan-headless-evidence.py", "golden-filter").stdout.strip()
    golden_classes = set(re.findall(r"FullyQualifiedName~\.([^.]+)\.", selection))
    selection = tool("gpu-test-shards.py", "comparison-filter", selection).stdout.strip() + "&VulkanFixture!=Window"
    environment = {**process_env(WINDOWS_ENV), "KE_GRAPHICS_BACKEND": "vulkan-native", "KE_VULKAN_DEVICE": "llvmpipe",
                   "KE_VULKAN_REQUIRED": "1", "KE_VULKAN_VALIDATION": "strict", "KE_NATIVE_PHYSICS": "1",
                   "KE_VULKAN_GOLDEN_REFERENCE": str(args.reference.resolve() / "grids")}
    problems = []
    for provider in ("control", "candidate"):
        output = results / provider
        selected = {**environment, "KE_VULKAN_TEST_PROVIDER": provider}
        test_process(dotnet, work, expected, selection, output, selected, discover=True)
        execution = {**selected, "KE_VULKAN_SUITE_EVIDENCE": str(output / "observations"),
                     "KE_GOLDEN_EVIDENCE_DIR": str(output / "golden-evidence")}
        (output / "observations").mkdir()
        status = test_process(dotnet, work, expected, selection, output, execution)
        library = ["--library", expected["Native"]["Path"]] if provider == "candidate" else []
        check = tool("vulkan-suite-evidence.py", "check", provider, output / "observations", output,
                     output / "suite.json", "--validation", "strict", "--scope", "focused", "--profile",
                     results / "profile.json", "--discovery", output / "discovery.jsonl",
                     "--differential-test-exit", str(status), *library, check=False)
        if check.returncode:
            problems.append(provider)
    verified_inputs(*frozen_args)
    require(not problems, "PACKED_SUITE_EVIDENCE", providers=problems)
    verdict = packed_verdict(results, frozen, bake, expected, golden_classes)
    write_json(results / DESKTOP_PACKED_GOLDEN_RECEIPT, {
        **verdict, "feed_sha256": args.feed_sha256, "reference_sha256": args.reference_sha256,
        "bake_sha256": args.suite_sha256, "inputs_sha256": args.inputs_sha256,
    })
    print(f"Packed Windows Vulkan goldens passed. {verdict['goldens']}")
    for label, exceptions in verdict["differential"].items():
        print(f"{label}: {len(exceptions['matched_failures'])} matched failures, "
              f"{len(exceptions['approved_provider_skips'])} approved skips")


def metal(args):
    work = args.work.resolve()
    expected = read_json(work / "evidence/expected.json")
    require(expected["Native"]["Rid"] == "osx-arm64", "LOCAL_METAL_RID")
    dotnet = dotnet_path()
    output = args.results.resolve()
    environment = {"KE_GRAPHICS_BACKEND": "metal-native", "MTL_DEBUG_LAYER": "1", "KE_METAL_VALIDATION": "on",
                   "KE_GOLDEN_EVIDENCE_DIR": str(output / "golden-evidence")}
    test_process(dotnet, work, expected, args.filter, output, environment, discover=True)
    status = test_process(dotnet, work, expected, args.filter, output, environment)
    identity(output, expected)
    census = discoveries(output / "discovery.jsonl")
    rows = list(result_rows(output.glob("*.trx")))
    require(status == 0 and not any(reconcile(census, rows).values()) and rows
            and {row["outcome"] for row in rows} == {"Passed"},
            "LOCAL_GOLDEN_FAILURE", status=status, found=len(rows))
    print(f"Packed Metal goldens passed: {len(rows)}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    feed = commands.add_parser("stage-feed")
    feed.add_argument("feed", type=Path)
    feed.add_argument("manifest_sha256")
    feed.add_argument("rid", choices=LIBRARIES)
    feed.add_argument("product_run", type=int)
    feed.add_argument("branch")
    feed.add_argument("output", type=Path)
    stage = commands.add_parser("stage-inputs")
    for name in ("shaders", "suite", "reference", "stage", "output"):
        stage.add_argument(name, type=Path)
    for name in ("build", "windows"):
        command = commands.add_parser(name)
        for path in ("feed", "work", "fixtures"):
            command.add_argument(f"--{path}", type=Path, required=True)
        command.add_argument("--feed-sha256", required=True)
        if name == "build":
            command.add_argument("--rid", required=True, choices=LIBRARIES)
        else:
            command.set_defaults(rid="win-x64")
            command.add_argument("--results", type=Path, required=True)
            command.add_argument("--reference", type=Path, required=True)
            for digest in ("inputs", "reference", "suite"):
                command.add_argument(f"--{digest}-sha256", required=True)
    local = commands.add_parser("metal")
    local.add_argument("--work", type=Path, required=True)
    local.add_argument("--results", type=Path, required=True)
    local.add_argument("--filter", required=True)
    args = parser.parse_args()
    try:
        if args.command == "stage-feed":
            stage_feed(args.feed.resolve(), args.manifest_sha256, args.rid, args.product_run, args.branch, args.output)
        elif args.command == "stage-inputs":
            stage_inputs(args.shaders, args.suite, args.reference, args.stage, args.output)
            print(f"inputs-sha256={sha256(args.output / 'inputs.json')}")
        elif args.command == "build":
            prepare(args, dotnet_path())
        elif args.command == "metal":
            metal(args)
        else:
            windows(args)
    except (OSError, ValueError, KeyError, BadZipFile, subprocess.SubprocessError) as error:
        record = error.record() if isinstance(error, CellRefusal) else {"reason": "GOLDEN_PROOF", "detail": str(error)}
        if args.command == "windows":
            write_json(args.results / DESKTOP_PACKED_GOLDEN_RECEIPT, {"goldens": {"verdict": "failed"}, "refusal": record})
        print(json.dumps(record, sort_keys=True), file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
