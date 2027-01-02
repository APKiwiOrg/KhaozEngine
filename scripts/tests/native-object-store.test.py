"""Check how the native gate takes objects from the store of this host, and that a build never fails because of it."""

import contextlib
import fcntl
import json
import os
from pathlib import Path
import shlex
import shutil
import struct
import subprocess
import sys
import tempfile
import threading
from types import SimpleNamespace
import unittest
from unittest import mock

from native_gate_fixture import DEV_BUILD, RENDER_CPP, GateCase
from native_gate import object_store, object_store_check
from native_gate.children import Children, group_exists
from native_gate.gate import Gate
from native_gate.object_store import LAUNCHER, ObjectStore, StoreUnusable, empty_store
from native_gate.object_store_folder import FILL_RECORD, LAUNCHER_RECORD, emptied, filled, held, lock
from native_gate.tools import Tools

ROOT = Path(__file__).resolve().parents[2]
PATHS = ROOT / "native/scripts/check-worktree-paths.py"
TOOL = "#!/bin/sh\necho \"$0 $*\" >> {calls}\n{rest}\n"
# A daemon that listens, says which process it is and ends only when it is killed.
DAEMON = f"""#!{sys.executable}
import os, pathlib, signal, sys, time
signal.signal(signal.SIGINT, signal.SIG_IGN)
made = pathlib.Path(sys.argv[3] + ".new")
made.write_text(str(os.getpid()))
made.rename(sys.argv[3] + ".sock")
time.sleep(60)
"""


def script(path, text):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(text, encoding="utf-8")
    path.chmod(0o755)


def fake_toolchain(folder, version="one"):
    clang = folder / "toolchain/clang"
    if not clang.exists():
        script(clang, DAEMON)
    return {name: version for name in object_store.TOOLCHAIN} | {"toolchain": [["", str(clang)]]}


def fake_store(folder, version="one"):
    return ObjectStore(fake_toolchain(folder, version))


def started_children(test, folder):
    return test.enterContext(Children(test.enterContext(open(Path(folder, "part"), "w", encoding="utf-8"))))


class Launcher(unittest.TestCase):
    """The command that stands before each compile."""

    def setUp(self):
        self.folder = Path(self.enterContext(tempfile.TemporaryDirectory()))
        self.calls = self.folder / "calls"

    def compile(self, cache, compiler):
        script(self.folder / "tools/clang-cache", TOOL.format(calls=self.calls, rest=cache))
        script(self.folder / "c++", TOOL.format(calls=self.calls, rest=compiler))
        result = subprocess.run([LAUNCHER, "/store", self.folder / "tools", "/sdk", "/w/native/out/build/dev", "/w/native", self.folder / "c++",
                                 "-DNAME=two words", "-Xclang", "-include-pch", "-Xclang", "made.pch", "-Xclang", "-include", "-Xclang", "made.hxx",
                                 "-c", "unit.cpp"], capture_output=True, text=True)
        return result.returncode, result.stdout + result.stderr, self.calls.read_text().splitlines()

    def test_a_compile_takes_the_compiler_of_the_toolchain(self):
        code, said, calls = self.compile("echo cached", "exit 9")
        self.assertEqual((code, said, len(calls)), (0, "cached\n", 1))
        self.assertIn(f"{self.folder}/tools/clang++ -DNAME=two words", calls[0])

    def test_a_cache_that_fails_leaves_a_plain_compile_that_parses_the_header(self):
        code, said, calls = self.compile("echo 'fatal error: no daemon'; exit 1", "echo warned")
        self.assertEqual(code, 0)
        self.assertRegex(said, "(?s)warned.*compiled plain after: fatal error: no daemon")
        self.assertNotIn("made.pch", calls[1])
        self.assertIn("-DNAME=two words -Xclang -include -Xclang made.hxx -c unit.cpp", calls[1])
        self.assertIn("-ffile-prefix-map=/w/native=/^src", calls[1])

    def test_an_error_of_the_source_is_said_once_by_the_plain_compile(self):
        code, said, _ = self.compile("echo 'unit.cpp: error: wrong'; exit 1", "echo 'unit.cpp: error: wrong'; exit 1")
        self.assertEqual((code, said.count("error")), (1, 1))


class Room(unittest.TestCase):
    """What the store holds and who may empty it."""

    def setUp(self):
        self.folder = Path(self.enterContext(tempfile.TemporaryDirectory()))
        self.enterContext(mock.patch.dict(os.environ, {"XDG_CACHE_HOME": str(self.folder)}))
        self.check = self.enterContext(mock.patch.object(object_store_check, "check"))
        self.start = self.enterContext(mock.patch.object(object_store, "system_start", return_value="first"))
        self.free = self.enterContext(mock.patch("shutil.disk_usage", return_value=SimpleNamespace(free=object_store.ROOM)))
        self.children = started_children(self, self.folder)
        self.store = fake_store(self.folder)
        self.store.prepare(self.children, self.folder)
        self.object = self.store.objects / "object"
        script(self.object, "x" * 100_000)

    def left(self):
        self.store.prepare(self.children, self.folder)
        return self.object.exists()

    def test_it_is_emptied_when_it_is_full_or_the_disk_is(self):
        self.assertTrue(self.left())
        with mock.patch.object(object_store, "FULL", 1000):
            self.assertFalse(self.left())
        script(self.object, "x")
        self.free.return_value = SimpleNamespace(free=object_store.ROOM - 1)
        self.assertFalse(self.left())
        self.assertTrue(self.store.checked.exists(), "an emptied store belongs to the same toolchain")

    def test_objects_of_an_earlier_start_of_the_mac_go_even_if_a_build_has_to_end_first(self):
        self.assertTrue(self.left())
        asked = threading.Event()
        self.start.side_effect = lambda: asked.set() or "second"
        with self.store.session(self.children, self.folder):
            later = threading.Thread(target=self.store.prepare, args=(self.children, self.folder))
            later.start()
            asked.wait()
        later.join()
        self.assertFalse(self.object.exists())
        script(self.object, "x")
        self.assertTrue(self.left())

    def test_objects_that_cannot_be_removed_are_not_taken(self):
        self.start.return_value = "second"
        with mock.patch.object(object_store.shutil, "rmtree"):
            for _ in range(2):
                self.assertRaises(StoreUnusable, self.left)

    def test_a_check_that_failed_leaves_nothing_that_the_next_build_waits_for(self):
        self.check.side_effect = StoreUnusable("its check failed")
        later = fake_store(self.folder, "two")
        self.assertRaises(StoreUnusable, later.prepare, self.children, self.folder)
        self.assertFalse(later.objects.exists())

    def test_it_keeps_the_objects_of_one_toolchain(self):
        later = fake_store(self.folder, "two")
        self.assertNotEqual(later.key, self.store.key)
        later.prepare(self.children, self.folder)
        self.assertFalse(self.store.folder.exists())

    def test_nobody_empties_it_under_a_build(self):
        with mock.patch.object(object_store, "FULL", 0):
            with self.store.session(self.children, self.folder) as environment:
                self.assertTrue(Path(f"{environment[object_store.SOCKET]}.sock").exists())
                self.assertTrue(self.left())
                self.assertIsNone(empty_store())
            self.assertFalse(self.left())
        script(self.object, "x")
        self.assertGreater(empty_store(), 0)
        self.assertFalse(self.object.exists())

    def test_a_build_takes_no_daemon_that_still_lives(self):
        with self.store.session(self.children, self.folder) as old, self.store.session(self.children, self.folder) as new:
            self.assertTrue(Path(f"{new[object_store.SOCKET]}.sock").exists())
            self.assertNotEqual(old, new)

    def test_a_cache_folder_that_takes_no_file_leaves_a_plain_build(self):
        file = self.folder / "file"
        file.touch()
        with mock.patch.dict(os.environ, {"XDG_CACHE_HOME": str(file)}), self.assertRaises(StoreUnusable):
            fake_store(self.folder).prepare(self.children, self.folder)

    def test_a_daemon_ends_with_its_compiles_and_with_a_part_that_was_killed(self):
        own, left, ready = (self.folder / name for name in ("own", "left", "ready"))
        with object_store_check._daemon(self.store, self.children, own, self.store.objects):
            daemon = int(Path(f"{own}.sock").read_text())
            self.assertTrue(group_exists(daemon))
        self.assertFalse(group_exists(daemon))
        # A command that takes its time to end must not keep the daemon alive.
        slow = "import signal, time; signal.signal(signal.SIGINT, signal.SIG_IGN); time.sleep(9)"
        part = subprocess.Popen([sys.executable, "-B", "-c", f"""
import pathlib, sys, time
from native_gate.children import Children
from native_gate.object_store import ObjectStore
from native_gate.object_store_check import _daemon
store = ObjectStore({fake_toolchain(self.folder)!r})
with open({str(self.folder / "other")!r}, "w") as lock, Children(lock) as children:
    with _daemon(store, children, pathlib.Path({str(left)!r}), store.objects), children.run([sys.executable, "-c", {slow!r}]):
        pathlib.Path({str(ready)!r}).touch()
        time.sleep(60)
"""], cwd=ROOT / "scripts", stderr=subprocess.DEVNULL)
        self.addCleanup(part.wait)
        self.addCleanup(part.kill)
        self.wait(ready.exists)
        part.kill()
        self.wait(lambda: not group_exists(int(Path(f"{left}.sock").read_text())), 5)

    def wait(self, condition, seconds=60):
        deadline = object_store.time.monotonic() + seconds
        while not condition():
            self.assertLess(object_store.time.monotonic(), deadline)
            object_store.time.sleep(0.02)


class Builds(GateCase):
    def setUp(self):
        super().setUp()
        self.check = self.enterContext(mock.patch.object(object_store_check, "check"))
        self.enterContext(mock.patch.object(object_store, "system_start", return_value="first"))
        self.fixture.write("native/scripts/check-worktree-paths.py", "raise SystemExit(0)\n")
        # A receipt of another test would stand for the same tree.
        self.fixture.append(RENDER_CPP, f"int {self._testMethodName} = 1;\n")
        with mock.patch.dict(os.environ, {"XDG_CACHE_HOME": str(self.fixture.folder / ".cache")}):
            self.store = fake_store(self.fixture.folder)
        self.addCleanup(shutil.rmtree, self.store.root, ignore_errors=True)

        def choose(gate):
            return (self.store, "") if gate.options.object_store else (None, "--no-object-store asks for it")

        self.enterContext(mock.patch.object(ObjectStore, "choose", choose))

    def built(self, *arguments):
        """What the verdict says of the objects, and whether CMake was told of the store when it configured."""
        run = self.fixture.gate("--skip", "checks,lint,managed,gpu,guards,native-tests", *arguments)
        self.assertEqual(run.states("failed"), set(), run.output)
        configures = [call for call in self.fixture.called("cmake") if "--build" not in call]
        return run.steps["native build"]["data"]["objects"], [any("KHAOZ_OBJECT_STORE" in word for word in call) for call in configures]

    def test_the_verdict_names_the_store_and_the_switch_builds_plain(self):
        self.assertEqual(self.built(), ("0 of 0 compiles from the object store", [True]))
        self.assertEqual(self.built("--no-object-store"), ("built plain, because --no-object-store asks for it", [False]))

    def test_a_toolchain_that_fails_its_check_builds_plain_and_passes(self):
        self.check.side_effect = StoreUnusable("its check failed. The objects of two folders differ")
        self.assertEqual(self.built(), ("built plain, because its check failed. The objects of two folders differ", [False]))

    def test_the_verdict_says_that_a_store_without_room_could_not_be_emptied(self):
        with mock.patch.object(object_store, "FULL", -1), lock(self.store.root, fcntl.LOCK_SH):
            self.assertIn("too little room", self.built()[0])

    def test_a_program_that_names_a_checkout_fails_the_build(self):
        self.fixture.write("native/scripts/check-worktree-paths.py", "raise SystemExit(1)\n")
        self.assertEqual(self.fixture.gate("--skip", "checks,lint,managed,gpu,guards,native-tests").states("failed"), {"native build"})

    def test_a_build_folder_gets_its_headers_back_and_forgets_the_store_with_the_next_configure(self):
        self.built()
        folder = self.fixture.root / DEV_BUILD
        (folder / LAUNCHER_RECORD).write_text(f"launcher\n{self.store.objects}\n")
        self.assertTrue(emptied(folder))
        self.fixture.append(RENDER_CPP, "int again = 1;\n")
        self.assertEqual(self.built()[1], [])
        self.assertEqual((folder / FILL_RECORD).read_text(), filled(self.store.objects))
        self.built("--no-object-store")
        self.assertFalse((folder / LAUNCHER_RECORD).exists())


class Choice(unittest.TestCase):
    def test_only_the_local_dev_preset_of_a_mac_takes_the_store(self):
        folder = Path(self.enterContext(tempfile.TemporaryDirectory()))
        script(folder / "clang", "")
        script(folder / "clang-cache", "")
        toolchain = {name: "one" for name in object_store.TOOLCHAIN} | {"toolchain": [["", str(folder / "clang")]]}
        kinds = {"ci": False, "is_mac": True, "preset": "macos-arm64-dev", "object_store": True}
        with (mock.patch.dict(os.environ, {"PATH": os.environ["PATH"]}, clear=True),
              mock.patch.object(object_store, "apple_toolchain", return_value=toolchain) as apple):
            def chosen(**changed):
                kind = kinds | changed
                gate = SimpleNamespace(ci=kind["ci"], is_mac=kind["is_mac"], tools=None, options=SimpleNamespace(object_store=kind["object_store"]))
                gate.hides_includes = Gate.hides_includes.fget(SimpleNamespace(preset=kind["preset"]))
                store, why = ObjectStore.choose(gate)
                return bool(store), bool(why)

            self.assertEqual(chosen(), (True, False))
            for changed in ({"ci": True}, {"is_mac": False}, {"preset": "macos-arm64"}):
                self.assertEqual(chosen(**changed), (False, False), changed)
            self.assertEqual(chosen(object_store=False), (False, True))
            for name in ("CXX", object_store.SOCKET, "LLVM_CACHE_REMOTE_SERVICE_SOCKET_PATH"):
                with mock.patch.dict(os.environ, {name: "/opt/other"}):
                    self.assertEqual(chosen(), (False, True), name)
            (folder / "clang-cache").unlink()
            self.assertEqual(chosen(), (False, True), "an Xcode without the tool")
            apple.return_value = None
            self.assertEqual(chosen(), (False, True), "a compiler that is not Apple's")


def program(loaded, linked=b"none"):
    """A small Mach-O file: one section that a process loads and the data of the linker behind it."""
    def segment(name, size, *section):
        return struct.pack("<II16sQQQQiiII", 0x19, 72 + 80 * len(section), name, 0, 0, 0, size, 0, 0, len(section), 0) + b"".join(section)

    start = 32 + 72 + 80 + 72
    text = struct.pack("<16s16sQQIIIIIIII", b"__cstring", b"__TEXT", 0, len(loaded), start, 0, 0, 0, 0, 0, 0, 0)
    commands = segment(b"__TEXT", len(loaded), text) + segment(b"__LINKEDIT", len(linked))
    return struct.pack("<4sIIIIIII", b"\xcf\xfa\xed\xfe", 0, 0, 2, 2, len(commands), 0, 0) + commands + loaded + linked


class WorktreePaths(unittest.TestCase):
    def check(self, command="c++ -c one.cpp", **files):
        with tempfile.TemporaryDirectory() as folder:
            Path(folder, "compile_commands.json").write_text(json.dumps([{"command": command}]), encoding="utf-8")
            for name, content in files.items():
                file = Path(folder, name)
                file.write_bytes(content)
                file.chmod(0o755)
            result = subprocess.run([sys.executable, "-B", PATHS, "--build", folder], capture_output=True, text=True)
            return result.returncode, result.stdout + result.stderr

    def test_a_program_that_holds_the_path_of_a_checkout_is_refused(self):
        here = f"{ROOT}/KhaozEngine.Showcase/Player.glb".encode()
        clean = program(b"/^src/tests/one.cpp\0", linked=here)
        self.assertEqual(self.check(clean=clean, notes=b"no program " + here)[0], 0)
        code, said = self.check(clean=clean, wrong=program(b"before\0" + here + b"\0after"))
        self.assertEqual(code, 1)
        self.assertIn(f"wrong holds {here.decode()}.", said)
        self.assertNotIn("clean holds", said)

    def test_a_command_that_defines_the_path_of_the_checkout_is_refused(self):
        clean = program(b"/^src/tests/one.cpp\0")
        self.assertEqual(self.check(f"c++ -I{ROOT}/native/src -DNAME=one -c {ROOT}/native/one.cpp", clean=clean)[0], 0)
        for command in (f"c++ -DROOT={ROOT}/native", f'c++ -DROOT=\\"{ROOT}/native/..\\" -c', f'c++ "-DROOT=\\"{ROOT}/native\\""'):
            with self.subTest(command):
                code, said = self.check(command, clean=clean)
                self.assertEqual(code, 1, said)
                self.assertIn("-DROOT=", said)

    def test_a_folder_without_a_program_is_red(self):
        self.assertEqual(self.check(notes=b"no program")[0], 1)


@unittest.skipUnless(sys.platform == "darwin", "Only a Mac has Apple's cache")
class RealToolchain(unittest.TestCase):
    """The check that a new toolchain has to pass, and that it sees a cache that gives too much."""

    def setUp(self):
        gate = SimpleNamespace(ci=False, is_mac=True, hides_includes=True, options=SimpleNamespace(object_store=True), tools=Tools(ROOT))
        self.store, why = ObjectStore.choose(gate)
        if self.store is None:
            self.skipTest(why)
        self.folder = self.enterContext(tempfile.TemporaryDirectory(prefix="ke-gate-"))
        self.children = started_children(self, self.folder)

    def test_this_toolchain_passes(self):
        object_store_check.check(self.store, self.children, self.folder)

    def test_a_daemon_of_an_earlier_build_is_noticed(self):
        one = object_store_check._daemon
        living = []

        @contextlib.contextmanager
        def reused(store, children, socket, objects):
            if living and objects.name == "objects":
                yield living[0]
                return
            with one(store, children, socket, objects) as scan:
                if objects.name == "objects":
                    living.append(scan)
                yield scan

        with mock.patch.object(object_store_check, "_daemon", reused), self.assertRaises(StoreUnusable):
            object_store_check.check(self.store, self.children, self.folder)

    def test_an_emptied_store_gets_the_headers_of_a_build_back(self):
        objects = Path(self.folder, "key/objects")
        built = object_store_check._Folder(self.store, Path(os.path.realpath(self.folder), "checkout"))
        (built.build / LAUNCHER_RECORD).write_text("\n".join(built.launcher(objects)) + "\n")
        (built.build / "compile_commands.json").write_text(json.dumps([{
            "directory": str(built.build), "file": str(built.build / "cmake_pch.hxx.cxx"), "command": shlex.join(built.command(*built.header()))}]))
        first = built.compile(objects, {})
        header = built.build / "cmake_pch.hxx.pch"
        before = header.stat().st_mtime_ns
        for _ in range(2):
            self.assertTrue(emptied(built.build))
            subprocess.run([sys.executable, "-B", ROOT / "scripts/native_gate/object_store_folder.py", built.build], check=True, capture_output=True)
            self.assertFalse(emptied(built.build))
            shutil.rmtree(objects)
            objects.mkdir()
        with self.assertRaisesRegex(StoreUnusable, "compiled plain"):
            built.source(objects, {})
        with held(built.build):
            again = built.source(objects, {})
        self.assertEqual((again[0], again[1]), (object_store_check.MISS, first[1]))
        self.assertEqual(header.stat().st_mtime_ns, before, "the next build would compile every source again")

    def test_objects_that_name_their_folder_are_noticed(self):
        launcher = Path(self.folder, "launcher.sh")
        script(launcher, LAUNCHER.read_text().replace("LLVM_CACHE_PREFIX_MAPS=", "UNUSED="))
        with mock.patch.object(object_store_check, "LAUNCHER", launcher), self.assertRaisesRegex(StoreUnusable, "second folder"):
            object_store_check.check(self.store, self.children, self.folder)


if __name__ == "__main__":
    unittest.main()
