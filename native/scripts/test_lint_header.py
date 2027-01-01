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

from lint_header import FEWEST, header_arguments
from test_tidy_rules import SOURCE

SCRIPTS = Path(__file__).resolve().parent
TIDY = shutil.which(os.environ.get("CLANG_TIDY", "clang-tidy"))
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

    def test_a_clang_that_fails_leaves_the_lint_without_a_header_and_says_so(self):
        database = self.database({f"{number}.cpp": [] for number in range(FEWEST)})
        self.write_clang("#!/bin/sh\necho broken >&2\nexit 1\n")
        with contextlib.redirect_stderr(io.StringIO()) as told:
            self.assertIsNone(self.header(database, "0.cpp"))
        self.assertIn("broken", told.getvalue())

    @unittest.skipUnless(TIDY and Path(TIDY).resolve().with_name("clang").exists(), "no clang beside clang-tidy")
    def test_the_header_changes_no_finding(self):
        sdk = ["-isysroot", subprocess.check_output(["xcrun", "--show-sdk-path"], text=True).strip()] if sys.platform == "darwin" else []
        (self.folder / "0.cpp").write_text(SOURCE, encoding="utf-8")
        results = []
        for folder in ("plain", "lint"):
            database = self.database({f"{number}.cpp": [*sdk, "-std=c++20"] for number in range(FEWEST)}, folder)
            result = subprocess.run([sys.executable, "-B", str(SCRIPTS / "tidy-source.py"), "-p", str(database), str(self.folder / "0.cpp")],
                                    capture_output=True, encoding="utf-8")
            results.append((result.returncode, result.stdout))
        self.assertTrue(list((self.folder / "lint").glob("*.pch")))
        self.assertIn("custom-noexcept-takes-memory", results[0][1])
        self.assertEqual(*results)


if __name__ == "__main__":
    unittest.main()
