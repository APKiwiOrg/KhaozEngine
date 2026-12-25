"""Run the native gate on a small repository with stand-in tools, and check what it runs, skips and refuses."""

import contextlib
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import time
import unittest

ROOT = Path(__file__).resolve().parents[2]
sys.path[:0] = [str(ROOT / "scripts"), str(ROOT / "scripts/tests")]
from native_gate.binaries import object_identity
from native_gate.parts import exclusive
from native_gate.planner import GROUPS, Part, check_writes
from native_gate.receipts import Inputs, Receipts, read_json, write_json
from native_gate.tree import GateError, Tree
from native_gate_fixture import GUARDS, RENDER, VULKAN, Repository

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


class GateRuns(unittest.TestCase):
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
        if "native-build" in self.fixture.gate("--list", *arguments, **environment).output:
            self.assertEqual(self.fixture.gate("--skip", ",".join(GROUPS), *arguments, **environment).code, 0)
        output = self.fixture.gate("--list", *arguments, **environment).output
        lines = (line.strip().partition(": ") for line in output.splitlines())
        return {name: reason for name, _, reason in lines if name in self.first.steps}

    def test_the_first_run_takes_every_step_through_the_job_file(self):
        every = lint("src/abi/abi_version.cpp", "src/gpu/gpu.cpp", "src/physics/world.cpp", "src/render/render.cpp",
                     "tests/fixture.cpp", "tests/gpu_wait_fixture.cpp", "tests/test_render.cpp")
        self.assertEqual(self.ran(self.first), {
            "native tests", "format", "doc versions", "whitespace", "managed build", "Physics.Tests native",
            "scripts/tests/example.test.sh", *NATIVE_CHECKS, *every, *ORDINARY, *RENDERERS, *CANDIDATES})
        self.assertEqual(self.first.states("passed") & ROSTERS, ROSTERS)

    def test_a_comment_in_native_code_keeps_every_test_receipt(self):
        self.fixture.append("native/src/render/render.hpp", "// A comment.\n")
        self.assertEqual(self.listed().keys(), READS_RENDER_HEADER)

    def test_a_changed_header_reruns_what_reads_it(self):
        self.fixture.replace("native/src/render/render.hpp", "width = 4", "width = 5")
        self.assertEqual(self.listed().keys(), READS_RENDER_HEADER | WITH_LIBRARY | {"managed build"})

    def test_a_changed_header_is_linted_once_and_by_every_reader_in_a_final_run(self):
        self.fixture.replace("native/src/render/render.hpp", "width = 4;", "width = 5;  // PLAIN_FAULT")
        run = self.fixture.gate("--base", "HEAD", "--skip", ",".join(group for group in GROUPS if group != "lint"))
        self.assertEqual((run.code, set(run.steps) - {"native build"}, run.states("failed")), (
            1, {*lint("tests/test_render.cpp"), "parse native/src/render/render.cpp"}, {"parse native/src/render/render.cpp"}), run.output)
        sources = {name for name in self.listed("--base", "HEAD", "--final") if name.startswith(("tidy", "signed"))}
        self.assertEqual(sources, lint("src/render/render.cpp", "tests/test_render.cpp"))

    def test_a_changed_project_file_or_setting_reruns_what_reads_it(self):
        self.fixture.append("KhaozEngine.Plain/KhaozEngine.Plain.csproj", "<!-- changed -->\n")
        self.assertEqual(self.listed().keys(), {"managed build", "Plain.Tests ordinary", "Tests ordinary",
                                                "scripts/tests/example.test.sh", "whitespace", "doc versions"})
        self.fixture.restore()
        self.fixture.append("test-shared/ManagedImageCodec.runsettings", "<!-- changed -->\n")
        self.assertEqual(self.listed().keys(), {"managed build", "Physics.Tests native", "whitespace", "doc versions",
                                                *ORDINARY, *RENDERERS, *CANDIDATES})

    def test_another_tool_version_reruns_its_steps(self):
        self.assertEqual(self.listed().keys(), set())
        self.assertEqual(self.listed(FIXTURE_TIDY="2").keys(), {name for name in self.first.steps if name.startswith("tidy ")})
        self.assertIn("native-build", self.fixture.gate("--list", FIXTURE_COMPILER="2").output)

    def test_a_changed_gate_script_reruns_everything(self):
        self.fixture.append("scripts/native_gate/steps.py", "# changed\n")
        steps = self.listed()
        self.assertEqual({name for name in self.first.steps if name not in steps}, {"native build", *ROSTERS})
        self.assertTrue(all("gate scripts: scripts/native_gate/steps.py" in reason for reason in steps.values()), steps)

    def test_a_fault_in_each_kind_of_step_is_named(self):
        fixture = self.fixture
        for name in ("check-native-build-flags", "check-native-fp-scope", "check-native-abi --source", "check-native-abi --binary",
                     "bindings"):
            fixture.append("native/CMakeLists.txt", f"# FAULT {name}\n")
        fixture.append("native/tests/test_render.cpp", "int TEST_FAULT = 1;\n")
        fixture.append(RENDER_CPP, "// TIDY_FAULT FORMAT_FAULT NARROWS_WHEN_SIGNED\n")
        fixture.append("docs/notes.md", "trailing \nFAULT doc-versions\n")
        fixture.write("scripts/example.sh", "exit 1\n")
        for name in ("P.One.A", "R.One.A"):
            fixture.replace(f"KhaozEngine.{'Plain' if name[0] == 'P' else 'Render'}.Tests/Tests.cs", f"{name} ", f"{name} outcome=Failed ")
        fixture.replace("KhaozEngine.Physics.Tests/Tests.cs", "W.Native.A ", "W.Native.A outcome=Failed ")
        fixture.write("KhaozEngine.Tests/Tests.cs", "class Empty { }\n")
        for name in ("Golden3D_One", "X.MetalCandidate.A", "F.One.A", "F.Two.A", "G.Two.A"):
            fixture.replace(RENDER_TESTS, f"{name} ", f"{name} outcome=Failed ")
        fixture.replace(RENDER_TESTS, "// test G.Five.A ", "// renamed G.Six.A ")
        for name in ("V.One.A", "V.Wait.A"):
            fixture.replace(VULKAN_TESTS, f"{name} ", f"{name} outcome=Failed ")
        # A failure is tolerated only in the suite and for the reason the list names.
        known = fixture.folder / "known-failures"
        known.write_text("# Known here\nvulkan-native-renderer: G.Two.A => golden '\nPlain.Tests ordinary: P.One.A => timed out\n"
                         "managed-gpu-render-faults: F.One.A\nmanaged-gpu-render-faults: F.Two.A => regressed\n")
        run = fixture.gate("--known-failures", str(known), jobs=True)
        self.assertEqual(run.code, 1)
        self.assertEqual(run.states("failed") | run.states("not run"), {
            "native tests", "format", "doc versions", "whitespace", "scripts/tests/example.test.sh", *NATIVE_CHECKS,
            *lint("src/render/render.cpp"), "Plain.Tests ordinary", "Render.Tests ordinary", "Tests ordinary",
            "Physics.Tests native", *(METAL - {"Metal renderer 2"}), "Vulkan managed goldens", *CANDIDATES, "Vulkan renderer roster"}, run.output)
        self.assertIn("found no test", run.steps["Tests ordinary"]["reason"])
        for name in run.states("failed"):
            self.assertIn(name, run.output)
        self.assertEqual(self.listed("--known-failures", str(known)).keys(), run.states("failed") - ROSTERS,
                         "a failed step left a receipt")

    def test_a_list_of_faults_runs_only_on_request_and_names_what_survived(self):
        faults = self.fixture.folder / "faults.toml"
        fault = '[[fault]]\nname = "{}"\nfile = "{}"\nnew = "{}"\nproject = "KhaozEngine.Plain.Tests"\n'
        native, managed = fault.format("one", "native/src/gpu/gpu.cpp", "2"), fault.format("two", "KhaozEngine.Plain/Plain.cs", "{}")
        faults.write_text(native + managed.format("caught"))
        run = self.fixture.gate("--faults", str(faults))
        self.assertEqual(self.ran(run) - {"managed build"}, {"faults faults 1/1"}, run.output)
        self.assertIn("2 faults caught", run.output)
        self.assertEqual(self.listed("--faults", str(faults)).keys(), set())
        faults.write_text(native + managed.format("survives"))
        run = self.fixture.gate("--faults", str(faults))
        self.assertEqual((run.code, run.states("failed")), (1, {"faults faults 1/1"}), run.output)
        self.assertIn("survived 1: two", run.steps["faults faults 1/1"]["reason"])

    def test_a_failed_build_stops_what_needs_it(self):
        self.fixture.append("native/src/gpu/gpu.cpp", "#error\n")
        run = self.fixture.gate()
        self.assertEqual((run.code, set(run.steps)), (1, {"native build"}), run.output)
        self.fixture.restore()
        self.fixture.append("KhaozEngine.Plain/Plain.cs", "COMPILE_FAULT\n")
        run = self.fixture.gate()
        self.assertEqual((run.code, run.states("failed"), run.states("not run")),
                         (1, {"managed build"}, {"Plain.Tests ordinary"}), run.output)
        self.fixture.restore()
        self.fixture.append("native/CMakeLists.txt", "# FAULT check-native-abi --require-domains\n")
        self.fixture.append("KhaozEngine.TileWorld/Tiles.cs", "class More { }\n")
        run = self.fixture.gate(*ONLY_MANAGED)
        self.assertEqual((run.code, run.states("failed")), (1, {"managed build"}), run.output)

    def test_a_guard_of_the_final_run_is_named(self):
        for name in GUARDS[:-1]:
            self.fixture.append("README.md", f"FAULT {name}\n")
        run = self.fixture.gate("--final", "--skip", ",".join(group for group in GROUPS if group != "guards"))
        self.assertEqual((run.code, run.states("failed")), (1, {*GUARDS[:-1]}), run.output)
        presets = [call[call.index("--preset") + 1] for call in self.fixture.called("cmake")]
        self.assertTrue(presets and not any(preset.endswith("-dev") for preset in presets), presets)

    def test_tests_that_write_into_the_tree_fail(self):
        self.fixture.append("KhaozEngine.Plain.Tests/Tests.cs", "WRITES_ITS_OUTPUT\n")
        self.fixture.append("KhaozEngine.Physics.Tests/Tests.cs", "CHANGES_THE_TREE\n")
        run = self.fixture.gate(*ONLY_MANAGED)
        self.assertEqual((run.code, run.states("failed")), (1, {"Plain.Tests ordinary", "the working tree"}), run.output)

    def test_a_part_that_never_ran_fails(self):
        self.fixture.append("scripts/example.sh", "# changed\n")
        run = self.fixture.gate(jobs=True, FIXTURE_LOST="scripts-1")
        self.assertEqual((run.code, run.states("not run")), (1, {"scripts/tests/example.test.sh"}), run.output)

    def test_a_ci_environment_reads_no_receipt(self):
        output = self.fixture.gate("--list", GITHUB_ACTIONS="true").output
        self.assertIn("native-build", output)

    def test_a_change_with_a_place_selects_its_readers_only(self):
        self.fixture.append("KhaozEngine.Plain/Plain.cs", "class More { }\n")
        self.fixture.append("scripts/example.sh", "# changed\n")
        chosen = {"managed build", "Plain.Tests ordinary", "scripts/tests/example.test.sh", "whitespace", "doc versions"}
        self.assertEqual(self.listed("--base", "HEAD").keys(), chosen)
        timings = self.fixture.root / "native/out/gate/timings.json"
        self.addCleanup(write_json, timings, read_json(timings))
        write_json(timings, {**read_json(timings), "scripts/tests/example.test.sh": 200})
        self.assertEqual(self.listed("--base", "HEAD").keys(), chosen - {"scripts/tests/example.test.sh"})


class Receipt(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory(prefix="native-gate-")
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
        self.git("init", "-q")
        self.git("commit", "-q", "--allow-empty", "-m", "base")
        self.base = self.git("rev-parse", "HEAD")
        self.git("commit", "-q", "--allow-empty", "-m", "branch")
        self.receipts = Receipts(self.root / "state", Tree(self.root), base=self.base)
        self.inputs = Inputs().value("command", "one").files("files", {"a": "1"})
        self.path = self.receipts.write("step", self.inputs, 1, "log", {})

    def git(self, *arguments):
        identity = ("-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid", "-c", "commit.gpgsign=false",
                    "-c", "core.hooksPath=/dev/null")
        return subprocess.run(["git", "-C", str(self.root), *identity, *arguments], check=True, capture_output=True,
                              text=True).stdout.strip()

    def rewrite(self, **values):
        write_json(self.path, {**read_json(self.path), **values})

    def test_stands_for_the_same_inputs_only(self):
        self.assertIsNotNone(self.receipts.find("step", self.inputs))
        self.assertIsNone(self.receipts.find("step", Inputs().value("command", "one").files("files", {"a": "2"})))
        self.assertIsNone(self.receipts.find("other step", self.inputs))

    def test_of_a_final_run_is_no_older_than_the_base(self):
        self.rewrite(epoch=0)
        self.assertIsNone(self.receipts.find("step", self.inputs))
        self.rewrite(epoch=2**40, head=self.git("commit-tree", "-m", "elsewhere", self.git("write-tree")))
        self.assertIsNone(self.receipts.find("step", self.inputs))

    def test_that_was_altered_does_not_stand(self):
        self.rewrite(inputs={"command": "two"})
        self.assertIsNone(self.receipts.find("step", self.inputs))
        self.path.write_text("{")
        self.assertIsNone(self.receipts.find("step", self.inputs))


class Writers(unittest.TestCase):
    def test_two_parts_never_share_a_folder_they_write(self):
        first = Part("first", "build", [], writes=["a/bin"])
        with self.assertRaisesRegex(GateError, "first and second could write"):
            check_writes([first, Part("second", "test", [], writes=["a/bin/deep"])])
        check_writes([first, Part("middle", "test", [], needs=["first"]),
                      Part("second", "test", [], needs=["middle"], writes=["a/bin"])])

    def test_a_killed_part_keeps_its_folder_until_its_commands_are_gone(self):
        with tempfile.TemporaryDirectory(prefix="native-gate-") as name:
            folder = Path(name)
            # The command's own child outlives it, as a build does its driver.
            child = ("import pathlib, signal, time\n"
                     f"done = pathlib.Path({name!r}, 'done')\n"
                     "def end(*_):\n    time.sleep(0.5)\n    done.touch()\n    raise SystemExit\n"
                     f"signal.signal(signal.SIGINT, end)\npathlib.Path({name!r}, 'ready').touch()\ntime.sleep(60)")
            driver = f"import subprocess, sys, time\nsubprocess.Popen([sys.executable, '-c', {child!r}])\ntime.sleep(60)"
            part = subprocess.Popen([sys.executable, "-B", "-c", (
                "import sys\nfrom pathlib import Path\nfrom native_gate.children import Children\n"
                "from native_gate.parts import exclusive\n"
                f"with exclusive(Path({name!r}), ['a/bin']) as locks, Children(locks) as children:\n"
                f"    with children.run([sys.executable, '-c', {driver!r}]) as process:\n        process.wait()")],
                cwd=ROOT / "scripts", stderr=subprocess.DEVNULL)
            deadline = time.monotonic() + 60
            while not (folder / "ready").exists() and time.monotonic() < deadline:
                time.sleep(0.02)
            part.kill()
            part.wait()
            with self.assertRaises(GateError), exclusive(folder, ["a/bin"]):
                pass
            while time.monotonic() < deadline:
                with contextlib.suppress(GateError), exclusive(folder, ["a/bin"]):
                    break
                time.sleep(0.02)
            self.assertTrue((folder / "done").exists())

    def test_two_runs_never_write_one_folder(self):
        with tempfile.TemporaryDirectory(prefix="native-gate-") as folder:
            with exclusive(Path(folder), ["a/bin"]):
                with self.assertRaisesRegex(GateError, "Another run of the gate writes a/bin"):
                    with exclusive(Path(folder), ["b", "a/bin"]):
                        pass
            with exclusive(Path(folder), ["a/bin"]):
                pass


@unittest.skipUnless(shutil.which("c++"), "no C++ compiler")
class Identity(unittest.TestCase):
    def compiled(self, folder, text):
        source = Path(folder) / "source.cpp"
        source.write_text(text)
        subprocess.run(["c++", "-g", "-O2", "-c", source, "-o", source.with_suffix(".o")], check=True)
        return object_identity(source.with_suffix(".o"))

    def test_of_an_object_follows_its_code_alone(self):
        code = "extern int other(int);\nint table[] = {1, 2, 3};\nint run(int v) { return other(v) + table[v]; }\n"
        with tempfile.TemporaryDirectory(prefix="native-gate-") as folder:
            before = self.compiled(folder, code)
            if sys.platform == "darwin":
                self.assertEqual(before, self.compiled(folder, "// A comment.\n\n" + code))
            for old, new in (("{1, 2, 3}", "{1, 2, 4}"), ("other(v) +", "other(v) -"), ("other(", "another("), ("run", "walk")):
                self.assertNotEqual(before, self.compiled(folder, code.replace(old, new)), new)


if __name__ == "__main__":
    unittest.main()
