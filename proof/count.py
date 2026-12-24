"""Check the counting driver itself, then run loss cases of the T4 archive against it and print what each instance leaves."""

from collections import Counter
from dataclasses import replace
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys

ROOT, DRIVER, LEFTOVERS, REBUILT, OUT = (Path(part).resolve() for part in sys.argv[1:])
sys.path.insert(0, str(ROOT / "source/scripts"))
from vulkan_hardware_host import Bundle, environment, launch, test_command
from vulkan_hardware_plan import REHEARSAL, loss_runs, owner_case

READ = "vkGetPipelineExecutablePropertiesKHR/count-before"
CACHE = "FullyQualifiedName~.PipelineCacheOfALostDeviceIsNeverWritten&DisplayName~lostWhileClosing: "
bundle = Bundle(ROOT)
losses = list(loss_runs())
shape = losses[0]


def case(name, selection):
    return replace(shape, name=name, selection=selection)


CONTROLS = [
    *(case(f"control-{name}", owner_case(*row)) for name, row in {
        "live": ("live", False, None), "live-read": ("live", True, None), "live-count": ("live", True, READ),
        "disposed": ("disposed", False, None), "disposed-start": ("disposed", True, "read-start"),
        "disposed-count": ("disposed", True, READ), "pipeline-disposed": ("pipeline-disposed", False, None),
        "dispose-at-start": ("dispose-at-start", True, READ)}.items()),
    case("cpp-alone-drain", "FullyQualifiedName~.CloseDrainAfterADeviceLossEndsQuietly"),
    case("cpp-alone-cache-submit", CACHE + "False"),
    case("cpp-alone-cache-closing", CACHE + "True"),
    *(case(f"cpp-alone-{name}", f"FullyQualifiedName~.{test}") for name, test in {
        "memory": "MemoryTotalsOfALostDeviceAreInvalidWithAReason", "maps": "ALostDeviceRefusesMapsAheadOfUsageAndTakesUploadsQuietly",
        "timestamps": "FinishedTailReportsTimestampDeviceLossWithoutPublishingTicks",
        "modules": "LatchedDeviceLossWinsOverModuleCreationFailure"}.items()),
]
# These need the rebuilt test assembly. Everything else in the archive stays that of the paid pass.
ALONE = [case(f"{backend}-alone-pipeline", "FullyQualifiedName~.ALostDeviceClosesWithItsPipelineAndNoOtherBackend&"
              f'DisplayName~backend: "{backend}"') for backend in ("cpp", "managed")]
# The test closes the pipeline after its device, and the managed backend does not close it with the device.
LATE_PIPELINE = {"control-disposed", "control-disposed-start", "control-disposed-count", "control-dispose-at-start"}


def kinds(children):
    counted = Counter(child["kind"] for child in children)
    return ", ".join(f"{count} {kind}" for kind, count in sorted(counted.items())) or "none"


def go(run, plant=""):
    """Return one row per instance, in the order they were created."""
    name = run.name + (f"-planted-{plant.replace(':', '-')}" if plant else "")
    folder = OUT / name
    folder.mkdir(parents=True)
    log = folder / "objects.jsonl"
    env = {**environment(bundle, run, REHEARSAL), "VK_DRIVER_FILES": str(DRIVER), "VK_ICD_FILENAMES": str(DRIVER),
           "COUNT_LOG": str(log), "COUNT_PLANT": plant}
    ending = launch(test_command(bundle, run, folder, 100), env, folder / "run.log", 110)
    events = [json.loads(line) for line in log.read_text().splitlines()] if log.is_file() else []
    rows, open_rows, broken = [], {}, [event for event in events if event["event"] == "problem"]
    for event in events:
        if event["event"] == "instance+":
            row = open_rows[event["id"]] = {"run": name, "maker": event["maker"], "application": event["application"],
                                            "devices": [], "left": None, "ended": False}
            rows.append(row)
        elif event["event"] == "device+":
            open_rows[event["owner"]]["devices"].append({"id": event["id"], "maker": event["maker"], "ended": False})
        elif event["event"] == "device-":
            device = next(d for d in open_rows[event["owner"]]["devices"] if d["id"] == event["id"])
            device.update(ended=True, **{key: event[key] for key in ("made", "gone", "submits", "submits_since_idle", "alive")})
        elif event["event"] in ("instance-", "end"):
            gone = [event] if event["event"] == "instance-" else event["alive"]
            for instance in gone:
                row = open_rows.get(instance["id"])
                if row is None:
                    broken.append({"what": "an object without an instance", "object": instance})
                    continue
                row["ended"] = event["event"] == "instance-"
                row["left"] = instance["alive"]
                for child in instance["alive"]:
                    for device in row["devices"]:
                        if device["id"] == child["id"]:
                            device.update({key: child[key] for key in ("made", "gone", "alive")})
            if event["event"] == "end":
                open_rows = {}
    print(f"\n## {name}: exit {ending.code}, {ending.how}, {len(rows)} instances, "
          f"{sum(event['event'] == 'end' for event in events)} driver loads, {len(broken)} problems", flush=True)
    for trouble in broken[:6]:
        print("   problem:", json.dumps(trouble)[:400])
    for index, row in enumerate(rows, 1):
        alive = [device for device in row["devices"] if not device["ended"]]
        others = [child for child in row["left"] or [] if child["kind"] != "Device"]
        ends = "; ".join(f"{'destroyed' if d['ended'] else 'NOT DESTROYED'}, {d.get('made')} made, left {kinds(d.get('alive', []))}, "
                         f"submits after the last idle {d.get('submits_since_idle', '?')} of {d.get('submits', '?')}"
                         for d in row["devices"])
        print(f"| {name} | {index} | {row['maker']} | {row['application']} | {'yes' if row['ended'] else 'NO'} | "
              f"{len(alive)} of {len(row['devices'])} | {kinds(others)} | {ends or 'no device'} |", flush=True)
        for device in row["devices"]:
            for child in device.get("alive", [])[:12]:
                if row["maker"] == "cpp":
                    print(f"   LEFT BY C++: {child['kind']} by {child['by']} {child['frames'][:10]}")
    (folder / "rows.json").write_text(json.dumps(rows, indent=1))
    return {"name": name, "code": ending.code, "rows": rows, "problems": broken}


def left(result, maker):
    """Everything that the instances of one backend leave: open instances, open devices and children."""
    found = []
    for row in result["rows"]:
        if row["maker"] != maker:
            continue
        found += [] if row["ended"] else ["Instance"]
        found += [child["kind"] for child in row["left"] or []]
        found += [child["kind"] for device in row["devices"] for child in device.get("alive", [])]
    return found


failures = []


def check(name, holds):
    print(f"{'ok ' if holds else 'BAD'} {name}", flush=True)
    if not holds:
        failures.append(name)


print("# The count itself: a small program leaves one kind of object, the count has to name exactly that")
KINDS = ("", "DeviceMemory", "Buffer", "BufferView", "Image", "ImageView", "Sampler", "RenderPass", "Framebuffer",
         "DescriptorSetLayout", "PipelineLayout", "DescriptorPool", "ShaderModule", "PipelineCache", "Pipeline",
         "CommandPool", "Semaphore", "Fence", "Event", "QueryPool", "Device", "Instance")
TAKES_ALONG = {"DescriptorPool": ["DescriptorSet"] * 2, "CommandPool": ["CommandBuffer"] * 2}
for kind in KINDS:
    log = OUT / f"leftovers-{kind or 'none'}.jsonl"
    log.parent.mkdir(parents=True, exist_ok=True)
    code = subprocess.run([LEFTOVERS, kind], env={**os.environ, "VK_DRIVER_FILES": str(DRIVER), "VK_ICD_FILENAMES": str(DRIVER),
                                                  "COUNT_LOG": str(log)}).returncode
    events = [json.loads(line) for line in log.read_text().splitlines()]
    seen = sorted(child["kind"] for event in events if event["event"][-1] == "-" or event["event"] == "end" for child in event["alive"])
    check(f"leaves {kind or 'nothing'}: {seen}", code == 0 and seen == sorted([kind] * bool(kind) + TAKES_ALONG.get(kind, []))
          and not any(event["event"] == "problem" for event in events))

results = [go(run) for run in [*losses, *CONTROLS]]
for part in REBUILT.glob("KhaozEngine.Gpu.Vulkan.Tests.*"):
    shutil.copy2(part, bundle.tests(shape.assembly).parent / part.name)
results += [go(run) for run in ALONE]
print("\n# Checks")
for result in results:
    name = result["name"]
    check(f"{name}: the test passed and the count has no gap", result["code"] == 0 and not result["problems"] and result["rows"])
    makers = {row["maker"] for row in result["rows"]}
    check(f"{name}: the backends it should hold",
          makers == ({"cpp"} if "cpp-alone" in name else {"managed"} if "managed-alone" in name else {"cpp", "managed"}))
    if name.startswith("control-"):
        expected = ["Pipeline"] if name in LATE_PIPELINE else []
        check(f"{name}: the managed backend leaves {expected or 'nothing'}", left(result, "managed") == expected)
    elif not name.startswith("cpp-alone"):
        check(f"{name}: the managed backend leaves its device", "Device" in left(result, "managed"))
planted = []
for run, plant in ((losses[3], "cpp:vkDestroyPipeline"), (losses[3], "cpp:vkDestroyDevice"),
                   (ALONE[0], "cpp:vkDestroyPipeline"), (ALONE[0], "cpp:vkDestroyDevice"), (ALONE[0], "cpp:vkDestroyCommandPool"),
                   (CONTROLS[0], "managed:vkDestroyPipeline"), (CONTROLS[0], "managed:vkDestroyDevice")):
    maker, _, command = plant.partition(":")
    planted.append(go(run, plant))
    check(f"{planted[-1]['name']}: the count sees it", command.removeprefix("vkDestroy") in left(planted[-1], maker))
cpp = {result["name"]: left(result, "cpp") for result in results if left(result, "cpp")}
table = ["| Run | Instance | Backend | Devices alive at its end | Objects made on its device | Alive at the end of the device |",
         "| --- | --- | --- | --- | --- | --- |"]
for result in (*results, *planted):
    for index, row in enumerate(result["rows"], 1):
        alive = [device for device in row["devices"] if not device["ended"]]
        children = [child for device in row["devices"] for child in device.get("alive", [])]
        table.append(f"| {result['name']} | {index} | {'C++' if row['maker'] == 'cpp' else 'managed'} | {len(alive)} of {len(row['devices'])} | "
                     f"{sum(device.get('made', 0) for device in row['devices'])} | {len(children)}{': ' + kinds(children) if children else ''} |")
(OUT / "table.md").write_text("\n".join(table) + "\n")
print("\n" + "\n".join(table))
print(f"\n# Does any C++ instance or device leave anything behind: {'YES ' + json.dumps(cpp) if cpp else 'no'}")
print("FAILED: " + ", ".join(failures) if failures else "all checks as expected")
sys.exit(bool(failures or cpp))
