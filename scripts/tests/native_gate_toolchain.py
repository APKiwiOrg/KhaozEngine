#!/usr/bin/env python3
"""Stand-ins for the tools the native gate runs, which work on the small text sources of its test fixture.

The first argument names the tool. A product holds the text it was built from without comments, so a comment changes
no code. A tool that meets its own fault word in a text it reads fails, as the real one would on a real fault.
"""

import json
import os
from pathlib import Path
import re
import subprocess
import sys
import xml.etree.ElementTree as ET

NAME, ARGUMENTS = sys.argv[1], sys.argv[2:]
SUFFIX = ".dylib" if sys.platform == "darwin" else ".so"
SHARED = {"khaoz_native": ("abi/abi_version.cpp", "gpu/gpu.cpp", "render/render.cpp", "physics/world.cpp"),
          "khaoz_gpu_wait_fixture": ("../tests/gpu_wait_fixture.cpp",)}
SHARED |= {name: ("../tests/fixture.cpp",)
           for name in ("khaoz_gpu_partial_fixture", "khaoz_gpu_window_fixture", "khaoz_native_stale_abi_fixture")}
PROGRAMS = {"khaoz_native_tests": ("../tests/test_render.cpp", "render/render.cpp", "gpu/gpu.cpp")}


def value(prefix):
    return next((word[len(prefix):] for word in ARGUMENTS if word.startswith(prefix)), "")


def after(option):
    return ARGUMENTS[ARGUMENTS.index(option) + 1]


def code(path):
    lines = (re.sub(r"//.*", "", line).rstrip() for line in path.read_text().splitlines())
    return "".join(f"{line}\n" for line in lines if line)


def fail(message):
    print(message)
    sys.exit(1)


def included(source, native):
    files = [source]
    for name in re.findall(r'#include "([^"]+)"', source.read_text()):
        path = next(path for path in (source.parent / name, native / "include" / name) if path.exists())
        files += included(path, native)
    return files


def object_of(source):
    return f"CMakeFiles/khaoz_native_objects.dir/src/{source}.o" if "tests" not in source else \
        f"tests/CMakeFiles/khaoz_gpu_wait_fixture.dir/{Path(source).name}.o"


def products():
    return {f"lib{name}{SUFFIX}": ("SHARED_LIBRARY", name, sources) for name, sources in SHARED.items()} | {
        name: ("EXECUTABLE", name, sources) for name, sources in PROGRAMS.items()}


def cmake():
    native = Path.cwd()
    folder = native / "out/build" / after("--preset")
    sources = sorted({source for _, _, sources in products().values() for source in sources})
    if "--build" not in ARGUMENTS:
        folder.mkdir(parents=True, exist_ok=True)
        (folder / "CMakeCache.txt").write_text(
            f"CMAKE_MAKE_PROGRAM:FILEPATH={Path(__file__).with_name('ninja')}\n"
            f"KHAOZ_NATIVE_DOMAINS:STRING={value('-DKHAOZ_NATIVE_DOMAINS=')}\n//Test HAVE_IT\nHAVE_IT:INTERNAL=1\n")
        lines = [f"build {object_of(source)}: CXX_COMPILER__objects ../../../src/{source}\n" for source in sources]
        for path, (kind, target, members) in products().items():
            lines.append(f"build {path}: CXX_{kind}_LINKER__{target}_Release {' '.join(map(object_of, members))}\n"
                         "  LINK_FLAGS = none\n")
        (folder / "build.ninja").write_text("".join(lines))
        flags = re.findall(r"flag (\S+)", (native / "CMakeLists.txt").read_text())
        (folder / "compile_commands.json").write_text(json.dumps([{
            "directory": str(folder), "file": os.path.normpath(native / "src" / source), "output": object_of(source),
            "arguments": [os.environ["CXX"], *flags, "-o", object_of(source), "-c", str(native / "src" / source)],
        } for source in sources]))
        return None
    records = {}
    for source in sources:
        files = included(Path(os.path.normpath(native / "src" / source)), native)
        text = "".join(map(code, files))
        if "#error" in text:
            fail(f"{source}: error")
        target = folder / object_of(source)
        target.parent.mkdir(parents=True, exist_ok=True)
        if not target.exists() or target.read_text() != text:
            target.write_text(text)
        records[object_of(source)] = [str(file) for file in files]
    (folder / "deps.json").write_text(json.dumps(records))
    for path, (_, _, members) in products().items():
        (folder / path).write_text("".join((folder / object_of(source)).read_text() for source in members))


def ninja():
    if ARGUMENTS[1] == "targets":
        for output, rule in re.findall(r"^build (\S+): (\S+)", Path("build.ninja").read_text(), re.M):
            print(f"{output}: {rule}")
    elif ARGUMENTS[1] == "deps":
        for output, files in json.loads(Path("deps.json").read_text()).items():
            print(f"{output}: #deps {len(files)}, deps mtime 1 (VALID)")
            print("".join(f"    {file}\n" for file in files))


def ctest():
    outcome = "" if "TEST_FAULT" not in (Path(after("--test-dir")) / "khaoz_native_tests").read_text() else "<failure/>"
    Path(after("--output-junit")).write_text(
        f'<testsuite><testcase name="render.Cpu" status="run">{outcome}</testcase></testsuite>')
    return fail("render.Cpu failed") if outcome else None


def compiler():
    source = Path(ARGUMENTS[-1] if "-fsyntax-only" not in ARGUMENTS else ARGUMENTS[ARGUMENTS.index("-fsyntax-only") - 1])
    if value("-I").endswith("/signed"):
        signed = Path(value("-I")) / "khaoz"
    else:
        native = next(folder for folder in source.parents if folder.name == "native")
        return fail(f"{source}: error: unknown type") if "PLAIN_FAULT" in "".join(
            file.read_text() for file in included(source, native)) else None
    if "NARROWS_WHEN_SIGNED" in source.read_text() and "KHAOZ_FORCE_SIGNED" in "".join(
            path.read_text() for path in signed.glob("*.h")):
        fail(f"{source}: error: narrowing")
    return None


def linter(fault):
    faulty = [path for path in ARGUMENTS if path.endswith((".cpp", ".hpp", ".h")) and fault in Path(path).read_text()]
    return fail(f"{faulty}: {fault}") if faulty else None


def references(project):
    found = [project]
    for item in ET.parse(project).iter("ProjectReference"):
        found += references((project.parent / item.attrib["Include"]).resolve())
    return found


def dotnet_build(solution):
    for item in ET.parse(solution).iter("Project"):
        project = (solution.parent / item.attrib["Path"]).resolve()
        texts = {path: path.read_text() for member in references(project) for path in sorted(member.parent.glob("*.cs"))}
        if any("COMPILE_FAULT" in text for text in texts.values()):
            fail(f"{project.name}: error CS0000")
        tests = [line.split()[2:] for path, text in texts.items() if path.parent == project.parent
                 for line in text.splitlines() if line.startswith("// test ")]
        output = project.parent / "bin/Release/net10.0"
        output.mkdir(parents=True, exist_ok=True)
        (output / f"{project.stem}.dll").write_text(json.dumps({"tests": tests, "code": "".join(texts.values())}))
        for name in re.findall(r"stage (\w+)", project.read_text()):
            library = f"lib{name}{SUFFIX}"
            (output / library).write_bytes((Path(value("-p:KhaozNativeLibPath=")) / library).read_bytes())


def selected(test, expression):
    """Evaluate a vstest filter over the test's name and traits."""
    name, *traits = test
    facts = {"FullyQualifiedName": name, **dict(trait.split("=") for trait in traits)}

    def clause(match):
        fact, operator, wanted = match.groups()
        found = facts.get(fact, "")
        answer = wanted in found if "~" in operator else wanted == found
        return str(answer != operator.startswith("!"))

    text = re.sub(r"(\w+)(!=|!~|=|~)([^&|()]+)", clause, expression)
    return eval(text.replace("&", " and ").replace("|", " or "))


def dotnet_test(library):
    built = json.loads(library.read_text())
    if "WRITES_ITS_OUTPUT" in built["code"]:
        (library.parent / "left-behind").write_text("x")
    if "CHANGES_THE_TREE" in built["code"]:
        (Path.cwd() / "README.md").write_text("changed while the gate ran\n")
    (library.parent / ".scratch").mkdir(exist_ok=True)
    (library.parent / f".scratch/{os.getpid()}").touch()
    tests = [test for test in built["tests"] if selected(test, value("/TestCaseFilter:"))]
    if not tests:
        return print("No test matches the given testcase filter")
    root = ET.Element("TestRun", xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010")
    for name, *traits in tests:
        skipped = "Category=Native" in traits and os.environ.get("KE_NATIVE_TESTS") != "1"
        result = ET.SubElement(root, "UnitTestResult", testName=name, duration="0:0:1.5",
                               outcome="NotExecuted" if skipped else "Failed" if "outcome=Failed" in traits else "Passed")
        ET.SubElement(result, "Message").text = "golden 'one' regressed"
    ET.SubElement(root, "Counters", total=str(len(tests)))
    file = value("/Logger:trx;LogFileName=")
    ET.ElementTree(root).write(Path(value("/ResultsDirectory:")) / file)
    return fail("tests failed") if any(result.get("outcome") == "Failed" for result in root) else None


def dotnet():
    if ARGUMENTS[0] == "build":
        return dotnet_build(Path(ARGUMENTS[1]))
    return dotnet_test(Path(ARGUMENTS[1])) if ARGUMENTS[0] == "vstest" else None


def build_slot():
    """Run the parts of a job file side by side as their needs allow. FIXTURE_LOST names a part that never starts."""
    if ARGUMENTS[0] != "job":
        return sys.exit(subprocess.run(ARGUMENTS[ARGUMENTS.index("--") + 1:]).returncode)
    parts = json.loads(Path(after("--file")).read_text())["parts"]
    if "--check" in ARGUMENTS:
        return None
    running, done = {}, set()
    while len(done) < len(parts):
        for name in parts.keys() - running.keys():
            if done.issuperset(parts[name].get("needs", ())):
                running[name] = subprocess.Popen(parts[name]["run"] if name != os.environ.get("FIXTURE_LOST") else ["true"])
        name = next(name for name in running if name not in done)
        running[name].wait()
        done.add(name)
    return None


def main():
    with open(os.environ["FIXTURE_CALLS"], "a") as calls:
        calls.write(json.dumps({"tool": NAME, "arguments": ARGUMENTS}) + "\n")
    {"cmake": cmake, "ninja": ninja, "ctest": ctest, "c++": compiler, "clang-tidy": lambda: linter("TIDY_FAULT"),
     "clang-format": lambda: linter("FORMAT_FAULT"), "dotnet": dotnet, "build-slot": build_slot}[NAME]()


if __name__ == "__main__":
    main()
