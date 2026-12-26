"""Check on a small branch what a change makes the native gate build, run and lint."""

import unittest
from unittest import mock

from native_gate_fixture import HERE, METAL, NATIVE_CHECKS, RENDER_CPP, GateCase, lint
from native_gate.receipts import write_json

ROSTER = "native/scripts/check-required-tests.py"


class Selection(GateCase):
    def test_a_native_source_selects_all_that_its_code_can_change(self):
        self.fixture.append("native/src/physics/world.cpp", "int more = 1;\n")
        self.assertEqual(self.selected(), {
            *lint("src/physics/world.cpp"), "native tests", "managed build 1", "format", "whitespace", "Physics.Tests native",
            "Physics.Tests ordinary", *(NATIVE_CHECKS - {"generated bindings"})})

    def test_a_final_run_lints_every_reader_of_a_header(self):
        self.fixture.append("native/src/render/render.hpp", "// A comment.\n")
        plan = self.plan()
        self.assertEqual({step.name for part in plan.parts for step in part.steps if type(step).__name__ in ("Tidy", "SignedEnums")},
                         lint("tests/test_render.cpp"))
        self.assertIn("lint of 1 more sources that read a changed header", plan.notes.later)
        self.fixture.commit("header")
        steps = {name for name in self.selected("HEAD~1", final=True) if name.startswith(("tidy", "signed"))}
        self.assertEqual(steps, lint("src/render/render.cpp", "tests/test_render.cpp"))

    def test_a_change_with_a_place_selects_its_readers_only(self):
        self.fixture.append("KhaozEngine.Plain/Plain.cs", "class More { }\n")
        # A file that Git ran nothing for before counts by its mode as well.
        (self.fixture.root / "scripts/example.sh").chmod(0o755)
        chosen = {"managed build 1", "Plain.Tests ordinary", "scripts/tests/example.test.sh", "whitespace"}
        self.assertEqual(self.listed(*HERE).keys(), chosen | {"doc versions"})
        timings = self.fixture.root / "native/out/gate/timings.json"
        write_json(timings, {"scripts/tests/example.test.sh": 200})
        self.addCleanup(timings.unlink)
        run = self.fixture.gate("--list", *HERE)
        self.assertRegex(run.output, r"left to --final \(2\)\n  scripts/tests/example\.test\.sh, which took 200 s")
        self.fixture.commit("changes")
        self.assertIn("scripts/tests/example.test.sh", self.selected("HEAD~1", final=True))

    def test_a_script_reaches_the_suites_that_use_it(self):
        def suites():
            return {name.rstrip(" 0123456789") for name in self.selected() if "enderer" in name}

        self.fixture.append("scripts/gpu-test-shards.py", "# changed\n")
        self.assertEqual(suites(), {"Vulkan renderer", "Vulkan renderer faults", *(["Metal renderer"] if METAL else [])})
        self.fixture.restore()
        self.fixture.replace(ROSTER, '"G.Five.A"}', '"G.Five.A", "G.New.A"}')
        self.assertEqual(suites(), {"Vulkan renderer"})

    def test_a_build_folder_of_other_sources_is_built_again(self):
        """Also when the change itself has nothing to build."""
        self.fixture.append(ROSTER, "# changed\n")
        self.build()
        self.fixture.replace("native/src/gpu/gpu.cpp", "gpu = 1", "gpu = 2")
        self.build()
        self.fixture.replace("native/src/gpu/gpu.cpp", "gpu = 2", "gpu = 1")
        self.assertIn("native-build", self.fixture.gate("--list", *HERE).output)
        run = self.fixture.gate(*HERE, "--skip", "scripts,managed,gpu")
        self.assertEqual(run.states("passed") | run.states("unchanged"), {"native build", "native tests", "whitespace", "doc versions"},
                         run.output)
        library = next((self.fixture.root / "native/out/build").glob("*-dev/libkhaoz_native.*"))
        self.assertIn("gpu = 1", library.read_text())

    def test_a_build_folder_is_configured_again_for_other_settings(self):
        def configured():
            return [call for call in self.fixture.called("cmake") if "--build" not in call]

        for number in range(2):
            self.fixture.append(RENDER_CPP, f"int more{number} = 1;\n")
            self.build()
        self.assertEqual(configured(), [])
        self.fixture.append("native/CMakePresets.json", "\n")
        self.build()
        self.assertEqual([("--fresh" in call) for call in configured()], [False])
        self.build(CXXFLAGS="-O0")
        self.assertEqual([("--fresh" in call) for call in configured()], [True])

    def test_a_long_managed_build_runs_in_parts(self):
        self.fixture.append("KhaozEngine.TileWorld/Tiles.cs", "class More { }\n")
        with mock.patch("native_gate.planner.BATCH", 2):
            run = self.fixture.gate(*HERE)
        self.assertEqual((run.code, run.states("passed") - {"native build"}), (
            0, {"managed build 1", "managed build 2", "Tests ordinary", "whitespace"}), run.output)
        self.assertLess(run.output.index("managed-build-1 started"), run.output.index("managed-build-2 started"))


if __name__ == "__main__":
    unittest.main()
