"""The sanitizer build reuses an object only while a fresh compile would give the same one."""

import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest

from native_build_recipe import read_recipe

SCRIPT = Path(__file__).with_name("build-sanitized.sh")
# Stands in for CMake, so the script's own environment reaches a real ccache and compiler.
CMAKE = """#!/bin/sh
[ "$1" = --build ] || exit 0
exec ccache "$CXX" $FLAGS -I"$TREE/near" -I"$TREE/far" -c "$TREE/unit.cpp" -o "$TREE/unit.o"
"""


def without_ccache(case, reason):
    """Lint has both ccaches, so only another host may leave a test out."""
    if os.environ.get("GITHUB_ACTIONS") == "true":
        case.fail(reason)
    case.skipTest(reason)


class SanitizedBuildCache(unittest.TestCase):
    def setUp(self):
        if shutil.which("ccache") is None:
            without_ccache(self, "ccache is not on PATH")
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.tree = Path(temporary.name)
        for folder in ("near", "far", "tools"):
            (self.tree / folder).mkdir()
        cmake = self.tree / "tools/cmake"
        cmake.write_text(CMAKE, encoding="utf-8")
        cmake.chmod(0o755)
        self.write("far/value.h", "#define VALUE 1\n")
        self.environment = {
            **os.environ, "PATH": f"{self.tree / 'tools'}{os.pathsep}{os.environ['PATH']}", "TREE": str(self.tree),
            "CXX": os.environ.get("CXX", "clang++"), "CCACHE_DIR": str(self.tree / "cache"), "FLAGS": "-std=c++20",
            "SANITIZER_PRESET": "fixture", "DOMAINS": "fixture"}

    def write(self, name, text):
        (self.tree / name).write_text(text, encoding="utf-8")

    def build(self):
        subprocess.run(["bash", str(SCRIPT)], env=self.environment, check=True, capture_output=True)
        stats = subprocess.run(["ccache", "--print-stats"], env=self.environment, check=True, capture_output=True, text=True)
        counts = dict(line.split("\t") for line in stats.stdout.splitlines())
        return int(counts["cache_miss"]), (self.tree / "unit.o").read_bytes()

    def assert_compiled_again_after(self, change):
        misses, first = self.build()
        self.assertEqual(misses, 1)
        self.assertEqual(self.build(), (0, first))
        change()
        misses, changed = self.build()
        self.assertEqual(misses, 1)
        self.assertNotEqual(changed, first)

    def test_a_new_header_in_front_of_the_cached_one(self):
        self.write("unit.cpp", '#include "value.h"\nint value() { return VALUE; }\n')
        self.assert_compiled_again_after(lambda: self.write("near/value.h", "#define VALUE 2\n"))

    def test_a_definition_on_the_command_line(self):
        self.write("unit.cpp", "int value() { return VALUE; }\n")
        self.environment["FLAGS"] = "-DVALUE=1"
        self.assert_compiled_again_after(lambda: self.environment.update(FLAGS="-DVALUE=2"))

    def test_a_source_that_expands_to_the_same_text(self):
        source = "#define ZERO 0\nconstexpr auto column = {} + __builtin_COLUMN();\nint value() {{ return column; }}\n"
        self.write("unit.cpp", source.format("ZERO"))
        self.assert_compiled_again_after(lambda: self.write("unit.cpp", source.format("0")))

    def test_a_line_that_ccache_takes_for_a_mark_of_distcc(self):
        source = 'constexpr char cells[] = R"(\n___________{}____\n)";\nint value() {{ return cells[12] == \'X\'; }}\n'
        self.write("unit.cpp", source.format("X"))
        self.assert_compiled_again_after(lambda: self.write("unit.cpp", source.format("_")))


def recipe_ccache(case):
    """The recipe's ccache, which lint installs and names. It is not on PATH, where the image keeps its own."""
    ccache = os.environ.get("KHAOZ_NATIVE_TEST_CCACHE")
    if not ccache:
        without_ccache(case, "KHAOZ_NATIVE_TEST_CCACHE does not name the recipe's ccache")
    version = read_recipe()["shipping"]["linux-x64"]["build_tools"]["ccache"]["version"]
    found = subprocess.check_output([ccache, "--version"], text=True).splitlines()[0]
    case.assertEqual(f"ccache version {version}", found)
    return ccache


class ShippingBuildCache(unittest.TestCase):
    def test_header_bytes_and_include_order_are_part_of_the_cache_key(self):
        ccache = recipe_ccache(self)
        with tempfile.TemporaryDirectory() as temp:
            tree = Path(temp)
            for folder in ("near", "far"):
                (tree / folder).mkdir()
            source = tree / "unit.cpp"
            source.write_text('#include <value.h>\nint value() { return VALUE; }\n')
            header = tree / "far/value.h"
            header.write_text("#define VALUE 1\n")
            command = ["c++", "-I", str(tree / "near"), "-isystem", str(tree / "far"),
                       "-c", str(source), "-o", str(tree / "unit.o")]
            env = {key: value for key, value in os.environ.items() if not key.startswith("CCACHE_")}
            env.update(CCACHE_DIR=str(tree / "objects"), CCACHE_CONFIGPATH=os.devnull, CCACHE_NODIRECT="1",
                       CCACHE_PREFIX_CPP=str(SCRIPT.with_name("preprocess-gcc-for-cache.py")))
            def preprocess():
                return subprocess.check_output([*command[:-4], "-E", source])
            def hits():
                subprocess.run([ccache, *command], env=env, check=True, capture_output=True)
                counts = subprocess.check_output([ccache, "--print-stats"], env=env, text=True)
                return int(dict(line.split("\t") for line in counts.splitlines())["preprocessed_cache_hit"])

            self.assertEqual(hits(), 0)
            self.assertEqual(hits(), 1)
            expanded = preprocess()
            header.write_text("#define VALUE 1 /* changed system header bytes */\n")
            self.assertEqual(preprocess(), expanded)
            self.assertEqual(hits(), 1)
            self.assertEqual(hits(), 2)
            (tree / "near/value.h").write_text("#define VALUE 1\n")
            self.assertEqual(hits(), 2)


if __name__ == "__main__":
    unittest.main()
