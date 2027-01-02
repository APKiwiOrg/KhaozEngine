"""A small repository with the layout the native gate reads, stand-ins for the tools it runs and the steps to expect."""

import contextlib
import importlib.util
import io
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import time
import unittest
from unittest import mock

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "scripts"))
sys.path.append(str(ROOT / "native/scripts"))
from check_conventions import CHECKS
from native_gate.gate import STATE, Gate, Options
from native_gate.jobs import InOrder
from native_gate.locks import run_lock
from native_gate.planner import GROUPS, Planner
from native_gate.receipts import write_json
from native_gate.run import Summary, _build_native, run_planned_part

SPEC = importlib.util.spec_from_file_location("native_gate_command", ROOT / "scripts/native-gate.py")
COMMAND = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(COMMAND)

# Apple's git and python3 in /usr/bin look the real tool up anew for each PATH, which takes up to half a minute on a busy Mac.
GIT = subprocess.run(["git", "--exec-path"], check=True, capture_output=True, text=True).stdout.strip()

RENDER = "KhaozEngine.Render.Tests"
VULKAN = "KhaozEngine.Gpu.Vulkan.Tests"
TOOLING = "tools/ScriptProbe.Tests"
SCRIPT = "scripts/probe.sh"
OTHER_SCRIPT = "scripts/hooks/other-probe.pl"
TOOLING_WORKFLOW = ".github/workflows/probe.yml"
TOOLING_DATA = ".github/fixtures/capture data.ini"
TOOLING_VERIFY = "tools/ScriptProbe.Verify"
TOOLING_VERIFY_DEPENDENCY = "tools/ScriptProbe.Support"
COPIED = ("scripts/ci-product-build.py", "scripts/world_data_projects.py", "scripts/build-release-tests.sh",
          "scripts/resolve-release-test-stage.sh", "build/WorldDataTestStage.targets",
          "scripts/check_conventions.py", "scripts/required_test_lists.py", "scripts/csharp_test_source.py", "scripts/managed_test_index.py",
          "scripts/object_store_folder.py",
          "native/scripts/tidy-source.py", "native/scripts/lint_header.py")
# Questions a run asks over and over are answered without starting Python.
TOOL = """#!/bin/sh
case "$*" in
*--version) echo "{name} ${{{version}:-1}}" ;;
*--show-only=json-v1) echo render.Cpu ;;
--show-sdk-version) echo 26.0 ;;
DARWIN_USER_CACHE_DIR) echo "$HOME/" ;;
"-t deps") exec cat deps.txt ;;
"-t targets all") exec sed -n 's/^build \\([^ ]* [^ ]*\\).*/\\1/p' build.ninja ;;
*) exec {python} -B -E -S {toolchain} {name} "$@" ;;
esac
"""
LINTER = """#!/bin/sh
case "$*" in *--version) echo "{name} ${{{version}:-1}}"; exit ;; esac
for word; do
    case "$word" in *.cpp|*.hpp|*.h) if grep -H {fault} "$word"; then exit 1; fi ;; esac
done
"""
# GitHub's API, from the files of a test. Nothing here reaches the network.
GITHUB = """#!/bin/sh
for word; do path="${{word#repos/APKiwiOrg/KhaozEngine/}}"; done
case "$*" in *--paginate*) pages=all ;; *) pages=first ;; esac
exec cat "$FIXTURE_GITHUB/$pages/${{path%%\\?*}}"
"""
LINTERS = {"clang-tidy": "TIDY_FAULT", "clang-format": "FORMAT_FAULT"}
VERSIONS = {"clang-tidy": "FIXTURE_TIDY", "c++": "FIXTURE_COMPILER"}
TOOLS = ("cmake", "ninja", "ctest", "c++", "clang-tidy", "clang-format", "dotnet", "gh", "xcrun", "getconf")
# The conventions that fail when a document names them after the word FAULT.
GUARDS = {name: word for name, command in CHECKS.items() for word in command
          if word.startswith("scripts/") and name != "required test names"}
FAULTS = "git grep -q 'FAULT {name}$' -- docs README.md"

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
REQUIRED = {"managed": set(), "loader": set(), "ctest": set(), "ctest-gpu": {"render.Device"}, "managed-gpu": {"V.One.A", "V.Absent.A(row:1)", "V.Absent.A(row:2)"}, "managed-gpu-wait": {"V.Wait.A"},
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
    suite, own = sys.argv[sys.argv.index("--suite") + 1], {"worlddata.Tiles"}
    if "--without-tests" in sys.argv and sys.argv[sys.argv.index("--without-tests") + 1:][:1] != ["worlddata"]:
        sys.exit("--without-tests takes worlddata")
    required = set(REQUIRED[suite])
    if suite == "ctest":
        required |= {"abi.AbiHeaderIsC11", "khaoz_native_abi"}
        required |= own if "--domains=worlddata" in sys.argv else {"render.Cpu"} if "--without-tests" in sys.argv else {"render.Cpu"} | own
    sys.exit(not required <= names or "--without-tests" in sys.argv and bool(own & names))
"""
MANAGED = """REQUIRED_SUITES = {}
def managed_projects(root):
    return (root / "native/ci/managed-tests.txt").read_text().split()
"""
LISTS_TEST = """import pathlib, sys
sys.exit("FAULT lists" in pathlib.Path(__file__).with_name("check-required-tests.py").read_text())
"""
SHARDS = "print('NativeRendererGpu=Required')\n"
FAULT_PARTS = """FAULT_PARTS = ("1", "2")
def fault_filter(part):
    return {"1": "(FullyQualifiedName~F.One.|FullyQualifiedName~F.Extra.)", "2": "FullyQualifiedName~F.Two."}[part]
"""
LISTS = [{"suite": "Vulkan candidate", "reason": "no driver here", "absent": ["V.Absent.A"]},
         {"suite": "Vulkan renderer faults", "reason": "it draws them differently", "failures": {"F.Two.A": "golden 'one' regressed"}}]
SCOPE = """full: build/** test-shared/** *.*proj *.props *.slnx
tooling: scripts/** native/scripts/**
ignore: docs/**/*.md README.md
"""


def project(name, *references, test=False, stages=()):
    items = [f'<ProjectReference Include="../{other}/{other}.csproj" />' for other in references]
    if stages:
        items.append('<ProjectReference Include="../native/KhaozEngine.Native.csproj" />')
    if test:
        items.append('<PackageReference Include="Microsoft.NET.Test.Sdk" />')
    return f"<Project>\n<!-- {' '.join(f'stage {library}' for library in stages)} -->\n<ItemGroup>{''.join(items)}</ItemGroup>\n</Project>\n"


def cases(*names, **traits):
    return "".join(f"// test {name} {' '.join(f'{key}={value}' for key, value in traits.items())}\n" for name in names)


def files():
    """The text of every file the fixture writes itself."""
    texts = {
        ".gitignore": "bin/\nobj/\n/native/out/\n/local-feed/\n",
        ".github/ci-scope.txt": SCOPE, ".github/ci-projects.json": "{}\n",
        ".github/workflows/product-ci.yml": "jobs:\n  printf 'scripts/%s.py\\n' test_lists \\\n    test_native_handoff |\n",
        "README.md": "Fixture\n", "docs/notes.md": "Notes\n", ".prose-baseline": "# prose\n", ".filesize-baseline": "# sizes\n", ".testhealth-baseline": "# tests\n",
        "test-shared/ManagedImageCodec.runsettings": "<RunSettings />\n",
        "native/areas.txt": "core core\naudio audio\ngpu gpu\nrender render\nworld physics\n", "Directory.Build.props": "<Project />\n",
        "native/CMakeLists.txt": "# flag -O2\n", "native/.clang-tidy": "Checks: all\n", "native/.clang-format": "Style: one\n",
        "native/include/khaoz/khaoz_core.h": "enum khaoz_core_kind {\n    KHAOZ_CORE_ONE = 1\n};\n",
        "native/include/khaoz/khaoz_gpu.h": "void khaoz_gpu_open();\n",
        "native/include/khaoz/khaoz_render.h": "void khaoz_render_draw();\n",
        "native/include/khaoz/khaoz_world.h": "void khaoz_world_step();\n",
        "native/src/abi/abi_version.cpp": '#include "khaoz/khaoz_core.h"\nint version = 1;\n',
        "native/src/audio/audio.cpp": "int audio = 1;\n",
        "native/src/gpu/metal/metal.hpp": "int metal_width = 1;\n",
        "native/src/gpu/metal/device.cpp": '#include "metal.hpp"\nint metal = 1;\n',
        "native/src/gpu/vulkan/device.cpp": "int vulkan = 1;\n",
        "native/src/platform/host.cpp": "#ifdef __APPLE__\nint host = 1;\n#endif\n",
        "native/src/gpu/gpu.cpp": '#include "khaoz/khaoz_gpu.h"\nint gpu = 1;\n',
        "native/src/render/render.hpp": "int width = 4;\n",
        "native/src/render/render.cpp": '#include "render.hpp"\n#include "khaoz/khaoz_render.h"\nint render = 1;\n',
        "native/src/physics/world.cpp": '#include "khaoz/khaoz_world.h"\nint world = 1;\n',
        "native/tests/test_render.cpp": '#include "../src/render/render.hpp"\nint test = 1;\n',
        "native/tests/gpu_wait_fixture.cpp": "int wait = 1;\n", "native/tests/fixture.cpp": "int fixture = 1;\n",
        "native/ci/managed-tests.txt": "KhaozEngine.Physics.Tests/KhaozEngine.Physics.Tests.csproj\n",
        "native/scripts/test_lists.py": LISTS_TEST,
        "native/scripts/test_native_handoff.py": "raise SystemExit('this takes minutes')  # check-required-tests.py\n",
        "native/scripts/check-required-tests.py": ROSTER, "native/scripts/run-managed-tests.py": MANAGED,
        "native/scripts/generate-bindings.sh": 'exec python3 "$(dirname "$0")/bindings.py"\n',
        "native/KhaozEngine.Native.csproj": project("KhaozEngine.Native"),
        "native/managed/KhaozNative.Render.g.cs": "// bindings\n",
        "scripts/gpu-test-shards.py": SHARDS, "native/scripts/native_gpu_fault_parts.py": FAULT_PARTS,
        "scripts/check-required-test-names.py": 'import sys\nassert sys.argv[1:] == ["--index"]\n',
        "scripts/native-gate-moltenvk.json": json.dumps(LISTS), "scripts/example.sh": "exit 0\n",
        "KhaozEngine.Plain/Plain.cs": "class Plain { }\n",
        "KhaozEngine.Plain.Tests/Tests.cs": cases("P.One.A", "P.Two.A"),
        "KhaozEngine.Audio.Tests/Tests.cs": cases("S.One.A"),
        "KhaozEngine.Physics/World.cs": "class World { }\n",
        "KhaozEngine.Physics.Tests/Tests.cs": cases("W.One.A") + cases("W.Native.A", Category="Native"),
        "KhaozEngine.Terrain/Terrain.cs": "class Terrain { }\n", "KhaozEngine.TileWorld/Tiles.cs": "class Tiles { }\n",
        "KhaozEngine.MapDoc/Map.cs": "class Map { }\n",
        "KhaozEngine.Updates.Tool/Tool.cs": "class Tool { }\n", "tools/Probe/Probe.cs": "class Probe { }\n",
        "KhaozEngine.Tests/Tests.cs": cases("Architecture.One.A"),
        "KhaozEngine.Render3D/Scene.cs": "class Scene { }\n",
        f"{RENDER}/Tests.cs": (
            cases("KhaozEngine.Tests.Gpu.GoldenSnapshotTests.Golden3D_One") + cases("R.One.A")
            + cases(*(f"G.{name}.A" for name in ("One", "Two", "Three", "Four", "Five", "New")), NativeRendererGpu="Required", Category="Diagnostic")
            + cases("F.One.A", Category="Diagnostic") + cases("F.Two.A", outcome="Failed", Category="Diagnostic")),
        **{f"{RENDER}/{name}.cs": "[MetalCandidateFact]\n" + cases(f"X.{name}.A", Category="Diagnostic")
           + cases(f"X.{name}.VulkanA", outcome="Failed", Category="Diagnostic")
           for name in ("MetalCandidateTests", "MetalMemoryTests")},
        f"{VULKAN}/Tests.cs": (cases("V.One.A", Category="Native") + cases("V.Wait.A", Category="Native", VulkanFixture="Required")
                               + cases("V.Absent.A(row:1)", "V.Absent.A(row:2)", outcome="Failed", Category="Native")),
        f"{VULKAN[:-6]}/Backend.cs": "class Backend { }\n", "KhaozEngine.Render3D/Shaders/sky.slang": "float4 sky;\n",
    }
    projects = {
        "KhaozEngine.Plain": {}, "KhaozEngine.Physics": {}, "KhaozEngine.Render3D": {}, "KhaozEngine.Terrain": {},
        "KhaozEngine.TileWorld": {}, "KhaozEngine.MapDoc": {}, "KhaozEngine.Updates.Tool": {},
        "KhaozEngine.Tests": {"references": ["KhaozEngine.TileWorld"], "test": True, "stages": ["khaoz_native"]},
        "KhaozEngine.Audio.Tests": {"test": True, "stages": ["khaoz_native"]},
        "KhaozEngine.Plain.Tests": {"references": ["KhaozEngine.Plain"], "test": True},
        "KhaozEngine.Physics.Tests": {"references": ["KhaozEngine.Physics"], "test": True, "stages": ["khaoz_native"]},
        RENDER: {"references": ["KhaozEngine.Render3D"], "test": True, "stages": ["khaoz_native"]},
        VULKAN[:-6]: {}, VULKAN: {"references": [VULKAN[:-6]], "test": True, "stages": ["khaoz_native"]},
    }
    for name, details in projects.items():
        texts[f"{name}/{name}.csproj"] = project(name, *details.get("references", ()), test=details.get("test", False),
                                                 stages=details.get("stages", ()))
    texts["tools/Probe/Probe.csproj"] = project("Probe", "KhaozEngine.Updates.Tool", test=True, stages=["khaoz_native"]).replace(
        'Include="../', 'Include="../../')
    tooling_project = f"{TOOLING}/ScriptProbe.Tests.csproj"
    texts.update({
        tooling_project: project("ScriptProbe.Tests", test=True),
        ".github/workflows/tooling-validation.yml": f"steps:\n  - run: dotnet test {tooling_project}\n",
        SCRIPT: "exit 0\n",
        OTHER_SCRIPT: "exit 0;\n",
        TOOLING_WORKFLOW: "jobs:\n",
        TOOLING_DATA: "probe=1\n",
        f"{TOOLING_VERIFY}/ScriptProbe.Verify.csproj":
            '<Project><ItemGroup><ProjectReference Include="../ScriptProbe.Support/ScriptProbe.Support.csproj" /></ItemGroup></Project>',
        f"{TOOLING_VERIFY}/Program.cs": "class Verify { }\n",
        f"{TOOLING_VERIFY_DEPENDENCY}/ScriptProbe.Support.csproj": project("ScriptProbe.Support"),
        f"{TOOLING_VERIFY_DEPENDENCY}/Support.cs": "class Support { }\n",
        f"{TOOLING}/Launcher.cs": 'record struct LaunchOptions(string Command);\n'
                                'class Launcher { public const string Script = "probe.sh"; }\n',
        f"{TOOLING}/Fixture.cs": 'class ProbeFixture { string Script = $"{Launcher.Script}"; }\n',
        f"{TOOLING}/Inputs.cs": 'class Inputs { string Workflow = "probe.yml", Data = "capture data.ini", '
                                'Verifier = "ScriptProbe.Verify.dll"; }\n',
        f"{TOOLING}/Direct.cs": 'namespace Tooling; class Direct { string Script = "probe.sh"; [Fact] public void Run() {} }\n'
                                + cases("Tooling.Direct.Run"),
        f"{TOOLING}/Indirect.cs": "namespace Tooling; class Indirect { ProbeFixture Fixture = new(); [Fact] public void Run() {} }\n"
                                  + cases("Tooling.Indirect.Run"),
        f"{TOOLING}/Other.cs": 'namespace Tooling; class Other { string Script = "other-probe.pl"; [Fact] public void Run() {} }\n'
                               + cases("Tooling.Other.Run"),
        f"{TOOLING}/Unrelated.cs": "namespace Tooling; class Unrelated { [Fact] public void Run() {} }\n"
                                   + cases("Tooling.Unrelated.Run", outcome="Failed"),
    })
    inside = "".join(f'<Project Path="{name}/{name}.csproj" />' for name in projects if name != VULKAN)
    texts["KhaozEngine.slnx"] = f"<Solution>{inside}</Solution>\n"
    for name in ("check-native-build-flags", "check-native-fp-scope", "check-checkpoint-reads", "check-native-abi", "bindings"):
        texts[f"native/scripts/{name}.py"] = CHECK
    texts["native/scripts/check-native-dev-sources.py"] = DATABASE + CHECK
    for name, script in GUARDS.items():
        faults = FAULTS.format(name=name)
        texts[script] = f"import os, sys\nsys.exit(not os.system({faults!r}))\n" if script.endswith(".py") else f"! {faults}\n"
    presets = ("macos-arm64", "macos-arm64-dev", "linux-x64", "linux-arm64")
    texts["native/CMakePresets.json"] = json.dumps({"configurePresets": [{"name": name} for name in presets]})
    texts["native/ci/build-recipe.json"] = json.dumps({
        "linux_verification": {"tidy_package": "clang-tidy==1", "format_package": "clang-format==1"},
        "shipping": {rid: {"preset": preset} for rid, preset in (
            ("osx-arm64", "macos-arm64"), ("linux-x64", "linux-x64"), ("linux-arm64", "linux-arm64"))}})
    return texts


def hosted_job(conclusion="success", checkout=None, native="", **details):
    """The job of Product CI that compiles for a Mac. It checked out a merge with this native tree, or the commit itself."""
    return {"name": "Build: native-osx-arm64", "status": "completed" if conclusion else "in_progress", "conclusion": conclusion,
            "steps": [{"name": "Build and test macOS", "conclusion": conclusion}], "checkout": checkout, "native": native, **details}


def hosted_run(commit, *attempts, status="completed"):
    """A run of Product CI with the jobs of each attempt."""
    return {"head_sha": commit, "status": status, "attempts": attempts}


class Repository:
    """One copy of the fixture with a branch that left its base."""

    def __init__(self, folder):
        self.folder = Path(folder).resolve()
        self.root = self.folder / "repository"
        self.calls = self.folder / "calls.jsonl"
        self.tools = self.folder / "tools"
        self.slots = self.folder / "slots"
        self.times = self.folder / ".cache/khaozengine/native-gate"
        self.github = self.folder / "github"
        # Runs inside this process take themselves for a Mac, whatever the host is.
        self.rid = "osx-arm64"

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
        (self.tools / "python3").symlink_to(sys.executable)
        self.slots.mkdir()
        self.add_tool("build-slot", self.slots)
        # A suite that took longer than a part may is divided by the times of its classes.
        write_json(self.times / "timings.json", {"Vulkan renderer": 250})
        write_json(self.times / "classes/Vulkan-renderer.json", {"G.One": 70, "G.Two": 65, "G.Three": 60, "G.Four": 27, "G.Five": 22, "G.New": 4})
        (self.tools / "libvulkan").write_text("loader\n")
        self.git("init", "-q", "-b", "main")
        self.commit("base")
        self.git("branch", "base")
        return self

    def add_tool(self, name, folder=None):
        path = (folder or self.tools) / name
        text = GITHUB if name == "gh" else LINTER if name in LINTERS else TOOL
        path.write_text(text.format(name=name, version=VERSIONS.get(name, "FIXTURE_OTHER"), python=sys.executable,
                                    toolchain=self.tools / "toolchain.py", fault=LINTERS.get(name)))
        path.chmod(0o755)

    def write(self, path, text):
        target = self.root / path
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_text(text, encoding="utf-8")

    def append(self, path, text):
        file = self.root / path
        self.write(path, (file.read_text(encoding="utf-8") if file.exists() else "") + text)

    def move_in(self, path, text):
        """Write a file as a move from elsewhere does, with a time from before every build."""
        self.write(path, text)
        os.utime(self.root / path, (1, 1))

    def replace(self, path, old, new):
        text = (self.root / path).read_text(encoding="utf-8")
        if old not in text:
            raise ValueError(f"{path} has no {old}")
        self.write(path, text.replace(old, new))

    def restore(self, commit="HEAD"):
        self.git("reset", "-q", "--hard", commit)
        self.git("clean", "-fdq")

    def git(self, *arguments):
        return subprocess.run(["git", "-C", str(self.root), *arguments], check=True, capture_output=True, text=True,
                              env=self.environment()).stdout.strip()

    def commit(self, message):
        self.git("add", "-A")
        self.git("commit", "-q", "-m", message)

    def product_ci(self, *runs):
        """Put runs of Product CI where the stand-in for gh finds them, the oldest first."""
        shutil.rmtree(self.github, ignore_errors=True)

        def answer(path, key, entries):
            pages = [{key: entries[start:start + 100]} for start in range(0, len(entries) or 1, 100)]
            write_json(self.github / "all" / path, pages)
            write_json(self.github / "first" / path, pages[:1])

        listed = []
        for number, run in enumerate(runs, 1):
            attempts = run["attempts"]
            listed.append({"id": number, "head_sha": run["head_sha"], "status": run["status"], "run_attempt": len(attempts),
                           "created_at": f"2026-01-{number:02}T00:00:00Z", "html_url": f"https://github.invalid/runs/{number}"})
            for attempt, jobs in enumerate(attempts, 1):
                jobs = [{**job, "id": number * 10000 + attempt * 1000 + place} for place, job in enumerate(jobs)]
                for job in jobs:
                    job["html_url"] = f"https://github.invalid/runs/{number}/job/{job['id']}"
                    log = self.github / f"first/actions/jobs/{job['id']}/logs"
                    log.parent.mkdir(parents=True)
                    log.write_text("2026-01-01T00:00:00.1Z [command]/opt/homebrew/bin/git log -1 --format=%H\n"
                                   f"2026-01-01T00:00:00.2Z {job['checkout'] or run['head_sha']}\n")
                    write_json(self.github / f"first/git/trees/{job['checkout']}", {"tree": [{"path": "native", "sha": job["native"]}]})
                answer(f"actions/runs/{number}/attempts/{attempt}/jobs", "jobs", jobs)
        answer("actions/workflows/product-ci.yml/runs", "workflow_runs", listed)

    def environment(self, **extra):
        return {"PATH": f"{self.tools}:{GIT}:/usr/bin:/bin", "HOME": str(self.folder), "LANG": "C.UTF-8",
                "GIT_CONFIG_NOSYSTEM": "1", "GIT_AUTHOR_NAME": "Fixture", "GIT_AUTHOR_EMAIL": "fixture@example.invalid",
                "GIT_COMMITTER_NAME": "Fixture", "GIT_COMMITTER_EMAIL": "fixture@example.invalid",
                "CXX": str(self.tools / "c++"), "CLANG_TIDY": str(self.tools / "clang-tidy"),
                "CLANG_FORMAT": str(self.tools / "clang-format"), "FIXTURE_CALLS": str(self.calls),
                "KHAOZ_NATIVE_VULKAN_LOADER": str(self.tools / "libvulkan"), "FIXTURE_GITHUB": str(self.github), **extra}

    def gate(self, *arguments, jobs=False, process=False, **environment):
        """Run the gate and return its exit code, its output and what became of each step.

        It runs in this process, or as one of its own, or with a process for each part of a job.
        """
        if jobs:
            environment["PATH"] = f"{self.slots}:{self.environment()['PATH']}"
        self.calls.write_text("")
        earlier = self._summaries()
        environment, arguments = self.environment(**environment), ["scripts/native-gate.py", "--base", "base", *arguments]
        if jobs or process:
            result = subprocess.run([sys.executable, "-B", *arguments], cwd=self.root, env=environment, stdout=subprocess.PIPE,
                                    stderr=subprocess.STDOUT, text=True)
            code, output = result.returncode, result.stdout
        else:
            code, output = self._inside(arguments, environment)
        summary = next((json.loads(path.read_text()) for path in self._summaries() - earlier), {"steps": []})
        return Run(code, output, {row["step"]: row for row in summary["steps"]}, summary)

    def _summaries(self):
        return set((self.root / "native/out/gate/runs").glob("*/summary.json"))

    def _inside(self, arguments, environment):
        output = io.StringIO()
        with (self.inside(environment), mock.patch.object(sys, "argv", arguments), mock.patch.object(COMMAND, "ROOT", self.root),
              mock.patch("native_gate.run.choose_runner", lambda root, ci: Inside(root)),
              contextlib.redirect_stdout(output), contextlib.redirect_stderr(output)):
            return COMMAND.main(), output.getvalue()

    @contextlib.contextmanager
    def inside(self, environment=None):
        """Give this process the environment and the host of the fixture."""
        with (mock.patch.dict(os.environ, environment or self.environment(), clear=True),
              mock.patch("native_gate.gate.host_rid", return_value=self.rid)):
            yield

    def build(self, final, **environment):
        """Run the native build alone, or accept its receipt."""
        self.calls.write_text("")
        run = f"build-{time.monotonic_ns()}"
        with (self.inside(self.environment(**environment)), run_lock(self.root / STATE, run),
              contextlib.redirect_stdout(io.StringIO())):
            gate = Gate(self.root, Options(base="HEAD", final=final), run)
            return _build_native(gate, Inside(self.root), Summary(gate))

    def plan(self, base="HEAD", **options):
        """Plan a run on the build folder as it is."""
        with self.inside():
            gate = Gate(self.root, Options(base=base, **options), "plan")
            gate.trust_build()
            return Planner(gate).make()

    def called(self, tool, detail="arguments"):
        calls = [json.loads(line) for line in self.calls.read_text().splitlines()]
        return [call[detail] for call in calls if call["tool"] == tool]


class Inside(InOrder):
    """Runs every part in this process."""

    def start(self, part, plan):
        return run_planned_part(self.root, part.name, plan)


class Run:
    def __init__(self, code, output, steps, summary):
        self.code = code
        self.output = output
        self.steps = steps
        self.summary = summary

    def states(self, state):
        return {name for name, row in self.steps.items() if row["state"] == state}


def without(*groups):
    return "--skip", ",".join(group for group in GROUPS if group not in groups)


def lint(*sources):
    return {f"tidy native/{source}" for source in sources}


PLAIN, FAULT = "KhaozEngine.Plain/Plain.cs", "int TEST_FAULT = 1;\n"
RENDER_CPP, RENDER_TESTS, VULKAN_TESTS = "native/src/render/render.cpp", f"{RENDER}/Tests.cs", f"{VULKAN}/Tests.cs"
ORDINARY = {f"{name} ordinary" for name in ("Audio.Tests", "Plain.Tests", "Physics.Tests", "Render.Tests", "Tests")}
METAL = {"Metal renderer", "Metal managed goldens", "Metal candidate"}
SHARDED = {f"Vulkan renderer {number}" for number in range(1, 4)}
GPU = METAL | SHARDED | {"Vulkan managed goldens", "Vulkan renderer faults 1", "Vulkan renderer faults 2", "Vulkan candidate", "Vulkan candidate waits"}
SUITES = ORDINARY | GPU | {"Physics.Tests native"}
LOADS_THE_LIBRARY = SUITES - {"Plain.Tests ordinary"}
# The suites that run in parts and are held together.
ROSTERS = {"Vulkan renderer roster", "Vulkan renderer faults roster"}
NATIVE_CHECKS = {"build flags", "floating point scope", "checkpoint inputs", "native interface", "library interface",
                 "generated bindings"}
NATIVE_TESTS = {"native tests", "native tests of worlddata", "native tests on Vulkan"}
ON_NATIVE = {*NATIVE_TESTS, "format", *NATIVE_CHECKS}
MAC_SOURCES = lint("src/gpu/metal/device.cpp", "src/platform/host.cpp")
EVERY_SOURCE = MAC_SOURCES | lint("src/abi/abi_version.cpp", "src/audio/audio.cpp", "src/gpu/gpu.cpp", "src/gpu/vulkan/device.cpp",
                                  "src/physics/world.cpp", "src/render/render.cpp", "tests/fixture.cpp", "tests/gpu_wait_fixture.cpp",
                                  "tests/test_render.cpp")
DOCUMENTS = {"whitespace", *CHECKS}
# What reads every file, so any change takes it again.
WHOLE_TREE = DOCUMENTS - {"required test names"}
HERE = ("--base", "HEAD")
DEV_BUILD = "native/out/build/macos-arm64-dev"


class GateCase(unittest.TestCase):
    """Every test changes the branch, runs the gate and puts the branch back."""

    @classmethod
    def setUpClass(cls):
        folder = tempfile.TemporaryDirectory(prefix="native-gate-")
        cls.addClassCleanup(folder.cleanup)
        cls.fixture = Repository(folder.name).create()

    def setUp(self):
        self.addCleanup(self.fixture.restore, self.fixture.git("rev-parse", "HEAD"))

    def cache(self, name, value):
        if name.startswith(("classes/", "timings")):
            # The middle of the last times would hide the value.
            self.cache(f"recent/{name}", {})
        file = self.fixture.times / name
        if file.exists():
            self.addCleanup(file.write_bytes, file.read_bytes())
        else:
            self.addCleanup(file.unlink, missing_ok=True)
        write_json(file, value)

    def listed(self, *arguments, **environment):
        """The steps a run would take, each with the reason, once the native build is done."""
        output = self.fixture.gate("--list", *arguments, **environment).output
        if "native-build" in output:
            self.build("--final" in arguments, **environment)
            output = self.fixture.gate("--list", *arguments, **environment).output
            self.assertNotIn("native-build", output)
        lines = (re.fullmatch(r"  (.+): (no earlier pass|changed .+|its last output .+|receipts are off)", line) for line in output.splitlines())
        return {line[1]: line[2] for line in lines if line}

    def plan(self, base="HEAD", final=False):
        self.build(final)
        return self.fixture.plan(base=base, final=final)

    def selected(self, base="HEAD", final=False):
        """The steps a change selects, also those that have a receipt."""
        plan = self.plan(base, final)
        return {step.name for part in plan.parts for step in part.steps} | {step.name for step, _ in plan.unchanged}

    def build(self, final=False, **environment):
        self.assertTrue(self.fixture.build(final, **environment))


SHADOW = "native/src/render/shadowed.h"


class StageCase(GateCase):
    """Builds the host library of the branch as the resolver does, each test from an empty build folder."""

    def setUp(self):
        super().setUp()
        header = "native/include/khaoz/khaoz_abi_version.h"
        self.fixture.write(header, (ROOT / header).read_text())
        self.fixture.append(RENDER_CPP, "int stage_input = 1;\n")
        self.fixture.commit("Stage inputs")
        self.enterContext(self.fixture.inside())
        self.enterContext(mock.patch("native_gate.jobs.choose_runner", lambda root, ci, stdout: Inside(root, stdout)))
        self.enterContext(mock.patch("native_incremental_stage.check_binary_identity"))
        self.stages = self.fixture.folder / "stages"
        self.start_over()

    def start_over(self):
        for left in (self.fixture.root / "native/out", self.stages):
            shutil.rmtree(left, ignore_errors=True)

    def stage(self):
        from native_incremental_stage import IncrementalStage, checked_source

        native = self.fixture.root / "native"
        source = checked_source(native)
        cache = self.stages / source["native_inputs"]
        domains = ["audio", "gpu", "physics", "render"]
        return IncrementalStage(cache, "osx-arm64", source, domains, native, "macos-arm64-dev")

    def in_build_folder(self):
        """The library that the last build linked, which the stand-in tools name for the machine they run on."""
        return next((self.fixture.root / DEV_BUILD).glob("libkhaoz_native.*"))

    def by_hand(self, *command):
        subprocess.run(["cmake", *command, "--preset", "macos-arm64-dev"], cwd=self.fixture.root / "native", check=True,
                       env=self.fixture.environment(), capture_output=True)

    def configure_other_flags(self):
        cache = self.fixture.root / DEV_BUILD / "CMakeCache.txt"
        cache.write_text(cache.read_text() + "FLAGS:STRING=-DBY_HAND\n")
        self.by_hand("-DKHAOZ_NATIVE_DOMAINS=audio;gpu;physics;render")

    def undisturbed(self):
        """The library of a branch with two headers, one of which hides another."""
        for name in ("shadowed", "found"):
            self.fixture.write(f"native/include/{name}.h", f"int {name}_further_away = 1;\n")
            self.fixture.append(RENDER_CPP, f'#include "{name}.h"\n')
        self.fixture.write(SHADOW, "int shadowed_beside = 1;\n")
        self.fixture.commit("Two headers, one of which hides another")
        return (self.stage().build() / "libkhaoz_native.dylib").read_text()
