"""A small repository with the layout the native gate reads, stand-ins for the tools it runs and the steps to expect."""

import json
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "scripts"))
from native_gate.planner import GROUPS

RENDER = "KhaozEngine.Render.Tests"
VULKAN = "KhaozEngine.Gpu.Vulkan.Tests"
COPIED = ("scripts/ci-product-build.py", "scripts/world_data_projects.py", "scripts/build-release-tests.sh",
          "scripts/resolve-release-test-stage.sh", "build/WorldDataTestStage.targets")
# Questions a run asks over and over are answered without starting Python.
TOOL = """#!/bin/sh
case "$*" in
*--version) echo "{name} ${{{version}:-1}}" ;;
*--show-only=json-v1) echo render.Cpu ;;
--show-sdk-version) echo 26.0 ;;
*) exec {python} -B {toolchain} {name} "$@" ;;
esac
"""
VERSIONS = {"clang-tidy": "FIXTURE_TIDY", "c++": "FIXTURE_COMPILER"}
TOOLS = ("cmake", "ninja", "ctest", "c++", "clang-tidy", "clang-format", "dotnet", "xcrun")
GUARDS = ("dashes", "prose", "home-paths", "scratch", "file-size", "agent-instructions", "fp-control-tests", "doc-versions")

# A check fails when a native file names it, or it and its first argument, after the word FAULT.
CHECK = """import pathlib, sys
name = pathlib.Path(__file__).stem
root = pathlib.Path(__file__).resolve().parents[1]
texts = [path.read_text() for path in root.rglob("*") if path.is_file() and "out" not in path.relative_to(root).parts]
named = {line.partition("FAULT ")[2] for line in "".join(texts).splitlines()}
sys.exit(bool(named & {name, " ".join([name, *sys.argv[1:2]])}))
"""
DATABASE = """import json, pathlib, sys
if "--database-only" in sys.argv:
    folder = pathlib.Path(sys.argv[sys.argv.index("--build") + 1])
    (folder / "lint").mkdir(exist_ok=True)
    (folder / "lint/compile_commands.json").write_text((folder / "compile_commands.json").read_text())
    sys.exit()
"""
ROSTER = """import sys, xml.etree.ElementTree as ET
REQUIRED = {"managed": set(), "loader": set(), "ctest": {"render.Cpu"}, "managed-gpu": {"V.One.A"}, "managed-gpu-wait": {"V.Wait.A"},
            "managed-gpu-render-faults": {"F.One.A", "F.Two.A"},
            "metal-native-renderer": {"G.One.A", "G.Two.A", "G.Three.A"},
            "vulkan-native-renderer": {"G.One.A", "G.Two.A", "G.Three.A", "G.Four.A", "G.Five.A"}}
def check_results(root, suite):
    cases = [(case.get("testName"), case.get("outcome")) for case in root.findall(".//{*}UnitTestResult")]
    missing = REQUIRED[suite] - {name for name, _ in cases}
    if missing or not cases or any(outcome != "Passed" for _, outcome in cases):
        raise ValueError(f"missing {sorted(missing)}")
    return len(cases)
if __name__ == "__main__":
    names = {case.get("name") for case in ET.parse(sys.argv[1]).iter("testcase")}
    sys.exit(not REQUIRED["ctest"] <= names)
"""
MANAGED = """REQUIRED_SUITES = {}
def managed_projects(root):
    return (root / "native/ci/managed-tests.txt").read_text().split()
"""
SHARDS = "print('NativeRendererGpu=Required')\n"
# Stands in for the fault tool: a fault survives when its new text says so.
BREAK = """import re, sys
faults = dict(re.findall(r'name = "(.*)"\\nfile = ".*"\\nnew = "(.*)"', open(sys.argv[1]).read()))
survived = [name for name, new in faults.items() if new == "survives"]
print(f"caught {len(faults) - len(survived)}: some\\nsurvived {len(survived)}: {', '.join(survived)}\\nnot run 0: none")
sys.exit(bool(survived))
"""
SCOPE = """full: build/** test-shared/** *.*proj *.props *.slnx
tooling: scripts/** native/scripts/**
ignore: docs/**/*.md README.md
"""


def project(name, *references, test=False, stages=()):
    items = [f'<ProjectReference Include="../{other}/{other}.csproj" />' for other in references]
    if test:
        items.append('<PackageReference Include="Microsoft.NET.Test.Sdk" />')
    return f"<Project>\n<!-- {' '.join(f'stage {library}' for library in stages)} -->\n<ItemGroup>{''.join(items)}</ItemGroup>\n</Project>\n"


def cases(*names, **traits):
    return "".join(f"// test {name} {' '.join(f'{key}={value}' for key, value in traits.items())}\n" for name in names)


def files():
    """The text of every file the fixture writes itself."""
    texts = {
        ".gitignore": "bin/\nobj/\n/native/out/\n/local-feed/\n",
        ".github/ci-scope.txt": SCOPE, ".github/ci-projects.json": "{}\n", ".github/workflows/product-ci.yml": "jobs:\n",
        "README.md": "Fixture\n", "docs/notes.md": "Notes\n", ".filesize-baseline": "# sizes\n", ".testhealth-baseline": "# tests\n",
        "test-shared/ManagedImageCodec.runsettings": "<RunSettings />\n",
        "native/areas.txt": "core core\ngpu gpu\nrender render\nworld physics\n",
        "native/CMakeLists.txt": "# flag -O2\n", "native/.clang-tidy": "Checks: all\n", "native/.clang-format": "Style: one\n",
        "native/include/khaoz/khaoz_core.h": "enum khaoz_core_kind {\n    KHAOZ_CORE_ONE = 1\n};\n",
        "native/include/khaoz/khaoz_gpu.h": "void khaoz_gpu_open();\n",
        "native/include/khaoz/khaoz_render.h": "void khaoz_render_draw();\n",
        "native/include/khaoz/khaoz_world.h": "void khaoz_world_step();\n",
        "native/src/abi/abi_version.cpp": '#include "khaoz/khaoz_core.h"\nint version = 1;\n',
        "native/src/gpu/gpu.cpp": '#include "khaoz/khaoz_gpu.h"\nint gpu = 1;\n',
        "native/src/render/render.hpp": "int width = 4;\n",
        "native/src/render/render.cpp": '#include "render.hpp"\n#include "khaoz/khaoz_render.h"\nint render = 1;\n',
        "native/src/physics/world.cpp": '#include "khaoz/khaoz_world.h"\nint world = 1;\n',
        "native/tests/test_render.cpp": '#include "../src/render/render.hpp"\nint test = 1;\n',
        "native/tests/gpu_wait_fixture.cpp": "int wait = 1;\n", "native/tests/fixture.cpp": "int fixture = 1;\n",
        "native/ci/managed-tests.txt": "KhaozEngine.Physics.Tests/KhaozEngine.Physics.Tests.csproj\n",
        "native/scripts/check-required-tests.py": ROSTER, "native/scripts/run-managed-tests.py": MANAGED,
        "native/scripts/generate-bindings.sh": 'exec python3 "$(dirname "$0")/bindings.py"\n',
        "native/KhaozEngine.Native.csproj": project("KhaozEngine.Native"),
        "native/managed/KhaozNative.Render.g.cs": "// bindings\n",
        "scripts/gpu-test-shards.py": SHARDS, "scripts/native-break.py": BREAK,
        "scripts/example.sh": "exit 0\n", "scripts/tests/example.test.sh": "sh scripts/example.sh\n",
        "KhaozEngine.Plain/Plain.cs": "class Plain { }\n",
        "KhaozEngine.Plain.Tests/Tests.cs": cases("P.One.A", "P.Two.A"),
        "KhaozEngine.Physics/World.cs": "khaoz_world_step();\n",
        "KhaozEngine.Physics.Tests/Tests.cs": cases("W.One.A") + cases("W.Native.A", Category="Native"),
        "KhaozEngine.Terrain/Terrain.cs": "class Terrain { }\n", "KhaozEngine.TileWorld/Tiles.cs": "class Tiles { }\n",
        "KhaozEngine.MapDoc/Map.cs": "class Map { }\n",
        "KhaozEngine.Tests/Tests.cs": cases("Architecture.One.A"),
        "KhaozEngine.Render3D/Scene.cs": "khaoz_render_draw();\n",
        f"{RENDER}/Tests.cs": (
            cases("KhaozEngine.Tests.Gpu.GoldenSnapshotTests.Golden3D_One") + cases("R.One.A") + cases("X.MetalCandidate.A", Category="Diagnostic")
            + cases(*(f"G.{name}.A" for name in ("One", "Two", "Three", "Four", "Five", "New")), NativeRendererGpu="Required", Category="Diagnostic")
            + cases("F.One.A", "F.Two.A", Category="Diagnostic")),
        f"{VULKAN}/Tests.cs": "khaoz_gpu_open();\n" + cases("V.One.A", Category="Native")
                              + cases("V.Wait.A", Category="Native", VulkanFixture="Required"),
    }
    projects = {
        "KhaozEngine.Plain": {}, "KhaozEngine.Physics": {}, "KhaozEngine.Render3D": {}, "KhaozEngine.Terrain": {},
        "KhaozEngine.TileWorld": {}, "KhaozEngine.MapDoc": {}, "KhaozEngine.Tests": {"references": ["KhaozEngine.TileWorld"], "test": True, "stages": ["khaoz_native"]},
        "KhaozEngine.Plain.Tests": {"references": ["KhaozEngine.Plain"], "test": True},
        "KhaozEngine.Physics.Tests": {"references": ["KhaozEngine.Physics"], "test": True, "stages": ["khaoz_native"]},
        RENDER: {"references": ["KhaozEngine.Render3D"], "test": True, "stages": ["khaoz_native"]},
        VULKAN: {"test": True, "stages": ["khaoz_native"]},
    }
    for name, details in projects.items():
        texts[f"{name}/{name}.csproj"] = project(name, *details.get("references", ()), test=details.get("test", False),
                                                 stages=details.get("stages", ()))
    inside = "".join(f'<Project Path="{name}/{name}.csproj" />' for name in projects if name != VULKAN)
    texts["KhaozEngine.slnx"] = f"<Solution>{inside}</Solution>\n"
    for area, exports in (("core", ""), ("gpu", "khaoz_gpu_open\n"), ("render", "khaoz_render_draw\n"), ("world", "khaoz_world_step\n")):
        texts[f"native/exports/{area}.txt"] = exports
    for name in ("check-native-build-flags", "check-native-fp-scope", "check-native-abi", "bindings"):
        texts[f"native/scripts/{name}.py"] = CHECK
    texts["native/scripts/check-native-dev-sources.py"] = DATABASE + CHECK
    for name in GUARDS:
        texts[f"scripts/check-{name}.sh"] = f"! grep -rq 'FAULT {name}$' docs README.md\n"
    presets = [f"{system}{kind}" for system in ("macos-arm64", "linux-x64", "linux-arm64") for kind in ("", "-dev")]
    texts["native/CMakePresets.json"] = json.dumps({"configurePresets": [{"name": name} for name in presets]})
    texts["native/ci/build-recipe.json"] = json.dumps({
        "linux_verification": {"tidy_package": "clang-tidy==1", "format_package": "clang-format==1"},
        "shipping": {rid: {"preset": preset} for rid, preset in (
            ("osx-arm64", "macos-arm64"), ("linux-x64", "linux-x64"), ("linux-arm64", "linux-arm64"))}})
    return texts


class Repository:
    """One copy of the fixture with a branch that left its base."""

    def __init__(self, folder):
        self.folder = Path(folder).resolve()
        self.root = self.folder / "repository"
        self.calls = self.folder / "calls.jsonl"
        self.tools = self.folder / "tools"
        self.slots = self.folder / "slots"

    def create(self):
        for path, text in files().items():
            self.write(path, text)
        for path in COPIED:
            self.write(path, (ROOT / path).read_text(encoding="utf-8"))
        shutil.copytree(ROOT / "scripts/native_gate", self.root / "scripts/native_gate",
                        ignore=shutil.ignore_patterns("__pycache__"))
        shutil.copy2(ROOT / "scripts/native-gate.py", self.root / "scripts/native-gate.py")
        self.tools.mkdir()
        shutil.copy2(ROOT / "scripts/tests/native_gate_toolchain.py", self.tools / "toolchain.py")
        for name in TOOLS:
            self.add_tool(name)
        self.slots.mkdir()
        self.add_tool("build-slot", self.slots)
        (self.tools / "libvulkan").write_text("loader\n")
        self.git("init", "-q", "-b", "main")
        self.commit("base")
        self.git("branch", "base")
        return self

    def add_tool(self, name, folder=None):
        path = (folder or self.tools) / name
        path.write_text(TOOL.format(name=name, version=VERSIONS.get(name, "FIXTURE_OTHER"), python=sys.executable,
                                    toolchain=self.tools / "toolchain.py"))
        path.chmod(0o755)

    def write(self, path, text):
        target = self.root / path
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_text(text, encoding="utf-8")

    def append(self, path, text):
        self.write(path, (self.root / path).read_text(encoding="utf-8") + text)

    def replace(self, path, old, new):
        text = (self.root / path).read_text(encoding="utf-8")
        if old not in text:
            raise ValueError(f"{path} has no {old}")
        self.write(path, text.replace(old, new))

    def restore(self):
        self.git("reset", "-q", "--hard")
        self.git("clean", "-fdq")

    def git(self, *arguments):
        return subprocess.run(["git", "-C", str(self.root), *arguments], check=True, capture_output=True, text=True,
                              env=self.environment()).stdout.strip()

    def commit(self, message):
        self.git("add", "-A")
        self.git("commit", "-q", "-m", message)

    def environment(self, **extra):
        return {"PATH": f"{self.tools}:/usr/bin:/bin", "HOME": str(self.folder), "LANG": "C.UTF-8",
                "GIT_CONFIG_NOSYSTEM": "1", "GIT_AUTHOR_NAME": "Fixture", "GIT_AUTHOR_EMAIL": "fixture@example.invalid",
                "GIT_COMMITTER_NAME": "Fixture", "GIT_COMMITTER_EMAIL": "fixture@example.invalid",
                "CXX": str(self.tools / "c++"), "CLANG_TIDY": str(self.tools / "clang-tidy"),
                "CLANG_FORMAT": str(self.tools / "clang-format"), "FIXTURE_CALLS": str(self.calls),
                "KHAOZ_NATIVE_VULKAN_LOADER": str(self.tools / "libvulkan"), **extra}

    def gate(self, *arguments, jobs=False, **environment):
        """Run the gate, with build-slot for jobs, and return its exit code, output and what became of each step."""
        if jobs:
            environment["PATH"] = f"{self.slots}:{self.environment()['PATH']}"
        self.calls.write_text("")
        result = subprocess.run([sys.executable, "-B", "scripts/native-gate.py", "--base", "base", *arguments], cwd=self.root,
                                env=self.environment(**environment), stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
        runs = sorted((self.root / "native/out/gate/runs").glob("*/summary.json"), key=lambda path: path.stat().st_mtime_ns)
        summary = json.loads(runs[-1].read_text()) if runs else {"steps": []}
        return Run(result.returncode, result.stdout, {row["step"]: row for row in summary["steps"]})

    def called(self, tool):
        calls = [json.loads(line) for line in self.calls.read_text().splitlines()]
        return [call["arguments"] for call in calls if call["tool"] == tool]


class Run:
    def __init__(self, code, output, steps):
        self.code = code
        self.output = output
        self.steps = steps

    def states(self, state):
        return {name for name, row in self.steps.items() if row["state"] == state}


def lint(*sources):
    return {f"{step} native/{source}" for step in ("tidy", "signed enums") for source in sources}


RENDER_CPP, RENDER_TESTS, VULKAN_TESTS = "native/src/render/render.cpp", f"{RENDER}/Tests.cs", f"{VULKAN}/Tests.cs"
ORDINARY = {"Plain.Tests ordinary", "Physics.Tests ordinary", "Render.Tests ordinary", "Tests ordinary"}
METAL = {"Metal renderer 1", "Metal renderer 2", "Metal managed goldens", "Metal candidate"} if sys.platform == "darwin" else set()
RENDERERS = METAL | {*(f"Vulkan renderer {number}" for number in range(1, 5)), "Vulkan managed goldens",
                     "Vulkan renderer faults 1", "Vulkan renderer faults 2"}
CANDIDATES = {"Vulkan candidate", "Vulkan candidate waits"}
NATIVE_CHECKS = {"build flags", "floating point scope", "native interface", "library interface", "generated bindings"}
ROSTERS = {f"{name} roster" for name in ("Vulkan renderer", "Vulkan renderer faults", *(["Metal renderer"] if METAL else []))}
WITH_LIBRARY = {"native tests", "library interface", "Physics.Tests native", "Physics.Tests ordinary",
                "Render.Tests ordinary", "Tests ordinary", *RENDERERS, *CANDIDATES}
ONLY_MANAGED = ("--skip", ",".join(group for group in GROUPS if group not in ("managed", "guards")))
READS_RENDER_HEADER = {*lint("src/render/render.cpp", "tests/test_render.cpp"), "whitespace", "format", "floating point scope",
                       "native interface"}


class GateCase(unittest.TestCase):
    """Every test changes the branch, runs the gate and puts the branch back, so all share the receipts of the first run."""

    @classmethod
    def setUpClass(cls):
        folder = tempfile.TemporaryDirectory(prefix="native-gate-")
        cls.addClassCleanup(folder.cleanup)
        cls.fixture = Repository(folder.name).create()
        # No rule places the first file, so every step is chosen.
        cls.fixture.write("unknown.dat", "1\n")
        cls.fixture.append("native/CMakeLists.txt", "# flag -O1\n")
        cls.fixture.append(RENDER_CPP, "int more = 1;\n")
        cls.fixture.commit("branch")
        cls.first = cls.fixture.gate(jobs=True)

    def setUp(self):
        self.addCleanup(self.fixture.restore)

    def ran(self, run):
        """What a run did, without the native build, which every restored file makes stale."""
        self.assertEqual(run.code, 0, run.output)
        return run.states("passed") - ROSTERS - {"native build"}

    def listed(self, *arguments, **environment):
        """What a run would do and why, once the native build is done."""
        output = self.fixture.gate("--list", *arguments, **environment).output
        if "native-build" in output:
            self.assertEqual(self.fixture.gate("--skip", ",".join(GROUPS), *arguments, **environment).code, 0)
            output = self.fixture.gate("--list", *arguments, **environment).output
        lines = (line.strip().partition(": ") for line in output.splitlines())
        return {name: reason for name, _, reason in lines if name in self.first.steps}
