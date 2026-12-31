"""Check on a small branch that a host library comes from the build folder of the worktree and from its committed sources."""

import os
import shutil
import sys
import unittest
from unittest import mock

from native_gate_fixture import DEV_BUILD, RENDER_CPP, ROOT, GateCase, Inside
from native_gate.gate import STATE
from native_gate.native_steps import NativeCompile
from native_gate.steps import StepFailed, Unfinished

sys.path.insert(0, str(ROOT / "native/scripts"))


class LocalStageBuilds(GateCase):
    def setUp(self):
        super().setUp()
        header = "native/include/khaoz/khaoz_abi_version.h"
        self.fixture.write(header, (ROOT / header).read_text())
        self.fixture.append(RENDER_CPP, "int stage_input = 1;\n")
        self.fixture.commit("Stage inputs")
        self.enterContext(self.fixture.inside())
        self.enterContext(mock.patch("native_gate.jobs.choose_runner", lambda root, ci, stdout: Inside(root, stdout)))
        self.enterContext(mock.patch("native_incremental_stage.check_binary_identity"))
        self.stages = self.fixture.folder / "stages"
        for left in (self.fixture.root / "native/out", self.stages):
            shutil.rmtree(left, ignore_errors=True)

    def stage(self):
        from native_incremental_stage import IncrementalStage, checked_source

        native = self.fixture.root / "native"
        source = checked_source(native)
        cache = self.stages / source["native_inputs"]
        domains = ["audio", "gpu", "physics", "render"]
        return IncrementalStage(cache, "osx-arm64", source, domains, native, "macos-arm64-dev")

    # Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2463
    def test_local_stage_and_working_gate_share_the_native_build(self):
        stage = self.stage()
        library = stage.build() / "libkhaoz_native.dylib"
        self.assertIn("int stage_input = 1;", library.read_text())
        folder = self.fixture.root / DEV_BUILD
        program = folder / "khaoz_native_tests"
        self.assertFalse(program.exists())
        self.assertFalse(any((self.fixture.root / STATE / "receipts").glob("native-build-*/*.json")))
        obj = next(folder.rglob("render.cpp.o"))
        compiled = obj.stat().st_mtime_ns
        self.build()
        self.assertTrue(program.is_file())
        self.assertEqual(obj.stat().st_mtime_ns, compiled)

        self.fixture.replace(RENDER_CPP, "stage_input = 1", "stage_input = 2")
        self.fixture.commit("Change a native source")
        self.build()
        with mock.patch.object(NativeCompile, "perform", side_effect=StepFailed("Build cannot run again")):
            library = self.stage().build() / "libkhaoz_native.dylib"
        self.assertIn("int stage_input = 2;", library.read_text())

    # Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2463
    def test_a_new_header_can_shadow_an_existing_include(self):
        modes = {"resolver": "include", "working": "import", "final": "include"}
        for mode, directive in modes.items():
            self.fixture.write(f"native/include/feature_{mode}.h", f"int old_{mode} = 1;\n")
            self.fixture.append(RENDER_CPP, f'#{directive} "feature_{mode}.h"\n')
        self.fixture.commit("Include headers through the search path")
        library = self.fixture.root / DEV_BUILD / "libkhaoz_native.dylib"
        self.build()
        self.assertIn("int old_resolver = 1;", library.read_text())
        for mode in modes:
            with self.subTest(mode=mode):
                self.fixture.write(f"native/src/render/feature_{mode}.h", f"int new_{mode} = 1;\n")
                self.fixture.commit(f"Shadow the {mode} header")
                if mode == "resolver":
                    built = self.stage().build() / library.name
                else:
                    self.build(final=mode == "final")
                    built = library
                self.assertIn(f"int new_{mode} = 1;", built.read_text())

    # Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2463
    def test_local_stage_rejects_objects_from_an_edit_restored_after_compiling(self):
        call = NativeCompile.call
        path = self.fixture.root / RENDER_CPP
        for restore_mtime in (False, True):
            with self.subTest(restore_mtime=restore_mtime):
                self.fixture.append(RENDER_CPP, f"int before_{restore_mtime} = 1;\n")
                self.fixture.commit("Prepare a new tree")
                stage = self.stage()

                def compile_other_text(step, log, *command, **options):
                    if command[:2] != ("cmake", "--build"):
                        return call(step, log, *command, **options)
                    original, stamp = path.read_bytes(), path.stat()
                    path.write_bytes(original.replace(b"stage_input = 1", b"stage_input = 2"))
                    try:
                        return call(step, log, *command, **options)
                    finally:
                        path.write_bytes(original)
                        if restore_mtime:
                            os.utime(path, ns=(stamp.st_atime_ns, stamp.st_mtime_ns))

                with mock.patch.object(NativeCompile, "call", compile_other_text), self.assertRaises(ValueError):
                    stage.build()
                self.assertFalse(stage.path.exists())
                other = self.fixture.root / DEV_BUILD / "CMakeFiles/khaoz_native_objects.dir/src/gpu/gpu.cpp.o"
                compiled = other.stat().st_mtime_ns
                library = self.stage().build() / "libkhaoz_native.dylib"
                self.assertIn("int stage_input = 1;", library.read_text())
                self.assertNotIn("int stage_input = 2;", library.read_text())
                self.assertEqual(other.stat().st_mtime_ns, compiled, "the edit cost the objects it could not reach")

    # Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2463
    def test_local_stage_checks_for_edits_between_compile_slices(self):
        call, start = NativeCompile.call, Inside.start
        path = self.fixture.root / RENDER_CPP
        split = False

        def yield_after_compile(step, log, *command, **options):
            result = call(step, log, *command, **options)
            if command[:2] == ("cmake", "--build") and not split:
                raise Unfinished("Fixture compile has another slice")
            return result

        def edit_between_slices(runner, part, plan):
            nonlocal split
            result = start(runner, part, plan)
            if not split:
                original, stamp = path.read_bytes(), path.stat()
                path.write_bytes(original + b"\n")
                path.write_bytes(original)
                os.utime(path, ns=(stamp.st_atime_ns, stamp.st_mtime_ns))
                split = True
            return result

        stage = self.stage()
        with (mock.patch.object(NativeCompile, "call", yield_after_compile),
              mock.patch.object(Inside, "start", edit_between_slices), self.assertRaises(ValueError)):
            stage.build()
        self.assertFalse(stage.path.exists())
        library = self.stage().build() / "libkhaoz_native.dylib"
        self.assertIn("int stage_input = 1;", library.read_text())

    # Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2463
    def test_local_stage_cache_refuses_a_commit_that_moves_during_the_read(self):
        stage = self.stage()
        directory = stage.build()
        self.assertEqual(stage.read(), directory)
        original_head = self.fixture.git("rev-parse", "HEAD")

        def move_head(rid, library):
            if library.parent == directory:
                self.fixture.append(RENDER_CPP, "int other_tree = 1;\n")
                self.fixture.commit("Move HEAD while checking the cached library")

        for resolve in (stage.read, stage.build):
            with self.subTest(resolve=resolve.__name__):
                try:
                    with (mock.patch("native_incremental_stage.check_binary_identity", side_effect=move_head),
                          self.assertRaises(ValueError)):
                        resolve()
                finally:
                    self.fixture.restore(original_head)

    # Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2463
    def test_local_stage_refuses_native_inputs_changed_during_the_build(self):
        self.assertTrue(self.stage().build().is_dir())
        perform = NativeCompile.perform
        for commit in (False, True):
            with self.subTest(commit=commit):
                previous = self.fixture.git("rev-parse", "HEAD")
                self.fixture.append(RENDER_CPP, f"int before_{commit} = 1;\n")
                self.fixture.commit("New starting tree")
                stage = self.stage()

                def change(step, log):
                    result = perform(step, log)
                    if commit:
                        self.fixture.append(RENDER_CPP, "int moved = 1;\n")
                        self.fixture.commit("Move the committed native tree")
                    else:
                        self.fixture.write("native/untracked.cpp", "int untracked = 1;\n")
                    return result

                try:
                    with mock.patch.object(NativeCompile, "perform", change), self.assertRaises(ValueError):
                        stage.build()
                    self.assertFalse(stage.path.exists())
                finally:
                    self.fixture.restore(previous)


if __name__ == "__main__":
    unittest.main()
