"""Hold the local lint to its precompiled header, and its findings to those without one."""

import contextlib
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

import lint_header
from lint_header import FEWEST, header_arguments
from test_tidy_rules import SOURCE

SCRIPTS = Path(__file__).resolve().parent
TIDY = shutil.which(os.environ.get("CLANG_TIDY", "clang-tidy"))
# The Python package of clang-tidy that Product CI installs has none.
CLANG_BESIDE = TIDY and Path(TIDY).resolve().with_name("clang").exists()
# Each header that this stand-in makes has other contents.
CLANG = """#!/bin/sh
while [ "$1" != -o ]; do shift; done
echo $$ > "$2"
"""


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
        path = self.folder / folder
        path.mkdir(exist_ok=True)
        entries = [{"directory": str(self.folder), "file": str(self.folder / name), "arguments": ["c++", *options, "-o", "x.o", "-c", str(self.folder / name)]}
                   for name, options in sources.items()]
        (path / "compile_commands.json").write_text(json.dumps(entries), encoding="utf-8")
        return path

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

    def lint(self, text, *options, folder="lint"):
        """Lint a source whose options are shared by enough others, in a folder that gets a header or not."""
        sdk = ["-isysroot", subprocess.check_output(["xcrun", "--show-sdk-path"], text=True).strip()] if sys.platform == "darwin" else []
        (self.folder / "0.cpp").write_text(text, encoding="utf-8")
        database = self.database({f"{number}.cpp": [*sdk, "-std=c++20"] for number in range(FEWEST)}, folder)
        result = subprocess.run([sys.executable, "-B", str(SCRIPTS / "tidy-source.py"), *options, "-p", str(database), str(self.folder / "0.cpp")],
                                capture_output=True, encoding="utf-8")
        return result.returncode, result.stdout

    @unittest.skipUnless(CLANG_BESIDE, "no clang beside clang-tidy")
    def test_the_header_changes_no_finding(self):
        plain = self.lint(SOURCE, folder="plain")
        self.assertIn("custom-noexcept-takes-memory", plain[1])
        self.assertEqual(plain, self.lint(SOURCE))

    @unittest.skipUnless(CLANG_BESIDE, "no clang beside clang-tidy")
    def test_a_name_that_only_the_header_declares_is_no_finding(self):
        # The header brings remove() of the C library.
        self.assertEqual((0, ""), self.lint("namespace\n{\nbool remove = false;\n}\nbool pending() { return remove; }\n"))

    @unittest.skipUnless(CLANG_BESIDE, "no clang beside clang-tidy")
    def test_the_header_hides_a_missing_include_and_a_final_gate_lints_without_it(self):
        # <deque> differs between the C++ libraries of LLVM and of the SDK, and a clash would bring the plain lint.
        missing = "#include <deque>\n\nstd::map<int, int> rows;\n"
        self.assertEqual((0, ""), self.lint(missing))
        code, output = self.lint(missing, "--without-header")
        self.assertNotEqual(0, code)
        self.assertIn("clang-diagnostic-error", output)


if __name__ == "__main__":
    unittest.main()
