"""Run the two #2337 controls on the Windows runner that observed the failure."""

import argparse
from collections import Counter
import json
from pathlib import Path
import os
import re
import shlex
import signal
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET

from vulkan_suite_results import TRX, result_rows


ASSEMBLY = "KhaozEngine.Render.Tests"
CLASS = "KhaozEngine.Tests.Gpu.WaterOpticsTriangleFullRenderGpuTests"
METHODS = (
    f"{CLASS}.FullSceneMode2MatchesAffineControlAndLiteralWetDryCoverage",
    f"{CLASS}.AlternatingKindsOnFocusedAndClipmapMatchIndependentControlInBothQueueOrders",
)
CAPS = ("avx2", "f16c", "avx512f", "avx512vl", "avx512bw", "avx512dq")
TIMEOUT = 125
SUITE_SETTINGS = (
    "KE_NATIVE_RENDER_TESTS", "KE_NATIVE_TESTS", "KE_VULKAN_TEST_PROVIDER", "KE_VULKAN_SUITE_EVIDENCE",
    "KE_GPU_TESTS", "KE_GRAPHICS_BACKEND", "KE_VULKAN_DEVICE", "KE_VULKAN_REQUIRED", "KE_VULKAN_VALIDATION",
    "KE_POOL_WATCH", "KE_POOL_WATCH_DIR", "KE_POOL_WATCH_DUMP", "KE_UPDATE_GOLDENS", "KE_RENDERER",
    "KE_TEST_BUILD_ARGS", "KE_TEST_EXTRA_ARGS",
)
READINGS = {
    "control_green": "Control green. The failure did not recur on this host, so the second start is inconclusive.",
    "incomplete": "Inconclusive. The same water test did not fail in the control or a start did not complete.",
    "cpu_unconfirmed": "Inconclusive. The Mesa dump did not confirm the intended CPU feature change.",
    "without_avx512": "Red on a machine where Mesa uses no AVX-512. The failure does not need it, whatever the second start says.",
    "avx512_implicated": "Red then green. The AVX-512-enabled path is very likely involved on this host.",
    "avx512_not_required": "Red then red. The same test fails with AVX-512 off, so the failure does not require it.",
    "different_failure": "Inconclusive. A different water test failed with AVX-512 off.",
}


def suite_failures(suite_results):
    failures = set()
    for path in suite_results.rglob("*.trx"):
        try:
            failures.update(row["method"] for row in result_rows([path])
                            if row["assembly"] == ASSEMBLY and row["outcome"] == "Failed"
                            and row["method"] in METHODS)
        except (ET.ParseError, OSError, KeyError, AttributeError) as error:
            print(f"#2337 could not read {path.name}: {error}", file=sys.stderr)
    return failures


def arm_comparison(status, results, destination):
    if status == 0 or not suite_failures(results):
        return False
    settings = {key: os.environ[key] for key in SUITE_SETTINGS if key in os.environ}
    destination.write_text(json.dumps(settings), encoding="utf-8")
    return True


def stop_process_tree(process):
    if os.name == "nt":
        try:
            subprocess.run(["taskkill.exe", "/F", "/T", "/PID", str(process.pid)],
                           stdin=subprocess.DEVNULL, timeout=6, check=True)
        except (OSError, subprocess.SubprocessError) as error:
            print(f"#2337 could not terminate the Windows process tree: {error}", flush=True)
    else:
        try:
            os.killpg(process.pid, signal.SIGKILL)
        except ProcessLookupError:
            pass
    if process.poll() is None:
        process.kill()
    process.wait(timeout=6)


def run_trial(command, folder, settings, override):
    folder.mkdir()
    environment = {key: value for key, value in os.environ.items() if key not in SUITE_SETTINGS}
    environment.update({key: settings[key] for key in SUITE_SETTINGS if key in settings})
    native = environment.get("KE_NATIVE_RENDER_TESTS") == "1"
    if native:
        environment.pop("KE_VULKAN_SUITE_EVIDENCE", None)
        environment["KE_NATIVE_TESTS"] = "1"
    elif environment.get("KE_VULKAN_SUITE_EVIDENCE"):
        observations = folder / "vulkan-observations"
        observations.mkdir()
        environment["KE_VULKAN_SUITE_EVIDENCE"] = str(observations)
    environment.update(KE_GOLDEN_EVIDENCE_DIR=str(folder / "pictures"), KE_POOL_WATCH_DIR=str(folder / "pool-watch"),
                       KE_VULKAN_PIPELINE_CACHE="off", MESA_SHADER_CACHE_DISABLE="true", GALLIUM_DUMP_CPU="true")
    if override is not None:
        environment["GALLIUM_OVERRIDE_CPU_CAPS"] = override
    build = [] if native else shlex.split(environment.get("KE_TEST_BUILD_ARGS", ""))
    run_settings = [] if native else shlex.split(environment.get("KE_TEST_EXTRA_ARGS", ""))
    test_filter = "|".join(f"FullyQualifiedName={method}" for method in METHODS)
    args = [*command, "test", f"{ASSEMBLY}/{ASSEMBLY}.csproj", "-c", "Release", "--no-build", "--no-restore",
            *build, "--filter", test_filter, "--blame", "--results-directory", str(folder),
            "--logger", "trx;LogFileName=water.trx", "--logger", "console;verbosity=detailed", *(run_settings or ["--"]),
            "RunConfiguration.CaptureStandardOutput=true", "RunConfiguration.ForwardStandardOutput=true"]
    print(f"#2337 {folder.name} started", flush=True)
    log = folder / "test-output.log"
    try:
        with log.open("wb") as output:
            with subprocess.Popen(args, env=environment, stdin=subprocess.DEVNULL, stdout=output,
                                  stderr=subprocess.STDOUT, start_new_session=os.name != "nt") as process:
                try:
                    status = process.wait(timeout=TIMEOUT)
                except subprocess.TimeoutExpired:
                    stop_process_tree(process)
                    status = "timed out"
    except (OSError, subprocess.SubprocessError) as error:
        print(f"#2337 {folder.name} process error: {error}", flush=True)
        status = "process error"

    caps = report_driver_caps(folder.name, log)
    outcome, failures = trial_outcome(folder / "water.trx", status)
    print(f"#2337 {folder.name} outcome: {outcome} (process status {status})", flush=True)
    return {"outcome": outcome, "failures": sorted(failures), "mesa_cpu_flags": caps, "process_status": status}


def report_driver_caps(label, path):
    found = {name: set() for name in CAPS}
    if path.is_file():
        with path.open(encoding="utf-8", errors="replace") as log:
            for line in log:
                match = re.search(r"util_cpu_caps\.has_(avx2|f16c|avx512f|avx512vl|avx512bw|avx512dq)\s*=\s*([01])\s*$",
                                  line)
                if match:
                    found[match[1]].add(int(match[2]))
    caps = {name: next(iter(values)) for name, values in found.items() if len(values) == 1}
    values = " ".join(f"{name}={caps.get(name, 'unavailable')}" for name in CAPS)
    print(f"#2337 {label} Mesa effective CPU flags: {values}. The Mesa release dump omits FMA.", flush=True)
    return caps


def trial_outcome(trx, status):
    if status not in (0, 1):
        return "incomplete", set()
    try:
        root = ET.parse(trx).getroot()
        summary = root.find(TRX + "ResultSummary")
        counters = summary.find(TRX + "Counters")
        if summary.get("outcome") not in ("Completed", "Failed") or any(
                counters.get(key, "0") != "0" for key in ("aborted", "error", "timeout", "disconnected")):
            return "incomplete", set()
        rows = list(result_rows([trx]))
        if Counter(row["method"] for row in rows) != Counter(METHODS) or any(
                row["assembly"] != ASSEMBLY or row["outcome"] not in ("Passed", "Failed") for row in rows):
            return "incomplete", set()
        failures = {row["method"] for row in rows if row["outcome"] == "Failed"}
        if bool(failures) != (status == 1):
            return "incomplete", set()
        return ("red" if failures else "green"), failures
    except (ET.ParseError, OSError, KeyError, AttributeError):
        return "incomplete", set()


def compare(suite_results, evidence, settings, command=("dotnet",)):
    original = suite_failures(suite_results)
    if not original:
        return
    evidence.mkdir(parents=True, exist_ok=True)
    output = Path(tempfile.mkdtemp(prefix="water-2337-comparison-", dir=evidence.resolve()))
    print(f"#2337 comparison evidence: {output}", flush=True)
    control = run_trial(command, output / "control", settings, None)
    masked = run_trial(command, output / "avx512-off", settings, "avx")
    reading = interpret(original, control, masked)
    print(f"#2337 control={control['outcome']}, AVX-512 off={masked['outcome']}. {READINGS[reading]}", flush=True)
    result = {"original_failures": sorted(original), "control": control, "avx512_off": masked, "reading": reading}
    (output / "comparison.json").write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")


def interpret(original, control, masked):
    if control["outcome"] == "green":
        return "control_green"
    reproduced = original.intersection(control["failures"])
    baseline_caps, masked_caps = control["mesa_cpu_flags"], masked["mesa_cpu_flags"]
    if reproduced and baseline_caps.get("avx512f") == 0:
        return "without_avx512"
    if not reproduced or masked["outcome"] == "incomplete":
        return "incomplete"
    if baseline_caps.get("avx512f") != 1 or any(masked_caps.get(key) != 0 for key in CAPS[2:]) or any(
            key not in baseline_caps or baseline_caps[key] != masked_caps.get(key) for key in CAPS[:2]):
        return "cpu_unconfirmed"
    if masked["outcome"] == "green":
        return "avx512_implicated"
    return "avx512_not_required" if reproduced.intersection(masked["failures"]) else "different_failure"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="mode", required=True)
    gate = commands.add_parser("gate")
    gate.add_argument("status", type=int)
    gate.add_argument("results", type=Path)
    gate.add_argument("settings", type=Path)
    run = commands.add_parser("compare")
    run.add_argument("results", type=Path)
    run.add_argument("settings", type=Path)
    run.add_argument("evidence", type=Path)
    args = parser.parse_args()
    if args.mode == "gate":
        if arm_comparison(args.status, args.results, args.settings):
            print("water-comparison=true")
    else:
        compare(args.results, args.evidence, json.loads(args.settings.read_text(encoding="utf-8")))


if __name__ == "__main__":
    main()
