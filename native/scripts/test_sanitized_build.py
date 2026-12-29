"""The sanitizer build reuses an object only while a fresh compile would give the same one."""

import os
from pathlib import Path
import subprocess
import tempfile
import unittest

SCRIPT = Path(__file__).with_name("build-sanitized.sh")
# Stands in for CMake, so the script's own environment reaches a real ccache and compiler.
CMAKE = """#!/bin/sh
[ "$1" = --build ] || exit 0
exec ccache "$CXX" -I"$TREE/near" -I"$TREE/far" -c "$TREE/unit.cpp" -o "$TREE/unit.o"
"""


class SanitizedBuildCache(unittest.TestCase):
    def test_a_new_header_in_front_of_the_cached_one_is_compiled(self):
        with tempfile.TemporaryDirectory() as temporary:
            tree = Path(temporary)
            for folder in ("near", "far", "tools"):
                (tree / folder).mkdir()
            cmake = tree / "tools/cmake"
            cmake.write_text(CMAKE, encoding="utf-8")
            cmake.chmod(0o755)
            (tree / "unit.cpp").write_text('#include "value.h"\nint value() { return VALUE; }\n', encoding="utf-8")
            (tree / "far/value.h").write_text("#define VALUE 1\n", encoding="utf-8")
            environment = {**os.environ, "PATH": f"{tree / 'tools'}{os.pathsep}{os.environ['PATH']}", "TREE": str(tree),
                           "CXX": os.environ.get("CXX", "clang++"), "CCACHE_DIR": str(tree / "cache"),
                           "SANITIZER_PRESET": "fixture", "DOMAINS": "fixture"}

            def build():
                subprocess.run(["bash", str(SCRIPT)], env=environment, check=True, capture_output=True)
                hits = subprocess.run(["ccache", "--print-stats"], env=environment, check=True, capture_output=True, text=True)
                counts = dict(line.split("\t") for line in hits.stdout.splitlines())
                return int(counts["cache_miss"]), (tree / "unit.o").read_bytes()

            misses, first = build()
            self.assertEqual(misses, 1)
            self.assertEqual(build(), (0, first))
            (tree / "near/value.h").write_text("#define VALUE 2\n", encoding="utf-8")
            misses, changed = build()
            self.assertEqual(misses, 1)
            self.assertNotEqual(changed, first)


if __name__ == "__main__":
    unittest.main()
