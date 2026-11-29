"""Exercise committed-input, build receipt and exact part assembly contracts."""

import hashlib
import json
from pathlib import Path
import runpy
import shutil
import subprocess
import tempfile
import unittest

from native_stage import LIBRARIES, source_identity
from qualified_build import verify_build
from test_native_pack import fixture

MERGE = runpy.run_path(str(Path(__file__).with_name("check-stage.py")))["merge"]


def git(root, *args):
    subprocess.run(["git", "-C", str(root), "-c", "user.name=Fixture", "-c", "user.email=fixture@example.test",
                    "-c", "core.hooksPath=/dev/null", "-c", "commit.gpgSign=false", *args],
                   stdout=subprocess.PIPE, stderr=subprocess.PIPE, check=True)


class StageQualificationTests(unittest.TestCase):
    def test_requires_clean_native_inputs_and_allows_managed_only_changes(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            native = root / "native"
            native.mkdir()
            implementation = native / "source.c"
            implementation.write_text("int value = 1;\n")
            git(root, "init", "-q")
            git(root, "add", "native/source.c")
            git(root, "commit", "-qm", "native inputs")
            original = source_identity(native)
            (root / "Adapter.cs").write_text("class Adapter {}\n")
            self.assertEqual(source_identity(native), original)
            git(root, "add", "Adapter.cs")
            git(root, "commit", "-qm", "managed-only change")
            same_inputs = source_identity(native)
            self.assertEqual(same_inputs["native_inputs"], original["native_inputs"])
            self.assertNotEqual(same_inputs["commit"], original["commit"])
            implementation.write_text("int value = 2;\n")
            with self.assertRaises(ValueError):
                source_identity(native)
            git(root, "add", "native/source.c")
            with self.assertRaises(ValueError):
                source_identity(native)
            git(root, "restore", "--source=HEAD", "--staged", "--worktree", "native/source.c")
            self.assertEqual(source_identity(native), same_inputs)
            (native / "untracked.h").touch()
            with self.assertRaises(ValueError):
                source_identity(native)

    def test_receipt_binds_the_database_and_the_built_library(self):
        with tempfile.TemporaryDirectory() as temp:
            build = Path(temp)
            rid = "linux-x64"
            source = {"commit": "a" * 40, "tree": "b" * 40, "native_inputs": "c" * 40}
            database = build / "compile_commands.json"
            library = build / LIBRARIES[rid]
            database.write_bytes(b"audited database")
            library.write_bytes(b"qualified library")
            receipt = {"rid": rid, "source": source, "domains": [],
                       "compile_database_sha256": hashlib.sha256(database.read_bytes()).hexdigest(),
                       "build_library_sha256": hashlib.sha256(library.read_bytes()).hexdigest()}
            (build / "qualified-build.json").write_text(json.dumps(receipt))
            self.assertEqual(verify_build(build, rid, [], source), receipt)
            for path in (database, library):
                with self.subTest(path=path):
                    original = path.read_bytes()
                    path.write_bytes(b"changed")
                    with self.assertRaises(ValueError):
                        verify_build(build, rid, [], source)
                    path.write_bytes(original)

    def test_assembles_four_parts_but_rejects_an_extra_part_before_copying(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            stage = root / "fixture"
            entries = fixture(stage)
            source = entries["linux-x64"]["source"]
            parts = root / "parts"
            for rid, entry in entries.items():
                part = parts / f"khaoz-native-stage-{rid}"
                for folder in ("lib", "symbols"):
                    shutil.copytree(stage / folder / rid, part / folder / rid)
                (part / "inventory.json").write_text(json.dumps({rid: entry}))
            assembled = root / "assembled"
            MERGE(parts, assembled, [], source)
            self.assertEqual(json.loads((assembled / "inventory.json").read_text()), entries)
            (parts / "khaoz-native-stage-linux-extra").mkdir()
            refused = root / "refused"
            with self.assertRaises(ValueError):
                MERGE(parts, refused, [], source)
            self.assertFalse(refused.exists())


if __name__ == "__main__":
    unittest.main()
