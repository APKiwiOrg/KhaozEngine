"""Check on a small branch that a native build whose files changed is refused and leaves nothing to the next one."""

from contextlib import contextmanager
import os
import shutil
import subprocess
import unittest
from unittest import mock

from native_gate_fixture import DEV_BUILD, RENDER_CPP, Inside, StageCase
from native_gate.gate import STATE
from native_gate.native_steps import NativeCompile
from native_gate.steps import Unfinished

SHADOW = "native/src/render/shadowed.h"


class DisturbedBuilds(StageCase):
    @contextmanager
    def disturbed(self, command, path, text, *, old_time=False, stop=False):
        """While this command of the build runs, the file holds another text, or is gone when that is None. Stop before Ninja if asked."""
        call, file = NativeCompile.call, self.fixture.root / path

        def disturb(step, log, *arguments, **options):
            if stop and arguments[:2] == ("cmake", "--build"):
                raise KeyboardInterrupt
            if arguments[:2] != command:
                return call(step, log, *arguments, **options)
            before = (file.read_bytes(), file.stat()) if file.exists() else None
            file.unlink(missing_ok=True) if text is None else file.write_text(text)
            try:
                return call(step, log, *arguments, **options)
            finally:
                file.write_bytes(before[0]) if before else file.unlink()
                if old_time:
                    os.utime(file, ns=(before[1].st_atime_ns, before[1].st_mtime_ns))

        with mock.patch.object(NativeCompile, "call", disturb):
            yield

    def by_hand(self, *command):
        subprocess.run(["cmake", *command, "--preset", "macos-arm64-dev"], cwd=self.fixture.root / "native", check=True,
                       env=self.fixture.environment(), capture_output=True)

    def configure_other_flags(self):
        cache = self.fixture.root / DEV_BUILD / "CMakeCache.txt"
        cache.write_text(cache.read_text() + "FLAGS:STRING=-DBY_HAND\n")
        self.by_hand("-DKHAOZ_NATIVE_DOMAINS=audio;gpu;physics;render")

    def undisturbed(self):
        """The library of a branch with two headers, one of which hides another."""
        for name in ("shadowed", "found"):
            self.fixture.write(f"native/include/{name}.h", f"int {name}_further_away = 1;\n")
            self.fixture.append(RENDER_CPP, f'#include "{name}.h"\n')
        self.fixture.write(SHADOW, "int shadowed_beside = 1;\n")
        self.fixture.commit("Two headers, one of which hides another")
        return (self.stage().build() / "libkhaoz_native.dylib").read_text()

    # Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2463
    def test_a_folder_that_somebody_else_built_in_is_brought_back(self):
        right, folder = self.undisturbed(), self.fixture.root / DEV_BUILD
        header = self.fixture.root / SHADOW
        record = self.fixture.root / STATE / "compiling-macos-arm64-dev.json"
        for name in ("other flags", "a header that was away", "a header that was away under a gate without this record"):
            with self.subTest(name):
                if name == "other flags":
                    self.configure_other_flags()
                    self.by_hand("--build")
                else:
                    text = header.read_text()
                    header.unlink()
                    self.by_hand("--build")
                    header.write_text(text)
                    os.utime(header, (1, 1))
                    if name.endswith("record"):
                        record.unlink()
                self.assertNotEqual((folder / "libkhaoz_native.dylib").read_text(), right)
                shutil.rmtree(self.stages)
                self.fixture.calls.write_text("")
                self.assertEqual((self.stage().build() / "libkhaoz_native.dylib").read_text(), right)
                configured = any("--build" not in call for call in self.fixture.called("cmake"))
                self.assertEqual(configured, name != "a header that was away", "only a doubtful configure is worth a new one")

    # Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2463
    def test_a_change_during_the_build_is_refused_and_leaves_nothing_behind(self):
        compiling, configuring = ("cmake", "--build"), ("cmake", "--preset")
        right = self.undisturbed()
        source = (self.fixture.root / RENDER_CPP).read_text() + "int passing = 1;\n"
        presets = "native/CMakePresets.json"
        flagged = (self.fixture.root / presets).read_text().replace('-dev"', '-dev", "cacheVariables": {"FLAGS": "-DPASSING"}')
        for name, command, path, text, options in (
                ("an edit with its old time put back", compiling, RENDER_CPP, source, {"old_time": True}),
                ("a header that came and went", compiling, "native/src/render/found.h", "int passing = 1;\n", {}),
                ("a header that went and came", compiling, SHADOW, None, {}),
                ("a preset", configuring, presets, flagged, {}),
                ("a preset in a build that was stopped before Ninja", configuring, presets, flagged, {"stop": True})):
            with self.subTest(name):
                self.start_over()
                with (self.disturbed(command, path, text, **options),
                      self.assertRaises(KeyboardInterrupt if options.get("stop") else ValueError)):
                    self.stage().build()
                self.assertFalse(self.stage().path.exists())
                other = self.fixture.root / DEV_BUILD / "CMakeFiles/khaoz_native_objects.dir/src/gpu/gpu.cpp.o"
                compiled = other.stat().st_mtime_ns if command == compiling else None
                self.assertEqual((self.stage().build() / "libkhaoz_native.dylib").read_text(), right)
                if compiled:
                    self.assertEqual(other.stat().st_mtime_ns, compiled, "the change cost the objects it could not reach")

    # Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2463
    def test_a_build_in_two_slices_sees_what_happened_in_between_and_nothing_else(self):
        call, start = NativeCompile.call, Inside.start
        header, path = "native/src/render/render.hpp", self.fixture.root / RENDER_CPP
        os.link(self.fixture.root / header, self.fixture.root / "native/src/render/render_again.hpp")
        self.fixture.commit("One file under two names")
        self.stage().build()
        for number, change in enumerate(("nothing", "an edit", "a configure by hand")):
            slices = 0

            def yield_after_compile(step, log, *command, **options):
                result = call(step, log, *command, **options)
                if command[:2] == ("cmake", "--build") and slices == 0:
                    raise Unfinished("Fixture compile has another slice")
                return result

            def between_slices(runner, part, plan):
                nonlocal slices
                result = start(runner, part, plan)
                if change == "a configure by hand" and slices == 0:
                    self.configure_other_flags()
                if change == "an edit" and slices == 0:
                    original, stamp = path.read_bytes(), path.stat()
                    path.write_bytes(original + b"\n")
                    path.write_bytes(original)
                    os.utime(path, ns=(stamp.st_atime_ns, stamp.st_mtime_ns))
                slices += 1
                return result

            with self.subTest(change):
                self.fixture.move_in(RENDER_CPP, f"int moved_in_{number} = 1;\n")
                os.utime(self.fixture.root / header, ns=(1, 1))
                self.fixture.commit("Files that keep an old time")
                stage = self.stage()
                with mock.patch.object(NativeCompile, "call", yield_after_compile), mock.patch.object(Inside, "start", between_slices):
                    if number:
                        with self.assertRaises(ValueError):
                            stage.build()
                        self.assertFalse(stage.path.exists())
                    else:
                        stage.build()
                    self.assertEqual(slices, 2)
                library = (self.stage().build() / "libkhaoz_native.dylib").read_text()
                self.assertIn(f"int moved_in_{number} = 1;", library)
                self.assertNotIn("BY_HAND", library)


if __name__ == "__main__":
    unittest.main()
