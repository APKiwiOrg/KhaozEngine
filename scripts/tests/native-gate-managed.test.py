"""Check on a small branch that managed tests run on what the native gate built for them, and that none get lost."""

import shutil
import unittest
from unittest import mock

from native_gate_fixture import FAULT, HERE, PLAIN, RENDER_TESTS, GateCase, without
from native_gate.managed_steps import ManagedBuild
from native_gate.receipts import write_json


class Managed(GateCase):
    def failed(self):
        return self.fixture.gate(*HERE, *without("managed")).states("failed")

    def test_managed_files_that_were_removed_or_came_back_are_built(self):
        """The second file belongs to every project."""
        files, faulty = ("KhaozEngine.Plain/Extra.cs", "Directory.Build.targets"), {"Plain.Tests ordinary", "Tests ordinary"}
        self.fixture.append(PLAIN, "class More { }\n")
        self.fixture.append("KhaozEngine.TileWorld/Tiles.cs", "class More { }\n")
        for is_there in (True, False, True):
            for path in files:
                self.fixture.move_in(path, FAULT) if is_there else (self.fixture.root / path).unlink()
            self.assertEqual(self.failed() & faulty, faulty if is_there else set())

    def test_tests_run_on_nothing_but_the_output_of_their_run(self):
        build = ManagedBuild.perform

        def spoil(step, log):
            data = build(step, log)
            (step.folder("KhaozEngine.Plain.Tests/KhaozEngine.Plain.Tests.csproj") / "KhaozEngine.Plain.dll").write_text("another build")
            return data

        self.fixture.append(PLAIN, "class Spoiled { }\n")
        self.assertEqual(self.failed(), set())
        for perform in (lambda step, log: {}, spoil):
            with mock.patch.object(ManagedBuild, "perform", perform):
                run = self.fixture.gate(*HERE, *without("managed"), "--no-receipts")
            self.assertEqual(run.states("failed"), {"Plain.Tests ordinary"}, run.output)
            self.assertIn("is not what this run built", run.steps["Plain.Tests ordinary"]["reason"])

    def test_a_long_managed_build_runs_in_parts(self):
        self.fixture.append("KhaozEngine.TileWorld/Tiles.cs", "class More { }\n")
        with mock.patch("native_gate.planner.BATCH", 2):
            run = self.fixture.gate(*HERE, *without("managed"))
        self.assertEqual(run.states("passed") - {"native build"}, {"managed build 1", "managed build 2", "Tests ordinary"}, run.output)
        self.assertLess(run.output.index("managed-build-1 started"), run.output.index("managed-build-2 started"))

    def test_a_part_of_a_suite_may_be_empty_but_not_the_whole_suite(self):
        """The classes that a part names may be gone since the suite was divided."""
        splits = self.fixture.root / "native/out/gate/splits"
        self.addCleanup(shutil.rmtree, splits)
        write_json(splits / "Vulkan-renderer.json", [["G.Gone"], ["G.One", "G.Two"], ["G.Three"]])
        write_json(splits / "Tests-ordinary.json", [["Architecture.Gone"], ["Architecture.One"]])
        self.fixture.append(RENDER_TESTS, "class More { }\n")
        self.fixture.write("KhaozEngine.Tests/Tests.cs", "class Empty { }\n")
        run = self.fixture.gate(*HERE, *without("managed", "gpu"))
        self.assertEqual(run.states("failed"), {"Tests ordinary parts"}, run.output)
        self.assertIn("Vulkan renderer roster", run.states("passed"))


if __name__ == "__main__":
    unittest.main()
