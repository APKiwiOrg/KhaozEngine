"""Hold the local lint to its precompiled header, and its findings to those without one."""

from concurrent.futures import ThreadPoolExecutor
import contextlib
from importlib import import_module
import io
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import unittest
from unittest import mock

import lint_header
from lint_header import FEWEST, header_arguments
from test_tidy_rules import ALONE, HEADER, SOURCE

SCRIPTS = Path(__file__).resolve().parent
tidy_source = import_module("tidy-source")
TIDY = shutil.which(os.environ.get("CLANG_TIDY", "clang-tidy"))
# The Python package of clang-tidy that Product CI installs has none.
CLANG_BESIDE = TIDY and Path(TIDY).resolve().with_name("clang").exists()
# Each header that this stand-in makes has other contents.
CLANG = """#!/bin/sh
while [ "$1" != -o ]; do shift; done
echo $$ > "$2"
"""


def write_database(folder, sources):
    folder.mkdir(exist_ok=True)
    entries = [{"directory": str(path.parent), "file": str(path), "arguments": ["c++", *options, "-o", "x.o", "-c", str(path)]}
               for path, options in sources.items()]
    (folder / "compile_commands.json").write_text(json.dumps(entries), encoding="utf-8")
    return folder


class LintHeader(unittest.TestCase):
    def setUp(self):
        self.folder = Path(self.enterContext(tempfile.TemporaryDirectory())).resolve()
        self.clang, self.tidy = self.folder / "bin/clang", self.folder / "bin/clang-tidy"
        self.clang.parent.mkdir()
        self.tidy.touch(mode=0o755)
        self.write_clang(CLANG)

    def write_clang(self, text):
        self.clang.write_text(text, encoding="utf-8")
        self.clang.chmod(0o755)

    def database(self, sources, folder="lint"):
        """Write the database for sources with their options, and return its folder."""
        return write_database(self.folder / folder, {self.folder / name: options for name, options in sources.items()})

    def header(self, database, name):
        """The header that the lint of this source gets."""
        arguments = header_arguments(["-p", str(database), str(self.folder / name)], str(self.tidy))
        return Path(arguments[1].removeprefix("--extra-arg=")) if arguments else None

    def test_sources_that_parse_the_standard_library_alike_share_a_header_and_a_small_group_has_none(self):
        alike = {f"{number}.cpp": ["-std=c++20", f"-I{number}", "-isystem", str(number)] for number in range(FEWEST - 1)}
        few = {f"few{number}.cpp": ["-std=c++20", "-frounding-math"] for number in range(FEWEST - 1)}
        database = self.database({**alike, "neutral.cpp": ["-std=c++20", "-ffp-contract=off"], **few})
        first = self.header(database, "0.cpp")
        contents = first.read_text(encoding="utf-8")
        self.assertEqual((first, contents), (self.header(database, "neutral.cpp"), first.read_text(encoding="utf-8")))
        self.assertIsNone(self.header(database, "few0.cpp"))

    def test_the_lint_of_product_ci_gets_no_header(self):
        database = self.database({f"{number}.cpp": [] for number in range(FEWEST)}, folder="linux-x64-asan")
        self.assertIsNone(self.header(database, "0.cpp"))

    def test_another_clang_gets_a_header_of_its_own_and_the_old_one_goes(self):
        database = self.database({f"{number}.cpp": [] for number in range(FEWEST)})
        old = self.header(database, "0.cpp")
        self.write_clang(CLANG + "# another\n")
        new = self.header(database, "0.cpp")
        self.assertEqual(([new], False), (list(database.glob("*.pch")), old == new))

    def test_a_header_file_with_another_time_or_text_is_parsed_again(self):
        text = self.folder / "standard.hpp"
        text.write_text("#include <map>\n", encoding="utf-8")
        database = self.database({f"{number}.cpp": [] for number in range(FEWEST)})
        with mock.patch.object(lint_header, "HEADER", text):
            old = self.header(database, "0.cpp")
            os.utime(text, (1, 1))
            touched = self.header(database, "0.cpp")
            text.write_text("#include <set>\n", encoding="utf-8")
            os.utime(text, (1, 1))
            self.assertEqual(3, len({old, touched, self.header(database, "0.cpp")}))

    def test_a_clang_that_fails_leaves_the_lint_without_a_header_and_says_so(self):
        database = self.database({f"{number}.cpp": [] for number in range(FEWEST)})
        self.write_clang("#!/bin/sh\necho broken >&2\nexit 1\n")
        with contextlib.redirect_stderr(io.StringIO()) as told:
            self.assertIsNone(self.header(database, "0.cpp"))
        self.assertIn("broken", told.getvalue())


@unittest.skipUnless(CLANG_BESIDE, "no clang beside clang-tidy")
class Findings(unittest.TestCase):
    """What the lint finds with a real header, which all the sources share."""

    SOURCES = {
        **ALONE,
        "bugprone-narrowing-conversions": "int whole(double value) { return value; }\n",
        "every rule": SOURCE,
        # The header brings remove() of the C library.
        "clash": "namespace\n{\nbool remove = false;\n}\nbool pending() { return remove; }\n",
        # <deque> differs between the C++ libraries of LLVM and of the SDK, and a clash would bring the plain lint.
        "missing include": "#include <deque>\n\nstd::map<int, int> rows;\n",
    }

    @classmethod
    def setUpClass(cls):
        cls.folder = Path(cls.enterClassContext(tempfile.TemporaryDirectory())).resolve()
        sdk = ["-isysroot", subprocess.check_output(["xcrun", "--show-sdk-path"], text=True).strip()] if sys.platform == "darwin" else []
        cls.paths = {name: cls.folder / f"{number}.cpp" for number, name in enumerate([*cls.SOURCES, *range(FEWEST)])}
        write_database(cls.folder / "lint", {path: [*sdk, "-std=c++20"] for path in cls.paths.values()})
        (cls.folder / "header.hpp").write_text(HEADER, encoding="utf-8")
        for name, text in cls.SOURCES.items():
            cls.paths[name].write_text(text, encoding="utf-8")
        cls.arguments = {name: ["-p", str(cls.folder / "lint"), str(cls.paths[name])] for name in cls.SOURCES}
        command = [TIDY, tidy_source.OWN_RULES, "-quiet", f"--config-file={tidy_source.CONFIGURATION}", *cls.arguments["every rule"]]
        with ThreadPoolExecutor(3) as pool:
            cls.results = dict(zip(cls.SOURCES, pool.map(cls.lint, cls.SOURCES)))
            cls.plain = pool.submit(cls.lint, "missing include", "--without-header").result()
            passes = ([*command, *header] for header in ([], header_arguments(cls.arguments["every rule"], TIDY)))
            cls.passes = [(code, text) for code, text, _ in pool.map(tidy_source.lint, passes)]

    @classmethod
    def lint(cls, name, *options):
        result = subprocess.run([sys.executable, "-B", str(SCRIPTS / "tidy-source.py"), *options, *cls.arguments[name]],
                                capture_output=True, encoding="utf-8")
        return result.returncode != 0, set(re.findall(r"\[([a-z][\w.-]+)[],]", result.stdout))

    def test_a_rule_finds_its_fault_with_the_header_too(self):
        # Nothing else in these sources is at fault, so a rule that is blind with the header would bring no plain lint.
        for rule in (*ALONE, "bugprone-narrowing-conversions"):
            with self.subTest(rule):
                self.assertEqual((True, {rule}), self.results[rule])

    def test_the_header_changes_no_finding(self):
        plain, with_header = self.passes
        self.assertIn(b"custom-noexcept-takes-memory", plain[1])
        self.assertEqual(plain, with_header)

    def test_a_name_that_only_the_header_declares_is_no_finding(self):
        self.assertEqual((False, set()), self.results["clash"])

    def test_the_header_hides_a_missing_include_and_a_final_gate_lints_without_it(self):
        self.assertEqual((False, set()), self.results["missing include"])
        self.assertEqual((True, {"clang-diagnostic-error"}), self.plain)


if __name__ == "__main__":
    unittest.main()
