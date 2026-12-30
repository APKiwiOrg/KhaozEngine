#!/usr/bin/env python3
"""The object cache that the worktrees of one computer share: its rules, what enters its key and where it works."""

import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
from types import SimpleNamespace
import unittest
from unittest import mock

from native_gate_fixture import ROOT, GateCase

from native_gate.local_objects import HOOK, LocalObjects

LAUNCHER = ROOT / "scripts/native_gate/local_object_cache.sh"
INPUTS = ROOT / "scripts/native_gate/local_object_inputs.py"
APPLE = sys.platform == "darwin"
# The module shares only what Apple's own compiler builds, and the preprocessor evidence is the same for any compiler.
COMPILER = "/usr/bin/c++" if APPLE else shutil.which("c++")
CLANG = "/usr/bin/clang++" if APPLE else shutil.which("clang++")
# Records what it was given. It stands for ccache and reports a hit when the test asks for one.
CACHE = f"""#!{sys.executable}
import json, os, sys
kept = {{name: value for name, value in os.environ.items() if name.startswith("CCACHE_")}}
open(os.environ["CALLS"], "a").write(json.dumps(["ccache", sys.argv[1:], kept]) + "\\n")
if "CCACHE_STATSLOG" in os.environ:
    counter = "preprocessed_cache_hit" if os.environ.get("HIT") else "cache_miss"
    open(os.environ["CCACHE_STATSLOG"], "a").write("# source\\n" + counter + "\\n")
os.execvp(sys.argv[1], sys.argv[1:])
"""
PLAIN = f"""#!{sys.executable}
import json, os, sys
open(os.environ["CALLS"], "a").write(json.dumps(["compiler", sys.argv[1:], {{}}]) + "\\n")
"""
XCRUN = """#!/bin/sh
[ -z "$NO_XCRUN" ] || exit 1
case "$*" in *--find*) echo /toolchain/clang ;; *) echo /toolchain/sdk ;; esac
"""


def program(path, text):
    path.write_text(text, encoding="utf-8")
    path.chmod(0o755)
    return path


class Folder(unittest.TestCase):
    def setUp(self):
        self.folder = Path(self.enterContext(tempfile.TemporaryDirectory(prefix="local-objects-"))).resolve()
        self.tools = self.folder / "tools"
        self.tools.mkdir()
        self.calls = self.folder / "calls"
        self.ccache = program(self.tools / "ccache", CACHE)

    def worktree(self, name):
        root = self.folder / name
        build = root / "native/out/build/preset"
        build.mkdir(parents=True)
        return root, build


class Launcher(Folder):
    def setUp(self):
        super().setUp()
        self.compiler = program(self.tools / "c++", PLAIN)
        program(self.tools / "xcrun", XCRUN)
        self.root, self.build = self.worktree("worktree")

    def compile(self, source="../../../src/a.cpp", ccache=None, extra=(), **environment):
        self.calls.write_text("")
        (self.build / "a.o.ccache-log").write_text("preprocessed_cache_hit\n")
        env = {"PATH": f"{self.tools}:/usr/bin:/bin", "HOME": str(self.folder / "home"), "CALLS": str(self.calls), **environment}
        subprocess.run(["/bin/bash", str(LAUNCHER), str(ccache or self.ccache), str(self.root), str(self.build),
                        str(self.compiler), "-g", *extra, "-o", "a.o", "-c", source], cwd=self.build, env=env, check=True)
        return [json.loads(line) for line in self.calls.read_text().splitlines()]

    def test_a_cached_compile_runs_under_these_rules_whatever_the_caller_set(self):
        foreign = {"CCACHE_DIRECT": "1", "CCACHE_SLOPPINESS": "time_macros", "CCACHE_RECACHE": "1",
                   "CCACHE_DIR": "/elsewhere", "CCACHE_REMOTE_STORAGE": "http://elsewhere"}
        (_, _, settings), _ = self.compile(XDG_CACHE_HOME=str(self.folder / "cache"), **foreign)
        self.assertEqual(settings, {
            "CCACHE_CONFIGPATH": os.devnull, "CCACHE_DIR": str(self.folder / "cache/khaozengine/objects"),
            "CCACHE_MAXSIZE": "10G", "CCACHE_NODIRECT": "1", "CCACHE_COMPILERCHECK": "content",
            "CCACHE_EXTRAFILES": "/toolchain/clang:/toolchain/sdk/SDKSettings.json",
            "CCACHE_STATSLOG": str(self.build / "a.o.ccache-log"), "CCACHE_PREFIX_CPP": INPUTS.name})
        (_, _, settings), _ = self.compile()
        self.assertEqual(settings["CCACHE_DIR"], str(self.folder / "home/.cache/khaozengine/objects"))

    def test_without_the_cache_the_compiler_gets_the_same_arguments_and_leaves_no_hit_behind(self):
        arguments = self.compile()[1][1]
        blocked = self.folder / "blocked"
        blocked.write_text("")
        for case, options in (("switched off", {"KHAOZ_OBJECT_CACHE": "off"}), ("not installed", {"ccache": self.folder / "gone"}),
                              ("unusable store", {"XDG_CACHE_HOME": str(blocked)}), ("no toolchain", {"NO_XCRUN": "1"})):
            with self.subTest(case):
                self.assertEqual(self.compile(**options), [["compiler", arguments, {}]])
                self.assertFalse((self.build / "a.o.ccache-log").exists())

    def test_a_compile_that_uses_a_precompiled_header_is_never_cached(self):
        for option in ("-include-pch", "-emit-pch"):
            with self.subTest(option):
                self.assertEqual([call[0] for call in self.compile(extra=["-Xclang", option])], ["compiler"])

    def test_assembly_is_left_as_it_is(self):
        self.assertEqual(self.compile(source="a.s"), [["compiler", ["-g", "-o", "a.o", "-c", "a.s"], {}]])


@unittest.skipUnless(CLANG, "the evidence is what Clang's -frewrite-includes gives")
class Evidence(Folder):
    def evidence(self, name="one", header="#define ONE 1\n", optional=False, output=None, extra=(), check=True, **environment):
        root, build = self.folder / name, self.folder / name / "native/out/build/preset"
        build.mkdir(parents=True, exist_ok=True)
        (root / "native/a.hpp").write_text(header)
        (root / "native/optional.hpp").unlink(missing_ok=True)
        if optional:
            (root / "native/optional.hpp").write_text("")
        (root / "native/a.cpp").write_text('#include "a.hpp"\n#if __has_include("optional.hpp")\nint optional;\n#endif\n'
                                           'const char* g() { return ""; }\n')
        arguments = [CLANG, "-I../../..", f"-ffile-prefix-map={root}/native/=native/", *extra, "-E",
                     *(["-o", output] if output else []), "../../../a.cpp"]
        env = {"PATH": os.environ["PATH"], "KHAOZ_OBJECT_ROOT": str(root), **environment}
        result = subprocess.run([sys.executable, "-B", str(INPUTS), *arguments], cwd=build, env=env, capture_output=True)
        if not check:
            return result.returncode
        self.assertEqual(result.returncode, 0, result.stderr.decode())
        return (build / output).read_bytes() if output else result.stdout

    def test_a_change_the_command_does_not_show_changes_the_evidence(self):
        before = self.evidence()
        self.assertEqual(self.evidence(UNRELATED="1"), before)
        # A comment and a macro nothing expands leave the preprocessed code as it was, and can move debug information.
        for case, change in (("comment", {"header": "#define ONE 1 // why\n"}), ("unused macro", {"header": "#define ONE 2\n"}),
                             ("header that only has_include asks about", {"optional": True}), ("define", {"extra": ["-DTWO=2"]}),
                             *((name, {name: "1"}) for name in ("CCC_KHAOZ_TEST", "CLANG_KHAOZ_TEST", "SOURCE_DATE_EPOCH",
                                                                "ZERO_AR_DATE"))):
            with self.subTest(case):
                self.assertNotEqual(self.evidence(**change), before)

    def test_worktrees_share_evidence_until_a_path_of_one_enters_the_compile(self):
        names = ("one", "another one")
        self.assertEqual(*(self.evidence(name) for name in names))
        self.assertNotEqual(*(self.evidence(name, extra=[f'-DWHERE="{self.folder / name}"']) for name in names))
        # Its dependency file names the worktree as well, so this object must stay where it was made.
        for name in names:
            (self.folder / name / "native/full.hpp").write_text("")
        self.assertNotEqual(*(self.evidence(name, header=f'#include "{self.folder / name}/native/full.hpp"\n') for name in names))

    def test_the_time_of_a_file_is_never_cached(self):
        self.assertNotEqual(self.evidence(header="const char* when = __TIMESTAMP__;\n", check=False), 0)

    def test_an_older_ccache_that_names_an_output_file_gets_the_evidence_there(self):
        self.assertEqual(self.evidence(output="pp.ii"), self.evidence())


@unittest.skipUnless(CLANG, "the path flags are Clang's")
class SharedObjects(Folder):
    def test_the_same_source_gives_the_same_object_in_every_worktree_with_the_cache_and_without(self):
        objects = []
        for name, ccache in (("one", self.ccache), ("a longer name", self.folder / "no ccache")):
            root, build = self.worktree(name)
            for folder in ("native/include", "native/src", "native/vendor/Build", "native/vendor/Lib"):
                (root / folder).mkdir(parents=True)
            (build / "gen").mkdir()
            # A generated header may name what it includes by its full path.
            (root / "native/include/full.hpp").write_text("inline int full(int x) { return x * 2; }\n")
            (build / "gen/g.h").write_text(f'#include "{root}/native/include/full.hpp"\n#define GENERATED full(1)\n')
            (root / "native/vendor/Lib/lib.hpp").write_text("inline int lib(int x) { return x + 1; }\n")
            (root / "native/include/a.hpp").write_text("inline const char* where() { return __FILE__; }\n")
            (root / "native/src/a.cpp").write_text(
                '#include "a.hpp"\n#include "g.h"\n#include "Lib/lib.hpp"\nint f() { return lib(where()[0]) + GENERATED; }\n'
                'const char* built() { return __DATE__; }\n')
            # As CMake writes them: from the root of the disk, one folder reached through "..".
            paths = [f"-I{root}/native/include", f"-I{build}/gen", f"-idirafter{root}/native/vendor/Build/.."]
            env = {**os.environ, "CALLS": str(self.calls), "HOME": str(self.folder), "XDG_CACHE_HOME": str(self.folder / "cache")}
            env.pop("SOURCE_DATE_EPOCH", None)
            subprocess.run(["/bin/bash", str(LAUNCHER), str(ccache), str(root), str(build), CLANG, "-g", "-std=c++17", *paths,
                            "-MD", "-MT", "a.o", "-MF", "a.o.d", "-o", "a.o", "-c", f"{root}/native/src/a.cpp"],
                           cwd=build, env=env, check=True)
            objects.append((build / "a.o").read_bytes())
            # A cached dependency file is handed to other worktrees with its object. Only what a file includes by its
            # full path stays full, and such a compile is never handed on.
            listed = (build / "a.o.d").read_text().replace("\\ ", "\0").split()
            self.assertEqual([word.replace("\0", " ") for word in listed if str(self.folder) in word],
                             [f"{root}/native/include/full.hpp"])
        self.assertEqual(*objects)
        self.assertNotIn(str(self.folder).encode(), objects[0])
        # A recorded source path resolves from the root of the repository, so no build folder may stand before it.
        self.assertNotIn(b"native/out/build", objects[0])
        # A date would differ between a cached object and the same one compiled on another day.
        self.assertIn(b"Jan  1 1970", objects[0])


@unittest.skipUnless(COMPILER and shutil.which("cmake") and shutil.which("ninja"), "needs CMake and a C++ compiler")
class Configure(Folder):
    def configure(self, *options, name="build", build="native/out/build/preset"):
        root = self.folder / name
        (root / "native").mkdir(parents=True)
        (root / "native/a.cpp").write_text("int f() { return 1; }\n")
        (root / "native/CMakeLists.txt").write_text(
            "cmake_minimum_required(VERSION 3.28)\nproject(khaoz_native CXX)\nadd_library(a STATIC a.cpp)\n")
        env = {**os.environ, "PATH": f"{self.tools}:{os.environ['PATH']}", "CALLS": str(self.calls), "HIT": "1",
               "XDG_CACHE_HOME": str(self.folder / "cache")}
        for command in (["cmake", "-G", "Ninja", "-S", str(root / "native"), "-B", str(root / build),
                         f"-DCMAKE_PROJECT_khaoz_native_INCLUDE={ROOT / HOOK}", "-DCMAKE_EXPORT_COMPILE_COMMANDS=ON",
                         f"-DCMAKE_CXX_COMPILER={COMPILER}", *options],
                        ["ninja", "-C", str(root / build)]):
            result = subprocess.run(command, env=env, capture_output=True, text=True)
            self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        return root / build

    def report(self, build):
        gate = SimpleNamespace(is_mac=True, ci=False, preset="macos-arm64", root=ROOT)
        with mock.patch("native_gate.local_objects.shutil.which", return_value=str(self.ccache)):
            return LocalObjects(gate).report(build)

    def test_a_build_that_may_share_gets_the_launcher_and_counts_what_it_took_over(self):
        build = self.configure()
        expected = {"cache": "on", "taken over": 1, "of": 1} if APPLE else {"cache": "not-apple-clang"}
        self.assertEqual(self.report(build), expected)
        # The flag audits and lint read this file, so neither the launcher nor its flags may enter it.
        self.assertNotIn("ccache", (build / "compile_commands.json").read_text())
        self.assertNotIn("prefix-map", (build / "compile_commands.json").read_text())

    def test_a_build_that_may_not_share_says_why_and_compiles_as_before(self):
        absent = [f"-DCMAKE_FIND_USE_{kind}=OFF" for kind in ("CMAKE_PATH", "CMAKE_ENVIRONMENT_PATH", "CMAKE_SYSTEM_PATH",
                                                              "SYSTEM_ENVIRONMENT_PATH", "PACKAGE_ROOT_PATH")]
        cases = (("precompiled-headers", ["-DKHAOZ_NATIVE_PRECOMPILED_HEADERS=ON"], {}),
                 ("other-launcher", ["-DCMAKE_CXX_COMPILER_LAUNCHER=/usr/bin/env"], {}),
                 ("build-folder", [], {"build": "elsewhere"}),
                 ("no-ccache", [*absent, f"-DCMAKE_MAKE_PROGRAM={shutil.which('ninja')}"], {}))
        for number, (reason, options, where) in enumerate(cases):
            with self.subTest(reason):
                self.calls.write_text("")
                build = self.configure(*options, name=str(number), **where)
                # Off a Mac the compiler rules the cache out before any of these.
                self.assertEqual(self.report(build), {"cache": reason if APPLE else "not-apple-clang"})
                self.assertEqual(self.calls.read_text(), "")


class Report(Folder):
    def objects(self, ccache, **options):
        gate = SimpleNamespace(**{"is_mac": True, "ci": False, "preset": "macos-arm64", "root": self.folder, **options})
        with mock.patch("native_gate.local_objects.shutil.which", return_value=ccache):
            return LocalObjects(gate)

    def test_the_gate_asks_for_the_cache_only_where_it_can_work(self):
        self.assertEqual(self.objects("/bin/ccache").configure_options(),
                         [f"-DCMAKE_PROJECT_khaoz_native_INCLUDE={self.folder / HOOK}"])
        for case, ccache, options in (("CI", "/bin/ccache", {"ci": True}), ("Linux", "/bin/ccache", {"is_mac": False}),
                                      ("dev preset", "/bin/ccache", {"preset": "macos-arm64-dev"}), ("no ccache", None, {})):
            with self.subTest(case):
                objects = self.objects(ccache, **options)
                self.assertEqual((objects.configure_options(), objects.configure_inputs()), ([], []))

    def test_only_objects_taken_over_are_counted(self):
        (self.folder / "CMakeCache.txt").write_text("KHAOZ_OBJECT_CACHE_STATE:INTERNAL=on\n")
        (self.folder / "compile_commands.json").write_text(json.dumps([{"output": name} for name in ("a.o", "b.o", "c.o")]))
        (self.folder / "a.o.ccache-log").write_text("# a.cpp\npreprocessed_cache_hit\n")
        (self.folder / "b.o.ccache-log").write_text("# b.cpp\ncache_miss\n")
        self.assertEqual(self.objects("/bin/ccache").report(self.folder), {"cache": "on", "taken over": 1, "of": 3})


class Gate(GateCase):
    def final_build(self, line, ccache):
        """Whether a final run configured for the cache, and what its receipt keeps about it."""
        self.fixture.append("native/src/render/render.cpp", line)
        self.fixture.commit("a native change")
        which = shutil.which
        with mock.patch.object(shutil, "which", lambda name, *rest: ccache if name == "ccache" else which(name, *rest)):
            run = self.fixture.gate("--final", "--skip", "native-tests,managed,gpu,lint,guards")
        hooked = any(word.endswith(HOOK) for call in self.fixture.called("cmake") for word in call)
        return hooked, run.steps["native build"]["data"]["objects"]

    def test_the_build_step_takes_up_ccache_once_it_is_installed(self):
        self.assertEqual(self.final_build("int one = 1;\n", None), (False, {"cache": "no-ccache"}))
        # The stand-in CMake runs no module, so the folder records no state.
        self.assertEqual(self.final_build("int two = 1;\n", str(self.ccache())), (True, {"cache": "not-configured"}))

    def ccache(self):
        return self.fixture.tools / "ccache"


if __name__ == "__main__":
    unittest.main()
