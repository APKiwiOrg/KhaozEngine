"""Check on a small branch that managed tests run on what the native gate built for them, and that none get lost."""

import unittest
from unittest import mock

from native_gate_fixture import FAULT, HERE, PLAIN, GateCase, cases, without
from native_gate.managed_steps import ManagedBuild
from native_gate.receipts import read_json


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

    def test_only_completed_failures_teach_class_times(self):
        path = self.fixture.times / "classes/Plain.Tests-ordinary.json"
        for completed in (True, False):
            with self.subTest(completed=completed):
                original = {"P.PreviouslyMeasured": 7}
                self.cache("classes/Plain.Tests-ordinary.json", original)
                traits = {"outcome": "Failed"} if completed else {"outcome": "Failed", "host": "aborts"}
                self.fixture.write("KhaozEngine.Plain.Tests/Tests.cs", cases("P.Measured.A", **traits))
                run = self.fixture.gate(*HERE, *without("managed"))
                self.assertIn("Plain.Tests ordinary", run.states("failed"))
                observed = read_json(path)
                if completed:
                    self.assertEqual(observed.keys(), original.keys() | {"P.Measured"})
                else:
                    self.assertEqual(observed, original)


if __name__ == "__main__":
    unittest.main()
