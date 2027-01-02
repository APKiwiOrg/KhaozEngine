#!/usr/bin/env python3
"""Stand-ins for the tools the native gate runs, which work on the small text sources of its test fixture.

The first argument names the tool. Builds go by time as ninja and MSBuild do, and CMake keeps its cache. A product holds
the text it was built from. A tool that meets its own fault word in a text it reads fails, as the real one would.
"""

import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import xml.etree.ElementTree as ET

NAME, ARGUMENTS = sys.argv[1], sys.argv[2:]
SUFFIX = ".dylib" if sys.platform == "darwin" else ".so"
SHARED = {"khaoz_native": ("abi/abi_version.cpp", "audio/audio.cpp", "gpu/gpu.cpp", "gpu/metal/device.cpp", "gpu/vulkan/device.cpp",
                            "platform/host.cpp", "render/render.cpp", "physics/world.cpp"),
          "khaoz_gpu_wait_fixture": ("../tests/gpu_wait_fixture.cpp",)}
SHARED |= {name: ("../tests/fixture.cpp",)
           for name in ("khaoz_gpu_partial_fixture", "khaoz_gpu_window_fixture", "khaoz_native_stale_abi_fixture")}
PROGRAMS = {"khaoz_native_tests": ("../tests/test_render.cpp", "render/render.cpp", "gpu/gpu.cpp")}


def value(prefix):
    return next((word[len(prefix):] for word in ARGUMENTS if word.startswith(prefix)), "")


def after(option):
    return ARGUMENTS[ARGUMENTS.index(option) + 1]


def fail(message):
    print(message)
    sys.exit(1)


def included(source, native):
    files = [source]
    for name in re.findall(r'#(?:include|import|define PICK) "([^"]+)"', source.read_text()):
        path = next(path for path in (source.parent / name, native / "include" / name) if path.exists())
        files += included(path, native)
    return files


def is_newer(paths, target):
    """Tell whether a file is newer than what was built from it, or gone."""
    return not all(path.exists() and path.stat().st_mtime_ns <= target.stat().st_mtime_ns for path in paths)


def object_of(source):
    return f"CMakeFiles/khaoz_native_objects.dir/src/{source}.o" if "tests" not in source else \
        f"tests/CMakeFiles/khaoz_gpu_wait_fixture.dir/{Path(source).name}.o"


def products():
    return {f"lib{name}{SUFFIX}": ("SHARED_LIBRARY", name, sources) for name, sources in SHARED.items()} | {
        name: ("EXECUTABLE", name, sources) for name, sources in PROGRAMS.items()}


def cmake():
    native = Path.cwd()
    folder = native / "out/build" / after("--preset")
    return ninja(native, folder) if "--build" in ARGUMENTS else configure(native, folder)


def configure(native, folder):
    if "KE_NATIVE_COCOA_WARP_TESTS" in os.environ:
        fail("this configure would register a test that takes the focus of the desktop")
    if "NINJA_STATUS" in os.environ:
        fail("the gate could not read what Ninja has left")
    cache = folder / "CMakeCache.txt"
    folder.mkdir(parents=True, exist_ok=True)
    if "--fresh" in ARGUMENTS:
        cache.unlink(missing_ok=True)
        shutil.rmtree(folder / "CMakeFiles", ignore_errors=True)
    # CMake reads what an earlier configure found out and adds to its log.
    for name in ("4.0/CMakeCXXCompiler.cmake", "CMakeConfigureLog.yaml"):
        own = folder / "CMakeFiles" / name
        own.parent.mkdir(parents=True, exist_ok=True)
        own.touch()
    text = cache.read_text() if cache.exists() else ""
    held = dict(re.findall(r"^(\w+):STRING=(.*)$", text, re.M))
    presets = json.loads((native / "CMakePresets.json").read_text())["configurePresets"]
    held |= next(preset for preset in presets if preset["name"] == folder.name).get("cacheVariables", {})
    held["KHAOZ_NATIVE_DOMAINS"] = value("-DKHAOZ_NATIVE_DOMAINS=")
    cache.write_text("".join(f"{name}:STRING={text}\n" for name, text in held.items())
                     + f"CMAKE_MAKE_PROGRAM:FILEPATH={Path(__file__).with_name('ninja')}\n//Test HAVE_IT\nHAVE_IT:INTERNAL=1\n")
    sources = sorted({source for _, _, sources in products().values() for source in sources})
    lines = [f"build {object_of(source)}: CXX_COMPILER__objects ../../../src/{source}\n" for source in sources]
    for path, (kind, target, members) in products().items():
        lines.append(f"build {path}: CXX_{kind}_LINKER__{target}_Release {' '.join(map(object_of, members))}\n  LINK_FLAGS = none\n")
    (folder / "build.ninja").write_text("".join(lines))
    flags = [*re.findall(r"flag (\S+)", (native / "CMakeLists.txt").read_text()), *held.get("FLAGS", "").split()]
    (folder / "compile_commands.json").write_text(json.dumps([{
        "directory": str(folder), "file": os.path.normpath(native / "src" / source), "output": object_of(source),
        "arguments": [os.environ["CXX"], *flags, *(["-DIN_TESTS"] if "tests/" in source else []), "-o", object_of(source), "-c", str(native / "src" / source)],
    } for source in sources]))


def ninja(native, folder):
    log = folder / ".ninja_log"
    known = json.loads(log.read_text()) if log.exists() else {}
    before = dict(known)
    selected = {path: product for path, product in products().items()
                if "--target" not in ARGUMENTS or product[1] == after("--target")}
    outputs = {object_of(source) for _, _, sources in selected.values() for source in sources}
    for entry in json.loads((folder / "compile_commands.json").read_text()):
        output, target = entry["output"], folder / entry["output"]
        if output not in outputs:
            continue
        command, read = known.get(output, (None, []))
        if command == entry["arguments"] and target.exists() and not is_newer(map(Path, read), target):
            continue
        files = included(Path(entry["file"]), native)
        text = "".join(path.read_text() for path in files)
        if "#error" in text:
            fail(f"{entry['file']}: error")
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_text(f"{' '.join(entry['arguments'][1:-4])}\n{text}")
        known[output] = [entry["arguments"], [str(file) for file in files]]
    for path, (_, _, members) in selected.items():
        objects = [folder / object_of(source) for source in members]
        if not (folder / path).exists() or is_newer(objects, folder / path):
            (folder / path).write_text("".join(file.read_text() for file in objects))
            known[path] = [members, []]
    if known != before or not log.exists() or is_newer([folder / path for path in selected], log):
        log.write_text(json.dumps(known))
    (folder / "deps.txt").write_text("".join(
        f"{output}: #deps {len(files)}, deps mtime {(folder / output).stat().st_mtime_ns} (VALID)\n" + "".join(f"    {file}\n" for file in files) + "\n"
        for output, (_, files) in known.items() if files))


NATIVE_CASES = {"render.Cpu": "", "worlddata.Tiles": "", "abi.AbiHeaderIsC11": "", "khaoz_native_abi": "", "render.Device": "gpu-driver"}


def is_chosen(name, label):
    texts = {"-L": label, "-LE": label, "-R": name, "-E": name}
    return all(bool(re.search(after(flag), text)) != flag.endswith("E") for flag, text in texts.items() if flag in ARGUMENTS)


def ctest():
    build = re.fullmatch(r'subdirs\("(.+)"\)\n', (Path(after("--test-dir")) / "CTestTestfile.cmake").read_text())[1]
    built = (Path(build) / "khaoz_native_tests").read_text()
    names = [name for name, label in NATIVE_CASES.items() if is_chosen(name, label)]
    if "NO_DEVICE_TEST" in built and "render.Device" in names:
        names.remove("render.Device")
    outcome = "" if "TEST_FAULT" not in built else "<failure/>"
    cases = "".join(f'<testcase name="{name}" status="run">{outcome}</testcase>' for name in names)
    Path(after("--output-junit")).write_text(f"<testsuite>{cases}</testsuite>")
    return fail(f"{names[0]} failed") if outcome else None


def dotnet_build(solution):
    done = set()
    for item in ET.parse(solution).iter("Project"):
        compile_project((solution.parent / item.attrib["Path"]).resolve(), done)


def compile_project(project, done):
    """Compile a project after its references, and copy what a test host loads."""
    target = project.parent / "obj/Release/net10.0" / f"{project.stem}.dll"
    if project in done:
        return target
    done.add(project)
    references = [compile_project((project.parent / item.attrib["Include"]).resolve(), done)
                  for item in ET.parse(project).iter("ProjectReference")]
    sources = sorted([*project.parent.glob("*.cs"), *project.parent.glob("managed/*.cs")])
    shared = sorted(Path().glob("Directory.Build.*"))
    if not target.exists() or is_newer([project, *sources, *references, *shared], target):
        text = "".join(path.read_text() for path in [*shared, *sources])
        if "COMPILE_FAULT" in text:
            fail(f"{project.name}: error CS0000")
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_text(json.dumps({"tests": [line.split()[2:] for line in text.splitlines() if line.startswith("// test ")],
                                      "code": text + "".join(json.loads(path.read_text())["code"] for path in references)}))
    output = project.parent / "bin/Release/net10.0"
    output.mkdir(parents=True, exist_ok=True)
    shutil.copy2(target, output)
    for name in re.findall(r"stage (\w+)", project.read_text()):
        library = f"lib{name}{SUFFIX}"
        (output / library).write_bytes((Path(value("-p:KhaozNativeLibPath=")) / library).read_bytes())
        if os.environ.get("KE_NATIVE_TESTS") == "1":
            (output / "native-fixture").write_text(name)
    return target


def selected(test, expression):
    """Evaluate a vstest filter over the test's name and traits."""
    name, *traits = test
    facts = {"FullyQualifiedName": name.partition("(")[0], **dict(trait.split("=") for trait in traits)}

    def clause(match):
        fact, operator, wanted = match.groups()
        found = facts.get(fact, "")
        answer = wanted in found if "~" in operator else wanted == found
        return str(answer != operator.startswith("!"))

    text = re.sub(r"(\w+)(!=|!~|=|~)([^&|()]+)", clause, expression)
    return eval(text.replace("&", " and ").replace("|", " or "))


def dotnet_test(library):
    built = json.loads(library.read_text())
    native = library.with_name(f"libkhaoz_native{SUFFIX}")
    faulty = any("TEST_FAULT" in text for text in (built["code"], native.read_text() if native.exists() else ""))
    faulty |= native.exists() and not library.with_name("native-fixture").exists()
    if "WRITES_ITS_OUTPUT" in built["code"]:
        (library.parent / "left-behind").write_text("x")
    if "CHANGES_THE_TREE" in built["code"]:
        Path("README.md").write_text("changed while the gate ran\n")
        next(Path("native/out/build").glob("*-dev/khaoz_native_tests")).touch()
        subprocess.run(["git", "commit", "-q", "--allow-empty", "-m", "moved"], check=True)
    (library.parent / ".scratch").mkdir(exist_ok=True)
    (library.parent / f".scratch/{os.getpid()}").touch()
    tests = [test for test in built["tests"] if selected(test, value("/TestCaseFilter:"))]
    root = ET.Element("TestRun", xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010")
    definitions = ET.SubElement(root, "TestDefinitions")
    seen = set()
    for number, (name, *traits) in enumerate(tests):
        facts = dict(trait.split("=") for trait in traits)
        owner, _, member = name.partition("(")[0].rpartition(".")
        unit = ET.SubElement(definitions, "UnitTest", id=str(number))
        ET.SubElement(unit, "TestMethod", className=owner.replace("+", "."), name=member, codeBase=str(library))
        skipped = "outcome=NotExecuted" in traits or "Category=Native" in traits and os.environ.get("KE_NATIVE_TESTS") != "1"
        seen.update(() if skipped else traits)
        result = ET.SubElement(root, "UnitTestResult", testId=str(number), testName=facts.get("display", name), duration="0:0:1.5",
                               outcome="NotExecuted" if skipped else "Failed" if faulty or "outcome=Failed" in traits else "Passed")
        ET.SubElement(result, "Message").text = "golden 'one' regressed"
    ET.SubElement(root, "Counters", total=str(len(tests)))
    if "host=aborts" in seen:
        ET.SubElement(ET.SubElement(root, "RunInfo", outcome="Error"), "Text").text = "Test host process crashed. Test Run Aborted."
    file = value("/Logger:trx;LogFileName=")
    ET.ElementTree(root).write(Path(value("/ResultsDirectory:")) / file)
    return fail("the run failed") if faulty or seen & {"outcome=Failed", "host=aborts", "host=errors"} else None


def dotnet():
    if ARGUMENTS[0] == "build":
        return dotnet_build(Path(ARGUMENTS[1]))
    return dotnet_test(Path(ARGUMENTS[1])) if ARGUMENTS[0] == "vstest" else None


def build_slot():
    """Run the parts of a job file side by side as their needs allow. FIXTURE_LOST names a part that never starts."""
    if ARGUMENTS[0] != "job":
        return sys.exit(subprocess.run(ARGUMENTS[ARGUMENTS.index("--") + 1:]).returncode)
    parts = json.loads(Path(after("--file")).read_text())["parts"]
    running, passed = {}, {}
    while len(passed) < len(parts):
        for name in parts.keys() - running.keys() - passed.keys():
            needs = [passed.get(need) for need in parts[name].get("needs", ())]
            if False in needs:
                passed[name] = False
            elif all(needs):
                running[name] = subprocess.Popen(parts[name]["run"] if name != os.environ.get("FIXTURE_LOST") else ["true"])
        if running:
            name = next(iter(running))
            passed[name] = running.pop(name).wait() == 0
    return None


def main():
    with open(os.environ["FIXTURE_CALLS"], "a") as calls:
        cache = os.environ.get("DIRHELPER_USER_DIR_SUFFIX")
        own = cache is not None and (Path(os.environ["HOME"]) / cache).is_dir()
        calls.write(json.dumps({"tool": NAME, "arguments": ARGUMENTS, "caches": [os.environ.get("KE_GPU_TESTS") == "1", own]}) + "\n")
    {"cmake": cmake, "ctest": ctest, "dotnet": dotnet, "build-slot": build_slot}[NAME]()


if __name__ == "__main__":
    main()
