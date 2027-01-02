"""Check the parts of the native gate that need no repository to build: tree, receipts, results, sources and locks."""

import contextlib
import functools
import io
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import time
from types import SimpleNamespace
import unittest
from unittest import mock

ROOT = Path(__file__).resolve().parents[2]
sys.path[:0] = [str(ROOT / "scripts")]
from native_gate.children import Children, group_exists
from native_gate.gate import without_comments
from native_gate.jobs import Job
from native_gate.lint_steps import mac_sources
from native_gate.lint_tests import LONG, WORKFLOW, reached, started
from native_gate.locks import part_lock, run_lock
from native_gate.native_build import NativeBuild
from native_gate.native_steps import NativeCompile
from native_gate.parts import result_path
from native_gate.planner import Part, check_writes, hosted_gpu_runs
from native_gate.receipts import Receipts, read_json, write_json
from native_gate.rosters import NAMESPACE, read_results
from native_gate.run import FAILED, PASSED, Summary, _collect
from native_gate.shader_caches import shader_cache
from native_gate.sources import include_readers
from native_gate.steps import Step, StepFailed
from native_gate.tree import GateError, Tree
from side_by_side import SideBySide

# A Git hook or shell can pass on its index or folder, and git -C would still write there.
for name in subprocess.run(["git", "rev-parse", "--local-env-vars"], check=True, capture_output=True, text=True).stdout.split():
    os.environ.pop(name, None)


@functools.lru_cache(maxsize=None)
def repository():
    """This checkout with its new scripts, read by one Git process, because opening thousands of files takes minutes on a busy Mac."""
    folder = tempfile.TemporaryDirectory(prefix="native-gate-")
    unittest.addModuleCleanup(folder.cleanup)
    state = Path(folder.name)
    index = subprocess.run(["git", "-C", ROOT, "rev-parse", "--git-path", "index"], check=True, capture_output=True, text=True).stdout.strip()
    shutil.copyfile(ROOT / index, state / "index")
    tree = Tree(ROOT, state, refresh=False)
    tree.git("add", "--update")
    tree.git("add", "native/scripts", "native/ci")
    return Tree(ROOT, state, refresh=False)


class HostedGpuRuns(unittest.TestCase):
    def asked(self, path):
        return [command.partition(" -f ")[2] for command in hosted_gpu_runs({path}, "main")]

    def test_a_change_of_the_renderer_asks_for_the_whole_hosted_gpu_run(self):
        metal, vulkan, windows = "legs=metal-native -f renderer=native", "legs=vulkan-native -f renderer=both", "legs=windows-vulkan-native"
        for path, legs in {
                "native/src/gpu/gpu.cpp": [metal, vulkan], "native/src/render/render.cpp": [metal, vulkan],
                "KhaozEngine.Render3D/Scene.cs": [metal, vulkan],
                "KhaozEngine.Render3D/Shaders/sky.slang": [metal, vulkan], "native/src/gpu/vulkan/device.cpp": [metal, vulkan, windows],
                "KhaozEngine.Gpu.Vulkan/Backend.cs": [metal, vulkan, windows], "native/src/audio/audio.cpp": [],
                "native/src/platform/tests/test_platform_replay.cpp": [],
                "native/src/gpu/presentation/win32_vulkan_window.cpp": [metal, vulkan, windows], "native/managed/NativeGpuApi.cs": [metal, vulkan],
                "KhaozEngine.Terrain.Render3D/Cover.cs": [metal, vulkan], "build/KhaozEngine.Shaders.targets": [metal, vulkan]}.items():
            with self.subTest(path):
                self.assertEqual(self.asked(path), legs)

    def test_a_change_of_the_metal_windows_asks_for_the_hosted_run_that_opens_them(self):
        ordinary, both, vulkan = "legs=metal-native -f renderer=ordinary", "legs=metal-native -f renderer=both", "legs=vulkan-native -f renderer=both"
        for path, legs in {
                "KhaozEngine.Windowing/AppWindow.cs": [ordinary], "KhaozEngine.Game/GameAppDisposal.cs": [ordinary],
                "native/src/platform/platform_cocoa_window.mm": [ordinary], "KhaozEngine.Gpu/IGpuCloseOutcome.cs": [both, vulkan],
                "KhaozEngine.Gpu.Metal/Internal/Cpp/CppMetalWindowDevice.cs": [both, vulkan], "native/src/gpu/metal/window.cpp": [both, vulkan],
                "KhaozEngine.Render.Tests/Gpu/MetalWindowCaptureGpuTests.cs": [both, vulkan]}.items():
            with self.subTest(path):
                self.assertEqual(self.asked(path), legs)


class Trees(unittest.TestCase):
    """A small repository for each test, so that they can run at the same time."""

    def setUp(self):
        folder = tempfile.TemporaryDirectory(prefix="native-gate-")
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name).resolve()
        self.state = self.root / "out/gate"
        self.git("init", "-q")
        for name, text in {".gitignore": "out/\n*.log\n", "kept.txt": "kept\n", "script.sh": "exit 0\n"}.items():
            (self.root / name).write_text(text)
        self.git("add", "-A")
        self.git("commit", "-q", "-m", "base")

    def git(self, *arguments):
        identity = ("-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid", "-c", "commit.gpgsign=false",
                    "-c", "core.hooksPath=/dev/null")
        return subprocess.run(["git", "-C", str(self.root), *identity, *arguments], check=True, capture_output=True,
                              text=True).stdout.strip()

    def changed(self):
        return Tree(self.root, self.state).changed_since("HEAD")

    def test_counts_every_kind_of_change_whatever_the_settings_of_the_user(self):
        for name, value in (("status.showUntrackedFiles", "no"), ("core.fileMode", "false")):
            self.git("config", name, value)
        self.assertEqual(self.changed(), set())
        (self.root / "new").mkdir()
        (self.root / "new/source.cpp").write_text("int broken\n")
        (self.root / "script.sh").chmod(0o755)
        self.assertEqual(self.changed(), {"new/source.cpp", "script.sh"})
        (self.root / "kept.txt").write_text("other\n")
        self.git("update-index", "--assume-unchanged", "kept.txt")
        # A new index of the gate starts as a copy of the user's.
        shutil.rmtree(self.state)
        shutil.rmtree(self.root / "new")
        self.assertEqual(self.changed(), {"kept.txt", "script.sh"})
        self.git("update-index", "--no-assume-unchanged", "kept.txt")
        (self.root / "kept.txt").unlink()
        self.assertEqual(self.changed(), {"kept.txt", "script.sh"})

    def test_counts_an_ignored_file_only_while_git_holds_it(self):
        self.assertEqual(self.changed(), set())
        (self.root / "run.log").write_text("one\n")
        self.assertEqual(self.changed(), set())
        self.git("add", "--force", "run.log")
        self.assertEqual(self.changed(), {"run.log"})
        (self.root / "run.log").write_text("two\n")
        self.assertEqual(self.changed(), {"run.log"})
        self.git("rm", "-q", "-f", "--cached", "run.log")
        self.assertEqual(self.changed(), set())

    def test_counts_a_rename_that_changes_only_the_case(self):
        self.assertEqual(self.changed(), set())
        os.rename(self.root / "kept.txt", self.root / "Kept.txt")
        self.assertEqual(self.changed(), {"Kept.txt", "kept.txt"})
        self.git("rm", "-q", "--cached", "kept.txt")
        self.git("add", "Kept.txt")
        self.assertEqual(self.changed(), {"Kept.txt", "kept.txt"})
        os.rename(self.root / "Kept.txt", self.root / "kept.txt")
        self.git("reset", "-q")
        self.assertEqual(self.changed(), set())

    def test_leaves_the_index_of_the_user_alone(self):
        (self.root / "kept.txt").write_text("other\n")
        (self.root / "new.txt").write_text("new\n")
        before = self.git("status", "--porcelain")
        tree = Tree(self.root, self.state)
        self.assertEqual(tree.files.keys(), {".gitignore", "kept.txt", "new.txt", "script.sh"})
        self.assertEqual(tree.texts(["new.txt"]), {"new.txt": "new\n"})
        self.assertEqual(self.git("status", "--porcelain"), before)

    def test_parts_read_the_tree_as_the_run_found_it(self):
        start = Tree(self.root, self.state)
        (self.root / "kept.txt").write_text("moved\n")
        (self.root / "script.sh").chmod(0o755)
        part = Tree(self.root, self.state, refresh=False)
        self.assertEqual(part.files, start.files)
        self.assertEqual(part.moved(), {"kept.txt", "script.sh"})


class BuildFolder(unittest.TestCase):
    # Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2463
    def test_a_name_counts_as_an_include_wherever_a_macro_can_hold_it(self):
        texts = {"plain.c": '#include "sub/Feature.h"', "import.mm": "#import <feature.h>", "held.h": '#define PICK "feature.h"',
                 "quoted.c": "#include HEADER(feature.h)", "split.c": '#include \\\n "feature.h"', "other.c": '#include "other.h"',
                 "comment.h": "// README.md says why the mesh is there", "document.c": '#include "readme.md"', "word.c": "#include <mesh>"}
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory).resolve()
            subprocess.run(["git", "init", "-q", root], check=True)
            (root / "native").mkdir()
            for name, text in texts.items():
                (root / "native" / name).write_text(f"{text}\n")
            subprocess.run(["git", "-C", root, "add", "-A"], check=True)
            tree = Tree(root, root / "state")
            for path, readers in (("native/x/feature.h", ["held.h", "import.mm", "plain.c", "quoted.c", "split.c"]),
                                  ("native/README.md", ["document.c"]), ("native/map/mesh", ["word.c"]), ("native/nobody.h", [])):
                with self.subTest(path):
                    self.assertEqual(sorted(include_readers(tree, [path])), [f"native/{name}" for name in readers])

    # Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2463
    def test_a_file_that_git_does_not_know_is_a_stranger_however_the_compiler_names_it(self):
        with tempfile.TemporaryDirectory() as directory:
            root, link = Path(directory).resolve() / "repository", Path(directory).resolve() / "link"
            (root / "native/src").mkdir(parents=True)
            link.symlink_to(root)
            build = NativeBuild(SimpleNamespace(root=root, files={"native/src/Known.h": "1 blob"}), "dev")
            names = {"by its path": f"{root}/native/src/gone.h", "from the build folder": "../../../src/gone.h",
                     "through a link": f"{link}/native/src/gone.h", "in another case": f"{root}/Native/src/gone.h"}
            fine = [f"{root}/native/src/Known.h", f"{link}/native/src/known.h", f"{root}/native/out/build/dev/made.h", "/usr/include/stdio.h"]
            for how, name in names.items():
                for compiled, strangers in ((20, 1), (12, 0), (5, 0)):
                    log = f"a.o: #deps 9, deps mtime {compiled} (VALID)\n" + "".join(f"    {file}\n" for file in [*fine, name])
                    with self.subTest(how, compiled=compiled), mock.patch.object(build, "ninja", return_value=log):
                        self.assertEqual(len(build.strangers(since=10, started=15)), strangers)


class Receipt(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory(prefix="native-gate-")
        self.addCleanup(folder.cleanup)
        self.receipts = Receipts(Path(folder.name), since=1000)
        self.inputs = {"command": "one", "files": "two"}
        self.path = self.receipts.write("step", self.inputs, 1, "log", {}, "head")

    def rewrite(self, **values):
        write_json(self.path, {**read_json(self.path), **values})

    def test_stands_for_the_same_inputs_only(self):
        self.assertIsNotNone(self.receipts.find("step", self.inputs))
        self.assertIsNone(self.receipts.find("step", {**self.inputs, "files": "three"}))
        self.assertIsNone(self.receipts.find("other step", self.inputs))
        self.assertEqual(self.receipts.explain("step", {**self.inputs, "files": "three"}), "changed files")

    def test_of_a_final_run_is_no_older_than_the_base(self):
        self.rewrite(epoch=1000)
        self.assertIsNotNone(self.receipts.find("step", self.inputs))
        self.rewrite(epoch=999)
        self.assertIsNone(self.receipts.find("step", self.inputs))

    def test_that_was_altered_does_not_stand(self):
        self.rewrite(inputs={"command": "two"})
        self.assertIsNone(self.receipts.find("step", self.inputs))
        self.path.write_text("{")
        self.assertIsNone(self.receipts.find("step", self.inputs))


class Code(unittest.TestCase):
    def test_is_all_of_a_file_but_its_comments(self):
        code = ['auto url = "http://one"; char slash = \'"\';', 'auto raw = R"x(// kept " )x";', "int one = 1;"]
        text = f"// A comment.\n\n{code[0]} // More\n/* over\n two lines */\n{code[1]}\nint one = 1; /* \"quoted\" */\n"
        self.assertEqual(without_comments(text), code)


class Results(unittest.TestCase):
    def read(self, total=1, info=""):
        with tempfile.TemporaryDirectory(prefix="native-gate-") as folder:
            path = Path(folder) / "results.trx"
            path.write_text(f'<TestRun xmlns="{NAMESPACE[1:-1]}"><UnitTestResult testName="A.B" outcome="Passed" duration="0:0:1" />'
                            f'<Counters total="{total}" />{info}</TestRun>')
            return read_results(path)[1]

    def test_of_a_run_that_was_cut_short_do_not_count(self):
        self.assertEqual([result.name for result in self.read()], ["A.B"])
        with self.assertRaisesRegex(StepFailed, "stopped before the run was complete"):
            self.read(info='<RunInfo outcome="Error"><Text>Test Run Aborted.</Text></RunInfo>')
        with self.assertRaisesRegex(StepFailed, "totals"):
            self.read(total=2)

    def test_of_a_part_that_was_cut_short_are_no_pass(self):
        """Also not when it recorded a pass for each of its steps before it was cut short."""
        with tempfile.TemporaryDirectory(prefix="native-gate-") as folder:
            gate = mock.Mock(run=Path(folder))
            for finished, code in ((True, PASSED), (False, FAILED)):
                write_json(result_path(gate.run, "part"), {"finished": finished, "steps": {"step": {"state": "passed", "seconds": 1}}})
                summary = Summary(gate)
                _collect(gate, Part("part", "test", [Step(gate, "step")]), summary)
                self.assertEqual(summary.code, code)


class LintTests(unittest.TestCase):
    def test_a_test_is_reached_by_every_file_it_reads(self):
        texts = {
            ".github/workflows/product-ci.yml": "printf 'scripts/%s.py\\n' test_one \\\n  test_two |\n",
            "native/scripts/test_one.py": 'run("check-lists.py"); read(NATIVE / "src/gpu/CMakeLists.txt")',
            "native/scripts/test_two.py": "import other", "native/scripts/other.py": "", "native/scripts/unnamed.sh": "",
            "native/scripts/check-lists.py": "import shared", "native/scripts/shared.py": 'read("required-ctest", "CMakeLists.txt")',
            "native/ci/required-ctest/gpu.txt": "", "native/src/gpu/CMakeLists.txt": "", "native/src/render/CMakeLists.txt": ""}
        tree = mock.Mock(files=dict.fromkeys(texts, "content"), texts=lambda paths: {path: texts[path] for path in paths if path in texts})
        for path, tests in {
                "native/scripts/test_one.py": {"test_one"}, "native/scripts/shared.py": {"test_one"}, "native/scripts/other.py": {"test_two"},
                "native/ci/required-ctest/gpu.txt": {"test_one"}, "native/src/gpu/CMakeLists.txt": {"test_one"},
                "native/src/render/CMakeLists.txt": set(), "native/scripts/unnamed.sh": set()}.items():
            with self.subTest(path):
                found = reached(tree, {path})
                self.assertEqual(found.keys(), tests)
                self.assertTrue(all(path in reads for reads in found.values()))

    def test_of_the_repository_are_reached_by_files_that_they_name_in_pieces(self):
        rows = {
            "native/src/render/CMakeLists.txt": "test_native_ci", "native/src/render/producers/producers.cmake": "test_native_ci",
            "native/tests/fixtures/tiles/tiles.trace": "test_native_ci",
            "KhaozEngine.Physics.Jolt.Tests/KhaozEngine.Physics.Jolt.Tests.csproj": "test_native_ci",
            "native/managed/NativeGpuApi.cs": "test_native_abi", "native/managed/KhaozNative.Gpu.g.cs": "test_native_abi"}
        whole = repository()
        rows.update({path: "test_native_ci" for path in whole.files if path.startswith("native/src/") and path.endswith(("/CMakeLists.txt", ".cmake"))
                     or path.startswith("native/tests/") and path.endswith("/CMakeLists.txt")})
        texts = whole.texts([path for path in whole.files if path in (WORKFLOW, *rows) or path.startswith(("native/scripts/", "native/ci/"))])
        tree = mock.Mock(files=dict.fromkeys(texts, "content"), texts=lambda paths: {path: texts[path] for path in paths if path in texts})
        for path, test in rows.items():
            with self.subTest(path):
                self.assertIn(path, reached(tree, {path}).get(test, ()))
        self.assertNotIn("test_native_ci", reached(tree, {"native/src/render/frame.cpp"}))

    def test_reads_the_list_of_the_real_job(self):
        names = started((ROOT / WORKFLOW).read_text(encoding="utf-8"))
        self.assertLessEqual(LONG, set(names))
        self.assertEqual([name for name in names if not (ROOT / f"native/scripts/{name}.py").is_file()], [])
        with self.assertRaises(GateError):
            started("jobs:\n")


class Compilers(unittest.TestCase):
    def test_differ_by_every_variable_that_cmake_takes_up(self):
        def described(**environment):
            gate = mock.Mock()
            gate.tools.compiler.return_value = ["one"]
            with mock.patch.dict(os.environ, environment):
                return NativeCompile.compiler(gate)

        plain = described()
        self.assertEqual(plain, described(EDITOR="ed"))
        for name in ("CFLAGS", "CXXFLAGS", "LDFLAGS", "CPPFLAGS", "CMAKE_PREFIX_PATH", "CMAKE_OSX_ARCHITECTURES", "SDKROOT",
                     "MACOSX_DEPLOYMENT_TARGET", "CC", "CXX", "CPATH", "LIBRARY_PATH", "PKG_CONFIG_PATH", "DEVELOPER_DIR"):
            self.assertNotEqual(plain, described(**{name: "other"}), name)


class MacSources(unittest.TestCase):
    def test_hold_all_that_a_build_file_names_for_a_mac_alone(self):
        """The real build files. A new one that the rule misses would be linted nowhere."""
        tree = repository()
        own = [path for path in tree.files if path.startswith("native/") and "/third_party/" not in path]
        for_mac, for_all, folders = set(), set(), set()
        for path, text in tree.texts([path for path in own if path.endswith(("CMakeLists.txt", ".cmake"))]).items():
            blocks = []
            for line in map(str.strip, text.splitlines()):
                asks = bool(re.match(r"(else)?if\s*\(.*\bAPPLE\b", line)) and "NOT APPLE" not in line
                if re.match(r"if\s*\(", line):
                    blocks.append(asks)
                elif line.startswith("else"):
                    blocks[-1] = asks
                elif line.startswith("endif"):
                    blocks.pop()
                (for_mac if any(blocks) else for_all).update(re.findall(r"[\w-]+\.(?:cpp|mm?|c)\b", line))
                if any(blocks) and (folder := re.match(r"add_subdirectory\((\w+)\)", line)):
                    folders.add(f"{path.rpartition('/')[0]}/{folder[1]}/")
        wanted = {path for path in own if path.rpartition("/")[2] in for_mac - for_all
                  or path.startswith(tuple(folders)) and path.endswith((".cpp", ".mm"))}
        self.assertGreater(len(folders), 0)
        self.assertGreater(len(for_mac - for_all), 10)
        self.assertEqual(wanted - mac_sources(SimpleNamespace(tree=tree)), set())


class Writers(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory(prefix="native-gate-")
        self.addCleanup(folder.cleanup)
        self.folder = Path(folder.name)

    def test_no_part_writes_what_another_one_uses(self):
        first = Part("first", "build", [], writes=["a/bin"])
        for other in ({"writes": ["a/bin/deep"]}, {"reads": ["a/bin"]}):
            with self.assertRaisesRegex(GateError, "could write a/bin.* while .* uses it"):
                check_writes([Part("second", "test", [], **other), first])
        check_writes([first, Part("middle", "test", [], needs=["first"]),
                      Part("second", "test", [], needs=["first", "middle"], writes=["a/bin"])])

    def test_one_run_works_in_a_worktree_until_its_last_part_has_ended(self):
        with run_lock(self.folder, "one"):
            with self.assertRaisesRegex(GateError, "Another run"), run_lock(self.folder, "two"):
                pass
            with self.assertRaisesRegex(GateError, "two has ended"), part_lock(self.folder, "two"):
                pass
            part = part_lock(self.folder, "one")
            part.__enter__()
        with self.assertRaisesRegex(GateError, "Another run"), run_lock(self.folder, "two"):
            pass
        part.__exit__(None, None, None)
        with run_lock(self.folder, "two"), self.assertRaisesRegex(GateError, "one has ended"), part_lock(self.folder, "one"):
            pass

    def test_every_run_with_test_suites_counts_as_a_full_suite(self):
        checks, suite = Part("checks", "lint", []), Part("gpu-1", "test", [])
        full = {"exclusive": "full-suite:APKiwiOrg/KhaozEngine", "heavyWork": True}
        for parts, group in (([checks, checks], {}), ([suite], full), ([checks, suite], full)):
            with mock.patch("subprocess.run") as run:
                Job(self.folder, "build-slot").run(parts, self.folder / "plan.json")
            self.assertEqual(run.call_args.args[0], ["build-slot", "job", "--file", str(self.folder / "job.json")])
            file = read_json(self.folder / "job.json")
            self.assertEqual((file.pop("name"), file.pop("failFast"), file.pop("parts").keys(), file),
                             ("native-gate", False, {part.name for part in parts}, group))

    def test_a_command_that_passed_leaves_nothing_running(self):
        with open(self.folder / "lock", "w", encoding="utf-8") as lock, Children(lock) as children:
            with children.run(["sh", "-c", "sleep 20 & exit 0"], stdout=subprocess.DEVNULL) as process:
                self.assertEqual(process.wait(), 0)
            self.assertFalse(group_exists(process.pid))

    def test_a_shader_cache_is_taken_once_and_comes_back_after_its_command_or_a_day(self):
        def take():
            with shader_cache(self.folder) as environment:
                return self.folder / environment["DIRHELPER_USER_DIR_SUFFIX"]

        with shader_cache(self.folder) as environment:
            first = self.folder / environment["DIRHELPER_USER_DIR_SUFFIX"]
            second = take()
            self.assertNotEqual(second, first)
        self.assertEqual(take(), first)
        with contextlib.suppress(KeyboardInterrupt), shader_cache(self.folder):
            raise KeyboardInterrupt
        self.assertEqual(take(), second)
        with mock.patch("time.time_ns", return_value=time.time_ns() + 25 * 60 * 60 * 10**9):
            self.assertEqual(take(), first)

    def test_a_killed_part_keeps_the_worktree_until_its_commands_are_gone(self):
        folder, name = self.folder, str(self.folder)
        # The command's own child outlives it, as a build does its driver.
        child = ("import pathlib, signal, time\n"
                 f"done = pathlib.Path({name!r}, 'done')\n"
                 "def end(*_):\n    time.sleep(0.5)\n    done.touch()\n    raise SystemExit\n"
                 f"signal.signal(signal.SIGINT, end)\npathlib.Path({name!r}, 'ready').touch()\ntime.sleep(20)")
        driver = f"import subprocess, sys, time\nsubprocess.Popen([sys.executable, '-c', {child!r}])\ntime.sleep(20)"
        with run_lock(folder, "one"):
            part = subprocess.Popen([sys.executable, "-B", "-c", (
                "import sys\nfrom pathlib import Path\nfrom native_gate.children import Children\n"
                "from native_gate.locks import part_lock\n"
                f"with part_lock(Path({name!r}), 'one') as lock, Children(lock) as children:\n"
                f"    with children.run([sys.executable, '-c', {driver!r}]) as process:\n        process.wait()")],
                cwd=ROOT / "scripts", stderr=subprocess.DEVNULL)
            deadline = time.monotonic() + 60
            while not (folder / "ready").exists() and time.monotonic() < deadline:
                time.sleep(0.02)
            part.kill()
            part.wait()
        with self.assertRaises(GateError), run_lock(folder, "two"):
            pass
        while time.monotonic() < deadline:
            with contextlib.suppress(GateError), run_lock(folder, "two"):
                break
            time.sleep(0.02)
        self.assertTrue((folder / "done").exists())


def load_tests(loader, tests, _):
    others = [group for group in tests if not any(isinstance(test, Trees) for test in group)]
    return unittest.TestSuite([SideBySide(loader.loadTestsFromTestCase(Trees)), *others])


if __name__ == "__main__":
    unittest.main()
