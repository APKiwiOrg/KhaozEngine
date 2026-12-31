"""Run the native gate on a small branch once, and check which receipts stand with other tools and in CI."""

import unittest

from native_gate_fixture import GPU, LOADS_THE_LIBRARY, NATIVE_TESTS, RENDER_CPP, GateCase, lint


class Tools(GateCase):
    @classmethod
    def setUpClass(cls):
        super().setUpClass()
        # No project holds the first file, so every suite is chosen.
        cls.fixture.write("unknown.dat", "1\n")
        cls.fixture.append(RENDER_CPP, "int more = 1;\n")
        cls.fixture.commit("branch")
        cls.first = cls.fixture.gate()

    def test_another_tool_version_reruns_its_steps(self):
        self.assertEqual(self.first.code, 0, self.first.output)
        self.assertEqual(self.listed(), {})
        self.assertEqual(self.listed(FIXTURE_TIDY="2").keys(), lint("src/render/render.cpp"))
        self.assertIn("native-build", self.fixture.gate("--list", FIXTURE_COMPILER="2").output)

    def test_another_compiler_reruns_what_loads_its_library(self):
        self.assertLessEqual(LOADS_THE_LIBRARY | NATIVE_TESTS, self.listed(FIXTURE_COMPILER="2").keys())

    def test_another_vulkan_driver_reruns_what_loads_it(self):
        loader = self.fixture.tools / "libvulkan"
        self.addCleanup(loader.write_text, loader.read_text())
        loader.write_text("another driver\n")
        vulkan = {name for name in GPU if name.startswith("Vulkan")}
        steps = self.listed()
        self.assertEqual(steps.keys(), {"managed build 1", "native tests on Vulkan", *vulkan})
        self.assertEqual({reason for name, reason in steps.items() if name != "managed build 1"}, {"changed outside"})

    def test_a_ci_environment_reads_no_receipt(self):
        for _ in range(2):
            self.build(GITHUB_ACTIONS="true")
            self.assertTrue(self.fixture.called("cmake"))


if __name__ == "__main__":
    unittest.main()
