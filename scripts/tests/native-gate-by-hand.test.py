"""Check on a small branch that a native build takes over a folder in which somebody else configured or built."""

import os
import shutil
import unittest

from native_gate_fixture import DEV_BUILD, RENDER_CPP, SHADOW, StageCase
from native_gate.gate import STATE


class BuildsByHand(StageCase):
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
    def test_a_header_that_git_ignores_is_refused_until_it_is_gone(self):
        right, path = self.undisturbed(), "native/src/render/found.h"
        exclude = self.fixture.root / ".git/info/exclude"
        exclude.parent.mkdir(exist_ok=True)
        exclude.write_text(f"/{path}\n")
        self.addCleanup(exclude.unlink)
        self.fixture.write(path, "int hidden = 1;\n")
        os.utime(self.fixture.root / RENDER_CPP)
        self.by_hand("--build")
        shutil.rmtree(self.stages)
        for final in (False, False, True):
            self.assertFalse(self.fixture.build(final))
        (self.fixture.root / path).unlink()
        self.assertEqual((self.stage().build() / "libkhaoz_native.dylib").read_text(), right)


if __name__ == "__main__":
    unittest.main()
