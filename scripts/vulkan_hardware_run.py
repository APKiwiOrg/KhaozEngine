"""Run the stages on the machine with the graphics driver and record what each one proved."""

from collections import Counter
from dataclasses import replace
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import struct
import subprocess
import sys
import time
import xml.etree.ElementTree as ET

from vulkan_crash_stack import STACK_SECONDS, capture
from vulkan_hardware_host import KEEP_DRIVER, environment, launch, test_command
from vulkan_hardware_plan import (ADAPTERS, CACHE_STARTS, COMPLETE, DRIVER_MISSING, FENCE, HARDWARE, IDLE, LAYER_MISSING,
                                  NAMED, ROUTES, TRACE, TRACED, WATCHED, windows)
from vulkan_suite_results import discoveries, reconcile, result_rows

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "native/probes/window-system"))
from compare_receipts import PHASES, UNMINIMIZED, check_frame, check_successor, check_window

PROVIDERS = {"control": ("VulkanBackendProvider", "VulkanGpuDevice"), "candidate": ("CppVulkanProvider", "CppGpuDevice")}
WINDOW_HOSTS = {"silk": "silk", "sdl": "native"}
ADAPTER_KEYS = ("name", "vendor", "device", "device_type", "driver_id", "driver_name", "driver_info", "driver_version",
                "api_version")
VK_ERROR_INCOMPATIBLE_DRIVER = -9
RESULT_LINE = re.compile(r"\s+(Passed|Failed|Skipped) \S")
# A session that reached its limit still needs time to write its results.
GRACE_SECONDS = 40
# How far the repeat of red tests may go past the clock that ends the other stages.
RECHECK_SECONDS = 180
RELOAD_SECONDS = 60
# Software gets through a fraction of these long runs, and each of its processes still has to finish a test.
SOFTWARE_SECONDS = 90
# A case with a process of its own that hangs may take the first of these. A native one that has less than the second left
# is not started.
CASE_SECONDS, SHORTEST_CASE = 60, 15
# The first crash may also have to install the debugger. After it a stack takes about a second.
LATER_STACK_SECONDS = 15
# What the stages before the window leave it. A window or a loader query that hangs may not take more than its share.
WINDOW_RESERVE, WINDOW_SLACK, WINDOW_SECONDS, QUERY_SECONDS = 180, 20, 45, 5


def digest(path):
    # The paid Linux image has Python 3.10, which lacks hashlib.file_digest.
    return hashlib.sha256(path.read_bytes()).hexdigest()


def write(path, record):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(record, indent=2, sort_keys=True) + "\n", encoding="utf-8")


class Session:
    """The facts one machine keeps between its steps."""

    def __init__(self, bundle):
        self.bundle = bundle
        self.path = bundle.evidence / "session.json"
        self.state = json.loads(self.path.read_text(encoding="utf-8")) if self.path.is_file() else None
        self.stack_seconds = STACK_SECONDS

    def save(self):
        write(self.path, self.state)

    def stop(self, reason):
        self.state["stopped"] = reason
        self.save()
        print(f"::error::Stopped: {reason}", flush=True)

    @property
    def kind(self):
        return self.state["kind"]

    def seconds_left(self):
        return self.state["deadline"] - time.time()


def begin(bundle, kind, minutes, since=None, fences=False):
    session = Session(bundle)
    if session.state is not None:
        raise ValueError("This machine already began a run")
    expected = bundle.facts["qualification"]["sha256"]
    for image in bundle.facts["images"]:
        if digest(bundle.root / image) != expected:
            raise ValueError(f"{image} is not the qualified native library")
    if bundle.windows:
        register_layer(bundle.layer)
    shutil.rmtree(bundle.pipelines, ignore_errors=True)
    began = since or time.time()
    routes = ROUTES[kind, bundle.facts["system"]]
    session.state = {"kind": kind, "began": began, "deadline": began + minutes * 60, "stopped": None, "adapter": None,
                     "gpu_kept_on": keep_gpu_on() if kind == HARDWARE and not bundle.windows else None,
                     "validation": False, "routes": dict.fromkeys(routes, FENCE) if fences else routes,
                     "github_run": os.environ.get("GITHUB_RUN_ID"),
                     "runner": os.environ.get("RUNNER_NAME")}
    session.save()
    write(bundle.evidence / "bundle.json", bundle.facts)
    producer = bundle.facts["qualification"]["producer"]
    print(f"{kind} run of commit {bundle.facts['source']['commit']} on {bundle.facts['system']}, library {expected} "
          f"from Product CI run {producer['run']}, {session.seconds_left() / 60:.1f} of {minutes} minutes left")
    return 0


def keep_gpu_on():
    """Without a client NVIDIA's Linux driver shuts the GPU down, and the next device waits 1 to 3 seconds for it."""
    # https://docs.nvidia.com/deploy/driver-persistence/overview.html
    try:
        ended = subprocess.run(["sudo", "-n", "nvidia-smi", "-pm", "1"], capture_output=True, text=True, timeout=30,
                               check=False)
    except (OSError, subprocess.TimeoutExpired) as error:
        print(f"::warning::The GPU restarts for every device, which costs seconds each: {error}")
        return False
    print(f"nvidia-smi -pm 1: {(ended.stdout + ended.stderr).strip()}")
    return ended.returncode == 0


def register_layer(manifest):
    # The loader ignores VK_LAYER_PATH in an elevated process, and hosted Windows runners are elevated.
    import winreg

    with winreg.CreateKeyEx(winreg.HKEY_LOCAL_MACHINE, r"SOFTWARE\Khronos\Vulkan\ExplicitLayers", 0,
                            winreg.KEY_WRITE | winreg.KEY_WOW64_64KEY) as key:
        winreg.SetValueEx(key, str(manifest), 0, winreg.REG_DWORD, 0)


def read_lines(path):
    return [json.loads(line) for line in path.read_text(encoding="utf-8").splitlines()] if path.is_file() else []


def adapter_problems(device, kind):
    expected = ADAPTERS[kind]
    problems = []
    if device.get("vendor") != expected.vendor or device.get("driver_id") != expected.driver_id:
        problems.append("ADAPTER_MISMATCH")
    elif not device.get("driver_info") or not device.get("driver_version"):
        problems.append("DRIVER_VERSION_MISSING")
    return problems


def lost_driver(trace):
    """Whether one process found no driver any more after the same driver had opened for it."""
    opened = False
    for row in trace:
        opened |= row["kind"] == "instance"
        if opened and row["kind"] == "instance_refused" and row["result"] == VK_ERROR_INCOMPATIBLE_DRIVER:
            return True
    return False


def seen_devices(observations, kind):
    """The instances and adapters that the audit library saw opened, and what is wrong with them."""
    traces = [read_lines(path) for path in observations.glob("vulkan-*.jsonl")]
    devices = [row for trace in traces for row in trace if row["kind"] == "device"]
    adapters = {json.dumps({key: device.get(key) for key in ADAPTER_KEYS}, sort_keys=True) for device in devices}
    problems = {problem for device in devices for problem in adapter_problems(device, kind)}
    if any(map(lost_driver, traces)):
        problems.add("DRIVER_LOST")
    # The test host opens the devices. What the driver refused did not start anything.
    seeds = max(([row["seed"] for row in trace if row["kind"] == "pipeline_cache" and row["result"] == 0]
                 for trace in traces), key=len, default=[])
    return ({"adapters": [json.loads(row) for row in sorted(adapters)], "devices_opened": len(devices),
             "cache_bytes": {"first": seeds[0], "last": seeds[-1]} if seeds else None,
             "most_instances": max((sum(row["kind"] == "instance" for row in trace) for trace in traces), default=0)},
            problems)


def inspect(folder, run, kind, library):
    """Read which provider, library and adapter the test processes of one run really used."""
    observations = folder / "observations"
    seen, problems = seen_devices(observations, kind)
    errors, proofs = [], 0
    for path in sorted(observations.glob("*.device.json")):
        proof = json.loads(path.read_text(encoding="utf-8"))
        proofs += 1
        if (proof["Provider"], proof["Device"]) != PROVIDERS[run.provider]:
            problems.add("PROVIDER_SUBSTITUTION")
        if run.provider == "candidate" and proof["NativeSha256"] != library:
            problems.add("NATIVE_LIBRARY_SUBSTITUTION")
        pumps = path.with_name(path.name.replace(".device.json", ".pumps.json"))
        for pump in json.loads(pumps.read_text(encoding="utf-8")) if pumps.is_file() else []:
            if pump["Purpose"] == 0 and pump["Errors"]:
                errors += [{"vuid": event["Vuid"], "method": event["Method"]} for event in pump.get("ErrorEvents") or []]
    if not proofs or not seen["devices_opened"]:
        problems.add("DEVICE_PROOF_MISSING")
    return {**seen, "problems": sorted(problems), "validation_errors": errors}


def outcomes(bundle, run, folder):
    inventory = discoveries(bundle.inventory(run))
    names = {row[0].casefold(): row[0] for row in inventory} if bundle.windows else None
    path = folder / "results.trx"
    try:
        rows = list(result_rows([path] if path.is_file() else [], assemblies=names))
    except ET.ParseError:
        rows = []
    census = reconcile(inventory, rows)
    failed = [{"method": row["method"], "test": row["test"], "assembly": row["assembly"], "reason": row["reason"][:2000]}
              for row in rows if row["outcome"] == "Failed"]
    skipped = [{"test": row["test"], "reason": row["reason"][:300]} for row in rows
               if row["outcome"] not in ("Passed", "Failed")]
    return {"selected": sum(inventory.values()) or len(rows), "outcomes": dict(Counter(row["outcome"] for row in rows)),
            "passed": sorted(row["test"] for row in rows if row["outcome"] == "Passed") if not inventory else [],
            "not_run": [case[2] for case in census["missing"]], "failed": failed, "skipped": skipped,
            "unfinished": sorted({case[1] for case in census["missing"]}),
            "named": named(rows, census["missing"]),
            "watched": {name: row["outcome"] for name in WATCHED for row in rows if row["method"].endswith(f".{name}")}}


def named(rows, missing):
    """The results of the contract tests that the verdict names, counted for each."""
    results = [(row["method"], row["outcome"]) for row in rows] + [(case[1], "NotRun") for case in missing]
    counts = {name: Counter(outcome for method, outcome in results if method.endswith(f".{name}")) for name in NAMED}
    return {name: dict(found) for name, found in counts.items() if found}


def unrecorded(bundle, run):
    """The pictures the managed backend did not get to. Without a reference they count as not run."""
    if run.golden != "compare" or run.stage != "goldens":
        return []
    reference = bundle.evidence / run.stage / run.name.replace("compare", "reference") / "run.json"
    late = json.loads(reference.read_text(encoding="utf-8"))["unfinished"]
    return late + [method.removesuffix(TRACED) + TRACE for method in late if method.endswith(f".{TRACED}")]


def interrupted(folder):
    """The tests that were running when their process ended, from the record vstest keeps of the order."""
    return [case.get("Name") for path in folder.rglob("Sequence_*.xml") for case in ET.parse(path).iter("Test")
            if case.get("Completed") == "False"]


def broke_off(ending, failed, log):
    """Whether the test host died although each test has a result, for example while its fixtures tore the device down."""
    # The console exits 1 for a red test and for a dead host alike, but it names the second one.
    aborted = "Test Run Aborted" in log.read_text(encoding="utf-8", errors="replace")
    return aborted or ending.code not in (0, int(bool(failed)))


def run_tests(session, run, seconds=None, extra=()):
    bundle = session.bundle
    folder = bundle.evidence / run.stage / run.name
    folder.mkdir(parents=True)
    without = unrecorded(bundle, run)
    if without:
        excluded = "".join(f"&FullyQualifiedName!={method}" for method in without)
        run = replace(run, selection=f"({run.selection}){excluded}")
    if seconds is None:
        seconds = min(run.minutes * 60, session.seconds_left() - GRACE_SECONDS)
    record = {"stage": run.stage, "run": run.name, "provider": run.provider, "selection": run.selection,
              "validation": run.validation if session.state["validation"] or run.stage == "adapter" else ""}
    if run.golden:
        (bundle.evidence / "goldens/grids").mkdir(parents=True, exist_ok=True)
    if seconds < 20:
        record.update(ended="dropped", seconds=0)
        record.update(outcomes(bundle, run, folder))
    else:
        started = time.monotonic()
        env = {**environment(bundle, run, session.kind, folder, validation=bool(record["validation"])), **dict(extra)}
        command, limit = test_command(bundle, run, folder, seconds), seconds + GRACE_SECONDS
        if run.dumps:
            taken = capture(command, env, folder, limit, session.stack_seconds, show=RESULT_LINE.match)
            ending, elapsed = taken["ending"], taken["seconds"]
            record["stacks"] = {key: taken[key] for key in ("driver_kept", "crashes", "unread", "error") if key in taken}
            if taken["crashes"]:
                session.stack_seconds = LATER_STACK_SECONDS
        else:
            ending = launch(command, env, folder / "run.log", limit, show=RESULT_LINE.match)
            elapsed = time.monotonic() - started
        record.update(outcomes(bundle, run, folder))
        ended = ending.how
        if ended == "finished" and (set(record["unfinished"]) - set(without)
                                    or broke_off(ending, record["failed"], folder / "run.log")):
            ended = "limit" if elapsed >= seconds else "crashed"
        if record.get("stacks", {}).get("crashes") and ended == "finished":
            # The console reports no crash of a host that has sent its last result.
            ended = "crashed"
        record.update(ended=ended, exit=ending.code, seconds=round(elapsed, 1), peak_mb=ending.peak_mb,
                      free_mb=ending.free_mb, running=[] if ended == "finished" else interrupted(folder))
    # The fixture tests replace the loader with their own, so nothing reports the adapter they open.
    record["unproven"] = record["selected"] if run.loader == "fixture" else 0
    if run.loader == "audit" and record["ended"] != "dropped":
        record.update(inspect(folder, run, session.kind, bundle.facts["qualification"]["sha256"]))
        # A process that was gone before its first test proves nothing, and the next one gets its chance.
        ran = {"Passed", "Failed"} & set(record["outcomes"])
        if (ran or record["problems"] != ["DEVICE_PROOF_MISSING"]) and record["problems"] and run.stage != "adapter":
            session.stop(f"{run.stage}/{run.name} reported {', '.join(record['problems'])}")
    write(folder / "run.json", record)
    return record


def driver_model():
    """What Windows runs the GPU with: WDDM for graphics, TCC for computing alone, or nothing if no driver answers."""
    try:
        model = subprocess.run(["nvidia-smi", "--query-gpu=driver_model.current", "--format=csv,noheader"],
                               capture_output=True, text=True, timeout=30, check=True).stdout.strip()
    except (OSError, subprocess.SubprocessError) as error:
        print(f"::warning::The driver model is unknown: {error}", flush=True)
        return ""
    print(f"Driver model: {model}", flush=True)
    return model


def adapter(session, run):
    """Name the adapter the C++ provider opened. Nothing else runs on a machine that fails here."""
    model = driver_model() if session.bundle.windows and session.kind == HARDWARE else "WDDM"
    if "TCC" in model:
        session.stop(f"{DRIVER_MISSING}, Windows still has the one for computing alone")
        return None
    record = run_tests(session, run)
    session.state["validation"] = record["outcomes"].get("Passed") == 1
    if not session.state["validation"]:
        print("::warning::The device did not open under the validation layer. Trying once without it, to name the cause",
              flush=True)
        record = run_tests(session, replace(run, name="report-unvalidated", validation=""))
    for seen in record.get("adapters", []):
        session.state["adapter"] = seen
        print(f"Adapter: {seen['name']}, vendor 0x{seen['vendor']:04X}, driver ID {seen['driver_id']}, "
              f"driver {seen['driver_name']} {seen['driver_info']}, opened by the C++ provider, "
              f"validation layer {'on' if session.state['validation'] else 'unavailable'}", flush=True)
    session.save()
    failed = record.get("problems") or record["outcomes"].get("Passed") != 1
    if failed and not model:
        # No good machine is given back over a tool, so the device had to decide.
        session.stop(f"{DRIVER_MISSING}, nothing answers for the GPU and no device opened")
    elif failed:
        session.stop(f"no {session.kind} adapter: {', '.join(record.get('problems') or ['DEVICE_REPORT_FAILED'])}")
    elif not session.state["validation"]:
        session.stop(f"{LAYER_MISSING}, the device opens only without it, see adapter/report/run.log")
    elif not session.bundle.windows and (problem := reload_problem(count_reloads(session, run))):
        session.stop(f"{run.stage}/{run.name}: {problem}")
    elif session.kind != HARDWARE:
        print("::notice::This is a rehearsal, the adapter is llvmpipe. It says nothing about an NVIDIA driver", flush=True)
    return record


def count_reloads(session, run):
    """Open more instances in one process than NVIDIA's driver bears to be loaded, as the tests do and as a game does."""
    bundle, seen = session.bundle, {}
    kept = environment(bundle, run, session.kind)
    driver = kept["VK_DRIVER_FILES"]
    kept.update(VK_LOADER_DEBUG="error,warn,info,driver")
    if session.kind != HARDWARE:
        # The lavapipe of Ubuntu 24.04 never leaves a process, because glibc keeps a library with unique C++ symbols.
        # Mesa's virtio driver finds no device here and leaves with every instance.
        others = sorted(map(str, Path(driver).parent.glob("virtio_icd*.json")))
        kept["VK_DRIVER_FILES"] = os.pathsep.join([driver, *others])
    for name, env in (("kept", kept), ("unloading", {key: value for key, value in kept.items() if key != KEEP_DRIVER})):
        command = [sys.executable, "-B", Path(__file__).with_name("vulkan_driver_reload.py"), bundle.loader, driver]
        with (bundle.evidence / run.stage / f"reload-{name}.log").open("w", encoding="utf-8") as log:
            try:
                seen[name] = json.loads(subprocess.run([str(part) for part in command], env=env, stdout=subprocess.PIPE,
                                                       stderr=log, text=True, timeout=RELOAD_SECONDS, check=True).stdout)
            except (subprocess.SubprocessError, ValueError) as error:
                seen[name] = {"error": str(error)[-300:]}
        print(f"Driver library, {name}: {seen[name]}", flush=True)
    session.state["driver_reloads"] = seen
    session.save()
    return seen


def reload_problem(seen):
    kept = seen["kept"]
    held = kept.get("opened") and (kept["loads"], kept["unloads"], kept["refused"]) == (1, 0, None)
    return None if held else f"DRIVER_NOT_KEPT {kept}"


def fnv1a(data):
    """The hash that vulkan-suite-loader.cpp records of the bytes a cache starts with."""
    value = 0xCBF29CE484222325
    for byte in data:
        value = (value ^ byte) * 0x100000001B3 & 0xFFFFFFFFFFFFFFFF
    return f"{value:016x}"


def saved_cache(folder):
    """What one start left in the cache folder, read from the header that Vulkan prescribes."""
    files = list(folder.iterdir())
    data = files[0].read_bytes() if len(files) == 1 else b""
    if len(data) < 16:
        return {"files": len(files), "bytes": len(data), "header": None, "vendor": None, "hash": None}
    header, version, vendor, _ = struct.unpack_from("<4I", data)
    return {"files": 1, "bytes": len(data), "header": [header, version], "vendor": vendor, "hash": fnv1a(data)}


def cache_failures(start, before, kind):
    vendor = ADAPTERS[kind].vendor
    failures = [] if start["passed"] else ["the test did not pass"]
    if start["ended"] != "finished":
        # A process can die after the result of its test is written.
        failures.append(f"the process ended {start['ended']}")
    if start["header"] != [32, 1] or start["vendor"] != vendor:
        failures.append(f"no cache of this driver: {start['files']} files, header {start['header']}, vendor {start['vendor']}")
    elif start["bytes"] <= 32 and kind == HARDWARE:
        # lavapipe saves the header and never a pipeline.
        failures.append("the cache holds no pipeline")
    if before and (before["hash"] is None or [before["bytes"], 0, before["hash"]] not in start["seeds"]):
        failures.append(f"the driver did not take the {before['bytes']} saved bytes with hash {before['hash']}: {start['seeds']}")
    return failures


def test_seconds(folder):
    """The time of the tests themselves, without the start of the test console."""
    path = folder / "results.trx"
    durations = [row.get("duration", "0:0:0") for row in ET.parse(path).iter() if row.tag.endswith("}UnitTestResult")] \
        if path.is_file() else []
    return round(sum(float(part) * 60 ** place for duration in durations
                     for place, part in enumerate(reversed(duration.split(":")))), 3)


def run_cache(session, run, seconds):
    """Run one test in two processes on a cache folder of their own. The second has to take what the first one saved."""
    folder = session.bundle.evidence / run.stage / run.name
    files = folder / "files"
    files.mkdir(parents=True)
    began, starts = time.monotonic(), []
    # NVIDIA keeps a cache of its own, which can warm the second start as well. This variable is documented for OpenGL.
    extra = {"KE_VULKAN_PIPELINE_CACHE": str(files), "__GL_SHADER_DISK_CACHE": "0"}
    for name in CACHE_STARTS:
        # The test console says nothing of a process that dies in exit(). The collector sees it, and exists on Linux only.
        part = replace(run, kind="tests", name=f"{run.name}/{name}", dumps=not session.bundle.windows)
        record = run_tests(session, part, seconds - (time.monotonic() - began), extra)
        traces = [read_lines(path) for path in (folder / name / "observations").glob("vulkan-*.jsonl")]
        start = {"start": name, "ended": record["ended"], "stacks": record.get("stacks"), "passed": record["outcomes"] == {"Passed": 1},
                 "peak_mb": record.get("peak_mb", 0), "seconds": test_seconds(folder / name), **saved_cache(files),
                 "seeds": [[row["seed"], row["result"], row.get("hash")] for trace in traces for row in trace
                           if row["kind"] == "pipeline_cache"]}
        start["failures"] = ([] if record["ended"] == "dropped" else
                             cache_failures(start, starts[0] if starts else None, session.kind))
        starts.append(start)
        print(f"  {name}: {' '.join(start['failures']) or record['ended']}, {start['bytes']} bytes, "
              f"{start['seconds']} s, seeds {start['seeds']}", flush=True)
    ran = [start for start in starts if start["ended"] != "dropped"]
    failed = [start for start in ran if start["failures"]]
    ended = [start["ended"] for start in ran if start["ended"] != "finished"] + ["limit"] * (len(ran) < len(starts))
    record = {"stage": run.stage, "run": run.name, "provider": "candidate", "selected": len(starts), "starts": starts,
              "ended": ended[0] if ended else "failed" if failed else "passed", "validation": "",
              "seconds": round(time.monotonic() - began, 1), "peak_mb": max(start["peak_mb"] for start in starts),
              "outcomes": {"Passed": len(ran) - len(failed), "Failed": len(failed)},
              "not_run": [start["start"] for start in starts if start not in ran],
              "failed": [{"test": start["start"], "method": f"cache.{start['start']}", "assembly": "cache",
                          "reason": ". ".join(start["failures"])} for start in failed]}
    if stacks := [start["stacks"] for start in starts if start["stacks"]]:
        record["stacks"] = {**stacks[-1], **stacks[0], "crashes": [crash for seen in stacks for crash in seen["crashes"]],
                            "unread": sum(seen["unread"] for seen in stacks)}
    write(folder / "run.json", record)
    return record


def native_outcome(ending, seconds):
    """A case that the end of the group cuts off did not run. Only one that used up its own time hangs."""
    if ending.how == "hung" and seconds < CASE_SECONDS:
        return "NotRun"
    return "Passed" if (ending.how, ending.code) == ("finished", 0) else "Failed"


def run_native(session, run, seconds):
    bundle = session.bundle
    home = bundle.tools / "native"
    folder = bundle.evidence / run.stage / run.name
    started = time.monotonic()
    deadline = started + seconds
    observations = folder / "observations"
    observations.mkdir(parents=True)
    results, unproven = [], 0
    for case in bundle.facts["native_cases"]:
        env = {**environment(bundle, replace(run, loader="fixture"), session.kind),
               "LD_LIBRARY_PATH": f"{home}:{bundle.loader.parent}"}
        env.pop("KHAOZ_NATIVE_VULKAN_LOADER")
        env.update(case["env"])
        if case["name"].startswith("gpu.Device."):
            env.update(KHAOZ_NATIVE_VULKAN_LOADER=str(bundle.audit), KE_VULKAN_SUITE_SYSTEM_LOADER=str(bundle.loader),
                       KE_VULKAN_SUITE_EVIDENCE=str(observations))
        else:
            unproven += 1
        left = deadline - time.monotonic()
        if left < SHORTEST_CASE or not session.state["validation"]:
            results.append({"name": case["name"], "outcome": "NotRun", "seconds": 0})
            continue
        command = [home / case["command"][0], *case["command"][1:]]
        limit, began = min(CASE_SECONDS, left), time.monotonic()
        ending = launch(command, env, folder / f"{case['name']}.log", limit, cwd=home)
        outcome, took = native_outcome(ending, limit), round(time.monotonic() - began, 1)
        results.append({"name": case["name"], "outcome": outcome, "ending": ending, "seconds": took})
        print(f"  {outcome} {case['name']} in {took} s", flush=True)
    counts = Counter(row["outcome"] for row in results)
    seen, problems = seen_devices(observations, session.kind)
    if problems:
        session.stop(f"{run.stage}/{run.name} reported {', '.join(sorted(problems))}")
    record = {"stage": run.stage, "run": run.name, "provider": "candidate", "selected": len(results),
              "seconds": round(time.monotonic() - started, 1),
              "peak_mb": max((row["ending"].peak_mb for row in results if "ending" in row), default=0),
              "ended": "finished" if not counts["NotRun"] else "limit", "validation": "1",
              "outcomes": {key: value for key, value in counts.items() if key != "NotRun"},
              "not_run": [row["name"] for row in results if row["outcome"] == "NotRun"],
              "cases": [{key: row[key] for key in ("name", "outcome", "seconds")} for row in results],
              **seen, "problems": sorted(problems), "unproven": unproven if seen["devices_opened"] else len(results),
              "failed": [{"test": row["name"], "method": row["name"], "assembly": "native",
                          "reason": f"{row['ending'].how}, exit {row['ending'].code}"}
                         for row in results if row["outcome"] == "Failed"]}
    write(folder / "run.json", record)
    return record


def present_route(receipt):
    """What the opened device itself says about how it learns that a present is over."""
    features = receipt.get("deviceFeatures") or {}
    fence, idle = features.get("presentFence"), features.get("presentQueueIdle")
    return None if bool(fence) == bool(idle) else FENCE if fence else IDLE


def window_failures(receipt, code, provider, kind, host, session, expected):
    failures = [] if code == 0 else [f"exit:{code}"]
    if receipt.get("error"):
        return [*failures, f"error:{receipt['error'].get('operation')}"]
    failures += check_window(receipt, provider, kind, host)
    phases = {**PHASES, **({"unminimized": UNMINIMIZED} if kind == "Win32" else {})}
    frames = {frame.get("phase"): frame for frame in receipt.get("frames") or []}
    for phase, extent in phases.items():
        failures += [f"{phase}:{failure}" for failure in check_frame(frames.get(phase, {}), extent)]
    if host == "sdl":
        failures += check_successor(receipt.get("successor"), provider, kind, host)
    if receipt.get("driverId") != ADAPTERS[session.kind].driver_id:
        failures.append("driver")
    loaded = receipt.get("loadedNative") or {}
    if provider == "cpp" and loaded.get("sha256") != session.bundle.facts["qualification"]["sha256"]:
        failures.append("library")
    if provider == "cpp" and (route := present_route(receipt)) != expected:
        failures.append(f"route:{route or 'unknown'}")
    return failures


def window_seconds(count):
    return min(WINDOW_SECONDS, (WINDOW_RESERVE - WINDOW_SLACK - 2 * QUERY_SECONDS) // count)


def open_window(session, run, name, folder, seconds):
    bundle = session.bundle
    kind = "Win32" if bundle.windows else "X11"
    provider, host, loader = name.split("-")
    expected = session.state["routes"][loader]
    receipt_path = folder / f"{name}.json"
    env = environment(bundle, run, session.kind, validation=session.state["validation"])
    env.update(KE_WINDOW_PROVIDER=WINDOW_HOSTS[host], KE_VULKAN_PIPELINE_CACHE="off", KE_VULKAN_SPIRV_CACHE="off",
               KHAOZ_NATIVE_VULKAN_LOADER=str(bundle.loaders[loader]))
    if loader == "machine":
        # The managed backend and the window library find a loader by its name.
        env.pop("LD_LIBRARY_PATH", None)
    for key in ("KE_VULKAN_DEVICE", "KE_VULKAN_TEST_PROVIDER", "KE_VULKAN_SUITE_LOADER"):
        env.pop(key)
    command = [bundle.dotnet, bundle.tools / "window/VulkanWindowSmoke.dll", provider, kind, receipt_path]
    if not bundle.windows:
        env["XDG_SESSION_TYPE"] = "x11"
        command = ["xvfb-run", "-a", *command]
    try:
        ending = launch(command, env, folder / f"{name}.log", seconds)
    except OSError as error:
        return {"window": name, "failures": [f"launch:{error}"], "opened": False, "peak_mb": 0, "route": None,
                "expected": expected, "fence": None}
    try:
        receipt = json.loads(receipt_path.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        receipt = {"error": {"operation": "no receipt"}}
    failures = window_failures(receipt, ending.code if ending.how == "finished" else ending.how, provider, kind, host,
                               session, expected)
    if not session.state["validation"]:
        failures = [failure for failure in failures if failure.rpartition(":")[2] != "validation"]
    return {"window": name, "failures": failures, "opened": bool(receipt.get("frames")), "peak_mb": ending.peak_mb,
            "route": present_route(receipt), "expected": expected,
            "fence": (receipt.get("deviceFeatures") or {}).get("presentFence")}


def surface_maintenance(session, run, loader):
    """Whether a loader and the driver offer present fences. It explains a route and never stands for one."""
    query = [sys.executable, "-B", Path(__file__).with_name("vulkan_loader_extensions.py"), loader]
    try:
        listed = subprocess.run([str(part) for part in query], env=environment(session.bundle, run, session.kind),
                                capture_output=True, text=True, timeout=QUERY_SECONDS, check=True).stdout
    except subprocess.SubprocessError:
        return None
    return bool({"VK_KHR_surface_maintenance1", "VK_EXT_surface_maintenance1"} & set(json.loads(listed)))


def run_window(session, run):
    """The managed backend tells a machine that cannot present from a fault in the C++ backend."""
    folder = session.bundle.evidence / run.stage / run.name
    folder.mkdir(parents=True)
    started, results = time.monotonic(), []
    ours = windows(session.bundle.facts["system"])
    names = f"managed-silk-{ours[0].rpartition('-')[2]}", *ours
    seconds = window_seconds(len(names))
    if session.seconds_left() >= len(names) * seconds + 2 * QUERY_SECONDS:
        results = [open_window(session, run, name, folder, seconds) for name in names]
    cpp = [row for row in results if row["window"].startswith("cpp-")]
    failed = [row for row in cpp if row["failures"]]
    offered = {name: surface_maintenance(session, run, loader) for name, loader in session.bundle.loaders.items()}
    presentable = any(row["opened"] for row in results)
    verdict = "dropped" if not results else "passed" if not failed else "failed" if presentable else "unavailable"
    for row in results:
        print(f"  {row['window']}: {' '.join(row['failures']) or 'ok'}, {row['route'] or 'no route reported'}", flush=True)
    print(f"  surface maintenance: {offered}", flush=True)
    if not presentable:
        print(f"::error::NOT TESTED, window {verdict}: this is no pass. See the logs of this stage", flush=True)
    record = {"stage": run.stage, "run": run.name, "provider": "candidate", "ended": verdict, "selected": len(ours),
              "seconds": round(time.monotonic() - started, 1),
              "peak_mb": max((row["peak_mb"] for row in results), default=0),
              "validation": run.validation if session.state["validation"] else "", "windows": results,
              "surface_maintenance": offered,
              "outcomes": {"Passed": len(cpp) - len(failed), "Failed": len(failed)} if presentable else {},
              "not_run": [] if presentable else list(ours),
              "failed": [{"test": row["window"], "method": row["window"], "assembly": "window",
                          "reason": " ".join(row["failures"])} for row in failed] if presentable else []}
    write(folder / "run.json", record)
    return record


def recheck(session, run):
    """Repeat the red render tests on the managed backend of this machine. Red there too is not a C++ fault."""
    bundle = session.bundle
    until = time.monotonic() + min(run.minutes * 60, session.seconds_left() + RECHECK_SECONDS - GRACE_SECONDS)
    for source in bundle.runs:
        path = bundle.evidence / source.stage / source.name / "run.json"
        if (source.kind, source.assembly, source.loader, source.provider) != ("tests", run.assembly, "audit", "candidate") \
                or source.stage == "adapter" or not path.is_file():
            continue
        record = json.loads(path.read_text(encoding="utf-8"))
        methods = sorted({row["method"] for row in (*record["failed"], *record.get("validation_errors", []))
                          if row["method"]})
        if not methods or session.state["stopped"]:
            continue
        repeated = replace(run, name=f"{source.stage}-{source.name}", validation=source.validation, golden=source.golden,
                           cached=source.cached,
                           selection="|".join(f"FullyQualifiedName={method}" for method in methods))
        run_tests(session, repeated, until - time.monotonic())


def ends_of(runs, began):
    """When each run of a step has to be over. What one leaves of its minutes goes to the next."""
    ends = {}
    for run in runs:
        ends.setdefault((run.stage, run.group or run.name), max(ends.values(), default=began) + run.minutes * 60)
    return ends


def share(session, run, end):
    """The seconds for one run. The parts of a split run draw on the same minutes, in order."""
    bundle = session.bundle
    seconds = end - time.monotonic()
    if run.dumps:
        seconds = min(seconds, CASE_SECONDS)
    if session.kind != HARDWARE and (run.rest or run.group):
        # Each process shows its route in a fraction of the time.
        seconds = SOFTWARE_SECONDS
    waiting = any(other.kind == "window" and not (bundle.evidence / other.stage / other.name / "run.json").is_file()
                  for other in bundle.runs)
    return min(seconds, session.seconds_left() - GRACE_SECONDS - (WINDOW_RESERVE if waiting else 0))


def stage(bundle, name, only=""):
    session = Session(bundle)
    if session.state is None:
        raise ValueError("The run has not begun")
    if session.state["stopped"]:
        print(f"::error::Not started, the run was stopped: {session.state['stopped']}")
        return 2
    timed = {"tests": run_tests, "native": run_native, "cache": run_cache}
    records, runs = [], [run for run in bundle.runs if run.started_by == name and run.group.startswith(only)]
    if not runs:
        print(f"::error::The step {name} has nothing to run{f' for {only}' if only else ''}", flush=True)
        return 2
    ends = ends_of(runs, time.monotonic())
    for run in runs:
        print(f"::group::{run.stage}/{run.name}", flush=True)
        if run.stage == "adapter":
            record = adapter(session, run)
        elif run.kind in timed:
            record = timed[run.kind](session, run, share(session, run, ends[run.stage, run.group or run.name]))
        else:
            record = (run_window if run.kind == "window" else recheck)(session, run)
        print("::endgroup::", flush=True)
        if record is not None:
            records.append(record)
            print(f"{run.stage}/{run.name}: {record['ended']}, {record.get('outcomes')}, "
                  f"{len(record.get('not_run', []))} not run, peak {record.get('peak_mb', 0)} MB, "
                  f"up to {record.get('most_instances', 0)} instances in one process, "
                  f"{record.get('unproven', 0)} without a report of their adapter, the others on "
                  f"{', '.join(seen['name'] for seen in record.get('adapters', [])) or 'none'}", flush=True)
        if session.state["stopped"]:
            return 2
    return int(any(record["ended"] not in COMPLETE or not record["outcomes"].get("Passed") or record.get("failed")
                   or record.get("skipped") or record.get("not_run") or record.get("validation_errors")
                   for record in records))
