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
from vulkan_hardware_plan import (BY_CATEGORY, CACHE_STARTS, CANDIDATE, LEFT_OUT, ORDINARY, REHEARSAL, RENDER, SYSTEMS,
                                  Run, elsewhere, open_issues, runs, windows)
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
    # The Windows loader knows a folder only by its backslash and searches for any other path like a bare file name.
    # https://github.com/KhronosGroup/Vulkan-Loader/blob/v1.4.341/loader/vk_loader_platform.h#L248
    folder = ".\\" if library.suffix == ".dll" else "./"
    record["layer"]["library_path"] = folder + library.name
    target.mkdir(parents=True)
    shutil.copyfile(library, target / library.name)
    (target / "VkLayer_khronos_validation.json").write_text(json.dumps(record, indent=2) + "\n", encoding="utf-8")
    return {"version": record["layer"]["api_version"], "sha256": sha256(library)}


def copy_loader(library, target):
    target.mkdir(parents=True)
    shutil.copyfile(library, target / "libvulkan.so.1")
    return {"file": library.resolve().name, "sha256": sha256(library)}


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


FACT = re.compile(r"[\[,]\s*(?:\w+\.)*(\w*(?:Fact|Theory))\b")
# Every fact with an attribute of its own opens a device, but for those of the native library's own suite. That suite's
# Windows facts are not even discovered on another system.
HEADLESS = "Fact", "Theory", "NativeFact", "NativeTheory", "WindowsNativeFact"
CLASS = re.compile(r"\s*(?:\[.*\]\s*)?(?:(?:public|internal|sealed|partial|abstract|static|file|unsafe)\s+)*class (\w+)")
METHOD = re.compile(r"\bpublic (?:async |unsafe |static |override )*[\w<>\[\]?.]+ (\w+)\s*\(")


def sources(project):
    """The files of a test project, with those it links in from elsewhere."""
    file = project / f"{project.name}.csproj"
    linked = re.findall(r'<Compile Include="(\.\./[^"$]+\.cs)"', file.read_text(encoding="utf-8-sig"))
    yield from (path for path in project.rglob("*.cs") if not {"bin", "obj"} & set(path.relative_to(project).parts))
    yield from (path for pattern in linked for path in project.glob(pattern))


def refuse_orphan(path, attribute):
    if attribute and attribute not in HEADLESS:
        raise ValueError(f"{path.name}: no method found for a {attribute}")


def gpu_facts(project):
    """Read from the sources which test methods are GPU facts. vstest lists the names but not the attributes."""
    facts = {}
    for path in sources(project):
        space, owners, attribute = None, [], None
        for line in path.read_text(encoding="utf-8-sig").splitlines():
            text = line.lstrip()
            depth = len(line) - len(text)
            if text.startswith("//"):
                continue
            if found := re.match(r"namespace ([\w.]+)", text):
                space = found[1]
            if found := CLASS.match(line):
                owners = [owner for owner in owners if owner[0] < depth] + [(depth, found[1])]
            if text.startswith("[") and (found := FACT.search(line)):
                refuse_orphan(path, attribute)
                attribute = found[1]
            if attribute and (found := METHOD.search(line)):
                # A class that closed above the method, such as a nested helper, stands no further left than it.
                owner = "+".join(name for left, name in owners if left < depth)
                if attribute not in HEADLESS:
                    facts[f"{space}.{owner}.{found[1]}"] = attribute
                attribute = None
        refuse_orphan(path, attribute)
    return facts


def remaining(everything, ordinary, taken, facts):
    """The GPU facts that no stage selects, and those left out under the name that says why."""
    if lost := sorted(set(facts) - {row[1] for row in everything}):
        raise ValueError(f"{len(lost)} GPU facts of the sources match no discovered test: {', '.join(lost)}")
    ordinary, taken = set(map(tuple, ordinary)), set(map(tuple, taken))
    rest, left = [], {name: [] for name in (*LEFT_OUT, BY_CATEGORY)}
    for row in everything:
        if row[1] not in facts or tuple(row) in taken:
            continue
        subject = f"{facts[row[1]]} {row[1]}"
        name = next((name for name, pattern in LEFT_OUT.items() if re.search(pattern, subject)), None)
        if name is None and tuple(row) not in ordinary:
            name = BY_CATEGORY
        (rest if name is None else left[name]).append(row)
    return rest, left


def split(run, rows):
    """Deal the test classes of a long run out to its processes, the largest class first."""
    if run.parts == 1:
        return [(replace(run, selection=part_filter(run, rows)) if run.rest else run, rows)]
    classes = {}
    for row in rows:
        classes.setdefault(row[1].rpartition(".")[0], []).append(row)
    parts = [[] for _ in range(run.parts)]
    if run.first:
        for name in classes:
            parts[0 if re.search(run.first, name) else 1].append(name)
    else:
        for name in sorted(classes, key=lambda name: (-len(classes[name]), name)):
            min(parts, key=lambda part: sum(len(classes[other]) for other in part)).append(name)
    dealt = [sorted(row for name in part for row in classes[name]) for part in parts if part]
    return [(replace(run, name=f"{run.name}-{number}", group=run.name, parts=1, selection=part_filter(run, rows)), rows)
            for number, rows in enumerate(dealt, 1)]


def part_filter(run, rows):
    if run.rest:
        return "|".join(sorted({f"FullyQualifiedName={row[1]}" for row in rows}))
    classes = sorted({row[1].rpartition(".")[0] for row in rows})
    return f"({run.selection})&({'|'.join(f'FullyQualifiedName~{name}.' for name in classes)})"


def write_inventories(bundle, others=()):
    """List what each run selects, and how much the runs of another system would have taken."""
    (bundle.root / "discovery").mkdir()
    planned = [*bundle.runs, *others]
    listed = {run: list_cases(bundle, run) for run in planned if run.kind == "tests" and not run.rest}
    for run in bundle.runs:
        if run.kind == "cache":
            list_cases(bundle, run)
    everything, ordinary = (list_cases(bundle, Run("all", "all", 0, selection=selection))
                            for selection in ("FullyQualifiedName~KhaozEngine", ORDINARY))
    taken = [row for run, rows in listed.items() if run.assembly == RENDER for row in rows]
    rest, left = remaining(everything, ordinary, taken, gpu_facts(ROOT / RENDER))
    for run in planned:
        if run.rest:
            listed[run] = [row for row in rest if re.search(run.rest, row[1].rpartition(".")[0])]
            rest = [row for row in rest if row not in listed[run]]
            if not listed[run]:
                raise ValueError(f"{run.stage}/{run.name} selects no test")
    if rest and any(run.rest for run in planned):
        raise ValueError(f"{len(rest)} GPU tests are in no run, the first is {rest[0][1]}")
    runs, counts = [], {}
    unlisted = {"native": len(bundle.facts["native_cases"]), "window": len(windows(bundle.facts["system"])),
                "cache": len(CACHE_STARTS)}
    for run in bundle.runs:
        if run not in listed:
            runs.append(run)
            if run.kind in unlisted:
                counts[f"{run.stage}/{run.name}"] = unlisted[run.kind]
            continue
        for part, rows in split(run, listed[run]):
            runs.append(part)
            bundle.inventory(part).write_text("".join(json.dumps(row) + "\n" for row in rows), encoding="utf-8")
            counts[f"{part.stage}/{part.name}"] = len(rows)
    return ([describe(run) for run in runs], counts, {name: len(rows) for name, rows in left.items()},
            {f"{run.stage}/{run.name}": len(listed[run]) for run in others})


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
    loader = copy_loader(args.loader, tools / "loader") if args.loader else None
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
             "open_issues": open_issues(ROOT), "layer": layer, "loader": loader, "runner": runner, "native_cases": cases,
             "runs": [describe(run) for run in runs(golden_filter) if args.system in run.systems]}
    (root / "bundle.json").write_text(json.dumps(facts, indent=2) + "\n", encoding="utf-8")
    others = elsewhere(args.system, golden_filter)
    facts["runs"], facts["selected"], facts["left_out"], facts["elsewhere"] = write_inventories(Bundle(root), others)
    (root / "bundle.json").write_text(json.dumps(facts, indent=2) + "\n", encoding="utf-8")

    with tarfile.open(args.archive, "w:gz", compresslevel=4) as archive:
        archive.add(root, arcname=".")
    files = sum(1 for path in root.rglob("*") if path.is_file())
    print(f"{args.archive.name}: {args.archive.stat().st_size >> 20} MiB, {files} files, {facts['selected']}, "
          f"left out {facts['left_out']}, left to the other system {facts['elsewhere']}", file=sys.stderr)
    return sha256(args.archive)
