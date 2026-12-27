#!/usr/bin/env python3
"""Exercise what the break runner refuses before it runs a test, and how it reads the end of a test run."""

import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

from native_break_csharp_sample import FIRST, SampleCase, row_fault
from native_break_fixture import ROOT

sys.path.insert(0, str(ROOT / "scripts"))
import native_break_csharp
from native_break_faults import Fault, Record


class NativeStage(unittest.TestCase):
    def test_a_refusal_keeps_the_full_msbuild_error_and_names_the_release_build(self):
        with tempfile.TemporaryDirectory() as scratch:
            root = Path(scratch)
            project = root / "Rows.Tests/Rows.Tests.csproj"
            project.parent.mkdir()
            problem = "Missing khaoz_native at " + "nested/" * 50 + "missing-library"
            project.write_text(f"""<Project>
  <Target Name="Build">
    <Error Text="{problem}" />
  </Target>
</Project>""")
            with patch.object(native_break_csharp, "ROOT", root), self.assertRaises(ValueError) as refusal:
                native_break_csharp.Graph("Rows.Tests", root)
            self.assertIn(problem, str(refusal.exception))
            self.assertIn("sh scripts/build-release-tests.sh Rows.Tests/Rows.Tests.csproj", str(refusal.exception))

    def test_only_changed_native_assets_count_as_work_left(self):
        with tempfile.TemporaryDirectory() as scratch:
            folder = Path(scratch)
            output = folder / "out"
            project = folder / "stage.proj"
            targets = ROOT / "KhaozEngine.TestSupport.Native/StageNativeTestAssets.targets"
            project.write_text(f"""<Project>
  <PropertyGroup>
    <TargetDir>{output}/</TargetDir>
    <RuntimeIdentifier>linux-x64</RuntimeIdentifier>
    <KhaozNativeLibPath>{folder}</KhaozNativeLibPath>
    <KhaozNativeLibraryOnly>false</KhaozNativeLibraryOnly>
    <StageImageCodecAbiFixture>true</StageImageCodecAbiFixture>
    <StagePlatformFixture>true</StagePlatformFixture>
  </PropertyGroup>
  <Import Project="{targets}" />
</Project>""")
            library = "libkhaoz_native.so"
            fixture = "libkhaoz_native_stale_abi_fixture.so"
            (folder / library).write_bytes(b"library")
            (folder / fixture).write_bytes(b"fixture")
            command = ["dotnet", "msbuild", project, "-nodeReuse:false", "-nologo", "-t:StageNativeAssets"]
            subprocess.run(command, cwd=folder, check=True, capture_output=True)
            for directory, name in (("", library), ("runtimes/linux-x64/native", library),
                                    ("ImageCodecTestAssets", fixture), ("PlatformTestAssets", fixture)):
                with self.subTest(directory=directory):
                    self.assertEqual((output / directory / name).read_bytes(), (folder / name).read_bytes())
            question = [*command, "-question"]
            unchanged = subprocess.run(question, cwd=folder, capture_output=True, text=True)
            self.assertEqual(unchanged.returncode, 0, unchanged.stdout + unchanged.stderr)
            (folder / library).write_bytes(b"replacement")
            self.assertEqual(subprocess.run(question, cwd=folder, capture_output=True).returncode, 1)
            self.assertEqual((output / library).read_bytes(), b"library")


class Refusals(SampleCase):
    def test_a_source_or_an_output_that_cannot_show_a_fault_is_refused(self):
        with patch.multiple(native_break_csharp, ROOT=self.tree.root), \
                patch("native_break_faults.ROOT", self.tree.root):
            graph = native_break_csharp.Graph("Rows.Tests", self.tree.scratch)
            graph.require_whole(self.known(FIRST))
            embedded = row_fault("embedded", "Value => 3", "Value => 4", "Resources_are_usable")
            with self.subTest(resource="source"):
                with self.assertRaises(ValueError) as refusal:
                    graph.require_whole(self.known({**embedded, "file": "Rows/Embedded.cs"}))
                self.assertIn("Rows/Embedded.cs", str(refusal.exception))
            resource = self.tree.root / "Rows/Data/Limit.txt"
            times = resource.parent.stat()
            held = self.tree.scratch / "held"
            with self.subTest(resource="missing"):
                resource.rename(held)
                try:
                    with self.assertRaises(ValueError) as refusal:
                        graph.stamp()
                    self.assertIn("Rows/Data/Limit.txt", str(refusal.exception))
                finally:
                    held.rename(resource)
                    os.utime(resource.parent, ns=(times.st_atime_ns, times.st_mtime_ns))
            self.check_stamp(graph)
            for reason, file in (("also in a tool of the build", "Rows/Names.cs"), ("in no project", "Lost/Lost.cs")):
                with self.subTest(reason), self.assertRaises(ValueError):
                    graph.require_whole(self.known({**FIRST, "file": file}))
            source = self.tree.root / "Shelf/Board.cs"
            times = source.stat()
            self.addCleanup(os.utime, source, ns=(times.st_atime_ns, times.st_mtime_ns))
            os.utime(source)
            with self.assertRaises(ValueError):
                native_break_csharp.Graph("Rows.Tests", self.tree.scratch)

    def check_stamp(self, graph):
        source = self.tree.root / "Rows/Row.cs"
        output = graph.folder / "Rows.dll"
        for file in (source, output):
            with self.subTest(changed=file.name), tempfile.TemporaryDirectory() as scratch:
                run = Path(scratch)
                original = file.stat()
                def replace_during_compile(_):
                    os.utime(file, ns=(original.st_atime_ns, original.st_mtime_ns + 1000000000))
                    return {}
                try:
                    with patch.object(native_break_csharp, "Graph", return_value=graph), \
                            patch.object(native_break_csharp, "Builder") as builder:
                        builder.return_value.libraries.side_effect = replace_during_compile
                        with self.assertRaises(ValueError):
                            native_break_csharp.build_faults(run, [self.known(FIRST)], 1, Record(run / "result"))
                finally:
                    os.utime(file, ns=(original.st_atime_ns, original.st_mtime_ns))

    @staticmethod
    def known(fault):
        return Fault(**{**fault, "tests": tuple(fault["tests"])}, project="Rows.Tests", own_build=False,
                     expect="failure")


class Endings(unittest.TestCase):
    def test_only_a_failed_case_with_a_matching_exit_is_a_failure(self):
        good = [("A.Named", "A.Named", "Passed", ""), ("A.Rows", "A.rows(1)", "Passed", ""),
                ("A.Rows", "A.rows(2)", "Passed", "")]
        failed = [("A.Rows", "A.rows(2)", "Failed", "error")]
        for rows, status, interrupted, expected in (
                (good, 0, False, "passed"), (failed, 1, False, "failure"), (good[:2], 1, False, "lost"),
                ([], 0, False, "lost"), ([], None, False, "hang"), (good[:1], 1, True, "crash"),
                (failed, None, False, "hang"), (failed, 1, True, "crash"), (failed, 0, False, "lost")):
            with self.subTest(rows=rows, status=status, interrupted=interrupted):
                self.assertEqual(native_break_csharp.test_ending(rows, status, interrupted)[0], expected)


if __name__ == "__main__":
    unittest.main()
