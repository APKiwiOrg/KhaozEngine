"""Pack everything a paid machine needs into one archive, and list its tests from there."""

from dataclasses import replace
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tarfile
import tempfile

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "native/scripts"))
from gpu_suite_stage import check_qualification, host_library
from native_source import pack_source_identity
from native_stage import LIBRARIES, sha256
from vulkan_hardware_host import Bundle, FRAMEWORK, console, describe, environment
from vulkan_hardware_plan import CANDIDATE, LEFT_OUT, REHEARSAL, RENDER, SYSTEMS, Run, runs
from vulkan_suite_discovery import host_cases

SCHEMA = "khaozengine.cpp-vulkan-bundle/1"
TRACKED = (f"{RENDER}/", f"{CANDIDATE}/", "scripts/", "native/scripts/", "native/probes/window-system/", "KhaozEngine.slnx")
RUNTIMES = {"linux-x64": {"linux-x64", "linux", "unix"}, "win-x64": {"win-x64", "win"}}
NATIVE_FILES = ("khaoz_native_gpu_tests", "khaoz_native_tests", "libkhaoz_gpu_wait_fixture.so",
                "khaoz_native_gpu_tests.exe")
PYTHON_EXTRAS = shutil.ignore_patterns("test", "tests", "idlelib", "ensurepip", "tkinter", "turtledemo",
                                       "site-packages", "__pycache__", "tcl", "Doc", "include", "libs", "Tools")


def needed(path):
    if not path.startswith(TRACKED) or path.startswith(f"{RENDER}/Gpu/measurements/"):
        return False
    return "/goldens/" not in path or path.endswith(".vulkan-native.txt")


def copy_sources(checkout, target):
    for path in subprocess.check_output(["git", "-C", str(checkout), "ls-files", "-z"], text=True).split("\0"):
        if path and needed(path):
            (target / path).parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(checkout / path, target / path)


def copy_output(source, target, rid):
    def foreign(folder, names):
        if Path(folder).name == "runtimes":
            return [name for name in names if name not in RUNTIMES[rid]]
        return [name for name in names if name.endswith(".xml") and f"{name[:-4]}.dll" in names]

    shutil.copytree(source, target, ignore=foreign)


def copy_runner(tools, windows):
    """Take the runtime and the test console out of the SDK. The rest of it costs a minute to unpack on Windows."""
    # A newer SDK can be the default one, but its runtime does not start tests built for this framework.
    listing = subprocess.check_output(["dotnet", "--list-sdks"], text=True)
    version, base = max(re.findall(rf"^({re.escape(FRAMEWORK[3:])}\.\d+) \[(.+)\]$", listing, re.M),
                        key=lambda found: int(found[0].rpartition(".")[2]))
    sdk, home = Path(base) / version, Path(base).parent
    console_files = json.loads((sdk / "vstest.console.deps.json").read_text(encoding="utf-8"))
    runtime = json.loads((sdk / "vstest.console.runtimeconfig.json").read_text())["runtimeOptions"]["framework"]["version"]
    name = "dotnet.exe" if windows else "dotnet"
    (tools / "dotnet").mkdir(parents=True)
    shutil.copy2(home / name, tools / "dotnet" / name)
    for part in ("shared/Microsoft.NETCore.App", "host/fxr"):
        shutil.copytree(home / part / runtime, tools / "dotnet" / part / runtime)
    files = {Path(file).name for target in console_files["targets"].values()
             for library in target.values() for file in library.get("runtime", {})}
    files.update(path.name for pattern in ("vstest.console.*", "datacollector.*") for path in sdk.glob(pattern))
    files.add("Microsoft.Extensions.DependencyModel.dll")
    (tools / "vstest/Extensions").mkdir(parents=True)
    for file in files:
        shutil.copyfile(sdk / file, tools / "vstest" / file)
    for path in (sdk / "Extensions").glob("*.dll"):
        shutil.copyfile(path, tools / "vstest/Extensions" / path.name)
    return {"sdk": version, "runtime": runtime}


def copy_layer(manifest, library, target):
    record = json.loads(manifest.read_text(encoding="utf-8-sig"))
    record["layer"]["library_path"] = f"./{library.name}"
    target.mkdir(parents=True)
    shutil.copyfile(library, target / library.name)
    (target / "VkLayer_khronos_validation.json").write_text(json.dumps(record, indent=2) + "\n", encoding="utf-8")
    return {"version": record["layer"]["api_version"], "sha256": sha256(library)}


def copy_c_runtime(source, folders):
    """The validation layer needs a current Visual C++ runtime, and a program's own folder wins over System32."""
    for name in ("msvcp140.dll", "vcruntime140.dll", "vcruntime140_1.dll"):
        for folder in folders:
            shutil.copyfile(source / name, folder / name)


def roster(text):
    """Read the portable CTest roster that the native build writes for its driver tests."""
    cases = {}
    for name, command in re.findall(r"^add_test\((\S+) (.+)\)$", text, re.M):
        cases[name] = {"name": name, "command": command.split(" "), "env": {}}
    for names, value in re.findall(r'^set_tests_properties\((.+?) PROPERTIES ENVIRONMENT "(.+?)"\)$', text, re.M):
        for name in names.split(" "):
            if name in cases:
                cases[name]["env"] = dict(pair.split("=", 1) for pair in value.split(";"))
    return [cases[name] for name in cases]


def device_cases(binary, env):
    """List the device suite where the build writes no portable roster."""
    listed = subprocess.run([str(binary), "--list-test-cases", "--test-suite=GpuDevice"], env=env, capture_output=True,
                            text=True, check=True, cwd=binary.parent).stdout
    names = [line.strip() for line in listed.splitlines() if re.fullmatch(r"[A-Za-z0-9]+", line.strip())]
    return [{"name": f"gpu.Device.{name}", "env": {}, "command": [
        f"./{binary.name}", "--khaoz-expect-cases=1", "--case-sensitive=true", "--test-suite=GpuDevice",
        f"--test-case={name}"]} for name in names]


def copy_native(build, library, target, windows):
    target.mkdir(parents=True)
    for name in NATIVE_FILES:
        if (build / name).is_file():
            shutil.copy2(build / name, target / name)
    shutil.copyfile(library, target / library.name)
    if windows:
        cases = device_cases(target / "khaoz_native_gpu_tests.exe", dict(os.environ))
    else:
        cases = roster((build / "gpu-ctest/CTestTestfile.cmake").read_text())
    if not cases:
        raise ValueError("The native build lists no driver tests")
    return cases


def list_cases(bundle, run):
    """Discover through the bundled console, so a path or file missing from the bundle shows here and not later."""
    with tempfile.TemporaryDirectory() as folder:
        scratch = Path(folder)
        command = [*console(bundle), bundle.tests(run.assembly), "--ListTests", f"--TestCaseFilter:{run.selection}",
                   f"--Diag:{scratch / 'discovery.log'}", "--", "xUnit.InternalDiagnosticMessages=true"]
        result = subprocess.run([str(part) for part in command], env=environment(bundle, run, REHEARSAL),
                                capture_output=True, text=True, encoding="utf-8", errors="replace", check=False)
        if result.returncode:
            raise ValueError(f"Listing {run.stage}/{run.name} exited {result.returncode}: {result.stdout[-2000:]}")
        rows = sorted(row for path in scratch.glob("discovery.host.*.log") for row in host_cases(path))
        if not rows:
            log = (scratch / "discovery.log").read_text(encoding="utf-8", errors="replace").splitlines()
            print(result.stdout, *(line for line in log if "Warning" in line or "Error" in line), *log[-60:], sep="\n",
                  file=sys.stderr)
            raise ValueError(f"{run.stage}/{run.name} selects no test")
        return rows


def split(run, rows):
    """Deal the test classes of a long run out to its processes, the largest class first."""
    if run.parts == 1:
        return [(run, rows)]
    classes = {}
    for row in rows:
        classes.setdefault(row[1].rpartition(".")[0], []).append(row)
    parts = [[] for _ in range(run.parts)]
    for name in sorted(classes, key=lambda name: (-len(classes[name]), name)):
        min(parts, key=lambda part: sum(len(classes[other]) for other in part)).append(name)
    return [(replace(run, name=f"{run.name}-{number}", group=run.name, parts=1,
                     selection=f"({run.selection})&({'|'.join(f'FullyQualifiedName~{name}.' for name in part)})"),
             sorted(row for name in part for row in classes[name])) for number, part in enumerate(parts, 1) if part]


def write_inventories(bundle):
    (bundle.root / "discovery").mkdir()
    runs, counts = [], {}
    for run in bundle.runs:
        if run.kind != "tests":
            runs.append(run)
            continue
        for part, rows in split(run, list_cases(bundle, run)):
            bundle.inventory(part).write_text("".join(json.dumps(row) + "\n" for row in rows), encoding="utf-8")
            counts[f"{part.stage}/{part.name}"] = len(rows)
            runs.append(part)
    left = {name: len(list_cases(bundle, Run("left-out", name, 0, selection=selection)))
            for name, selection in LEFT_OUT.items()}
    return [describe(run) for run in runs], counts, left


def build(args, golden_filter):
    system = SYSTEMS[args.system]
    windows = args.system == "windows"
    qualification = json.loads(args.qualification.read_text(encoding="utf-8"))
    source = pack_source_identity()
    check_qualification(qualification, source, args.library, system.rid)

    root = Path(system.root)
    if root.exists():
        raise ValueError(f"{root} already exists")
    tools = root / "tools"
    copy_sources(ROOT, root / "source")
    for assembly in (RENDER, CANDIDATE):
        output = Path(assembly, "bin/Release", FRAMEWORK)
        copy_output(ROOT / output, root / "source" / output, system.rid)
    copy_output(args.window, tools / "window", system.rid)
    runner = copy_runner(tools, windows)
    if windows:
        shutil.copytree(sys.base_prefix, tools / "python", ignore=PYTHON_EXTRAS)
    shutil.copyfile(args.audit, tools / args.audit.name)
    layer = copy_layer(args.layer_manifest, args.layer_library, tools / "layer")
    cases = copy_native(args.native_build, args.library, tools / "native", windows)

    hosts = [root / "source" / assembly / "bin/Release" / FRAMEWORK for assembly in (RENDER, CANDIDATE)]
    hosts.append(tools / "window")
    if args.c_runtime:
        copy_c_runtime(args.c_runtime, [*hosts, tools / "dotnet", tools / "native"])
    images = [path for host in hosts for path in (host_library(host, system.rid), host / LIBRARIES[system.rid])]
    images.append(tools / "native" / LIBRARIES[system.rid])
    for image in images:
        if sha256(image) != qualification["sha256"]:
            raise ValueError(f"{image} is not the qualified native library")

    facts = {"schema": SCHEMA, "system": args.system, "source": source, "qualification": qualification,
             "images": [image.relative_to(root).as_posix() for image in images], "audit": args.audit.name,
             "layer": layer, "runner": runner, "native_cases": cases,
             "runs": [describe(run) for run in runs(golden_filter) if args.system in run.systems]}
    (root / "bundle.json").write_text(json.dumps(facts, indent=2) + "\n", encoding="utf-8")
    facts["runs"], facts["selected"], facts["left_out"] = write_inventories(Bundle(root))
    facts["selected"]["rings/native"] = len(cases)
    (root / "bundle.json").write_text(json.dumps(facts, indent=2) + "\n", encoding="utf-8")

    with tarfile.open(args.archive, "w:gz", compresslevel=4) as archive:
        archive.add(root, arcname=".")
    files = sum(1 for path in root.rglob("*") if path.is_file())
    print(f"{args.archive.name}: {args.archive.stat().st_size >> 20} MiB, {files} files, {facts['selected']}, "
          f"left out {facts['left_out']}", file=sys.stderr)
    return sha256(args.archive)
