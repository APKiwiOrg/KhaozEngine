"""A build reuses an object only while a fresh compile would give the same one."""

from contextlib import redirect_stdout
from importlib import import_module
import io
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest
from unittest import mock

from native_build_recipe import read_recipe
from native_source import NATIVE

SCRIPT = Path(__file__).with_name("build-sanitized.sh")
PLANTED = import_module("check-msvc-object-cache")
STORES = import_module("compare-object-stores")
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

    def test_everything_an_msvc_object_records_is_part_of_the_cache_key(self):
        ccache = recipe_ccache(self)
        with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as temp:
            root = Path(temp).resolve()
            tools = root / "tools"
            tools.mkdir()
            if not shutil.which("cl.exe"):
                clang = next(filter(None, map(shutil.which, ("clang", "clang-18"))), None)
                if not clang:
                    without_ccache(self, "Neither cl nor clang is on PATH")
                # ccache knows MSVC by this name.
                script(tools / "cl", f'exec "{clang}" --driver-mode=cl --target=x86_64-pc-windows-msvc "$@"')
                (tools / "cl.exe").symlink_to("cl")
            with mock.patch.dict(os.environ, PATH=f"{tools}{os.pathsep}{os.environ['PATH']}"):
                rows, findings = PLANTED.check_cache(root, ccache), PLANTED.check_comparison(root, ccache)
            for item in (*rows, *findings):
                with self.subTest(item[0]):
                    self.assertTrue(item.passed, item)
            # Without the additions of the build each planted change gets the old object, so the check can fail.
            self.assertEqual(["hit with the right object", *["wrong hit"] * (len(rows) - 1)], [row.plain for row in rows])


def script(path, text):
    path.write_text(f"#!/bin/sh\n{text}\n")
    path.chmod(0o755)
    return path


def windows_object(name, *, time=1, code=b"code", big=False):
    header = (b"\0\0\xff\xff\2\0\x64\x86%s\xc7\xa1\xba\xd1\xee\xba\xa9\x4b\xaf\x20\xfa\xf6\x6a\xa4\xdc\xb8" if big
              else b"\x64\x86\1\0%s") % time.to_bytes(4, "little")
    return header + b"\x01\x11\0\0\0\0" + name.encode() + b"\0" + code


@unittest.skipIf(os.name == "nt", "The stand-in tools are POSIX scripts")
class WindowsObjectStores(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name).resolve()

    def compare(self, build, worlddata, stored=None):
        """Each store maps a key to an object. This ccache unpacks an object that is kept as it is."""
        ccache = script(self.root / "ccache", 'cp "$2" ccache-result.o; ! grep -q broken "$2"')
        folders = []
        for name, store in (("build", build), ("worlddata", worlddata), ("stored", stored)):
            folder = self.root / name
            shutil.rmtree(folder, ignore_errors=True)
            folders.append(None if store is None else folder)
            # The depth of ccache's folders grows with the store, and both depths spell one key.
            depth = 2 if name == "stored" else 1
            for key, contents in (store or {}).items():
                key = key * 40
                entry = folder.joinpath(*key[:depth], key[depth:])
                entry.parent.mkdir(parents=True, exist_ok=True)
                entry.write_bytes(contents)
        return STORES.compare(ccache, *folders)

    def test_only_the_time_of_the_compile_may_differ(self):
        for big in (False, True):
            with self.subTest(big=big):
                one, later = (windows_object("D:\\a.cpp.obj", time=time, big=big) for time in (1, 0x7fffffff))
                self.assertEqual([], self.compare({"a": one}, {"a": later}, {"a": later}).differences)
                stamp = one.index(b"\1\0\0\0", 2)
                for place in {*range(len(one))} - {*range(stamp, stamp + 4)}:
                    changed = bytearray(one)
                    changed[place] ^= 1
                    try:
                        self.assertNotEqual(STORES.without_time_stamp(one), STORES.without_time_stamp(bytes(changed)), place)
                    except ValueError:
                        continue

    def test_each_pair_of_stores_is_counted_and_a_difference_names_its_object(self):
        same, old, new = windows_object("D:\\same.obj"), windows_object("D:\\x\\a.obj", code=b"1"), windows_object("D:\\x\\a.obj")
        # The last count is of the keys that are new beside the stored copy. None of them may pass for an equal one.
        for stores, counts in ((({"a": new}, {"a": old}), (0, 0, 1, 1, 1)),
                               (({"a": new, "b": same, "c": same}, {"b": same}, {"a": old, "c": same}), (2, 1, 1, 0, 1)),
                               (({"b": same, "e": same}, {"a": new, "b": same}, {"a": old, "d": same}), (1, 1, 1, 0, 2))):
            with self.subTest(counts):
                self.assertEqual((*counts, ["D:/x/a.obj"], False), self.compare(*stores))

    def test_a_stored_copy_without_a_common_key_is_said_and_passes(self):
        same = windows_object("D:\\same.obj")
        found = self.compare({"a": same}, {"a": same}, {"b": same})
        self.assertEqual((0, 0, 1, 0, 1, [], True), found)
        self.assertNotEqual(STORES.report(found._replace(stored_is_foreign=False)), STORES.report(found), "the summary has no warning")

    def test_what_cannot_be_compared_is_a_failure(self):
        same = windows_object("D:\\same.obj")
        for reason, stores in (("no common key", ({"a": same}, {"b": same}, {"c": same})),
                               ("an empty job", ({}, {"b": same}, {"b": same})),
                               ("an empty stored copy", ({"a": same}, {"a": same}, {})),
                               ("an entry that ccache cannot unpack", ({"a": same}, {"a": same + b"broken"})),
                               ("an object of another compiler", ({"a": b"\x7fELF"}, {"a": b"\x7fELF"}))):
            with self.subTest(reason), self.assertRaises(ValueError):
                self.compare(*stores)

    def test_a_doubt_about_the_windows_tools_is_a_reason_and_no_digest(self):
        version = read_recipe()["shipping"]["win-x64"]["build_tools"]["ccache"]["version"]
        tools = self.root / "tools"
        tools.mkdir()
        script(tools / "cl.exe", "exit 1")
        good = script(self.root / "good", f"echo ccache version {version}")
        other = script(self.root / "other", "echo ccache version 4.1")
        elsewhere, spaced = self.root / "checkout/native", self.root / "with space/native"
        for part in ("scripts", "ci"):
            shutil.copytree(NATIVE / part, elsewhere / part, ignore=shutil.ignore_patterns("__pycache__"))

        def answer(ccache=good, path=f"{tools}{os.pathsep}{os.environ['PATH']}", native=NATIVE, **variables):
            return subprocess.run([sys.executable, "-B", native / "scripts/msvc-tools-digest.py", "--ccache", ccache],
                                  env={**os.environ, "PATH": path, **variables}, capture_output=True, text=True)

        first = answer()
        self.assertRegex(first.stdout, r"\A[0-9a-f]{64}\n\Z", first.stderr)
        digests = [first, answer(INCLUDE="C:\\another SDK"), answer(native=elsewhere)]
        self.assertEqual(3, len({digest.stdout for digest in digests}), "an include folder or the folder of the checkout is missing")
        elsewhere.parent.rename(spaced.parent)
        for reason, refused in (("no cl", answer(path=os.environ["PATH"])), ("no ccache", answer("")),
                                ("a ccache that does not start", answer(self.root / "absent")),
                                ("another ccache", answer(other)), ("a path with a space", answer(native=spaced))):
            with self.subTest(reason):
                self.assertEqual((True, ""), (refused.returncode != 0, refused.stdout))
                self.assertEqual(1, len(refused.stderr.splitlines()), refused.stderr)

    def test_the_record_of_a_fill_tells_a_doubt_from_a_case_that_failed(self):
        version = read_recipe()["shipping"]["win-x64"]["build_tools"]["ccache"]["version"]
        tools, record = self.root / "tools", self.root / "record.json"
        tools.mkdir()
        script(tools / "cl.exe", "exit 1")
        script(self.root / "good", f"echo ccache version {version}")
        for case, ccache, failed, code, expected in (
                ("nothing failed", "good", [], 0, (True, [], False)),
                ("a planted case failed", "good", ["A case"], 1, (True, ["A case"], False)),
                # The real cases need a compiler, and this one fails.
                ("the cases could not run", "good", None, 1, (True, [], True)),
                ("no ccache", "absent", [], 1, (False, [], False))):
            with (self.subTest(case), mock.patch.dict(os.environ, PATH=f"{tools}{os.pathsep}{os.environ['PATH']}"),
                  mock.patch.object(sys, "argv", ["check", "--ccache", str(self.root / ccache), "--record", str(record)]),
                  mock.patch.object(PLANTED, "plant", PLANTED.plant if failed is None else lambda _: failed),
                  redirect_stdout(io.StringIO())):
                self.assertEqual(code, PLANTED.main())
                written = json.loads(record.read_text())
                self.assertEqual(expected, (bool(written["tools"]), written["failed"], bool(written["error"])))


if __name__ == "__main__":
    unittest.main()
