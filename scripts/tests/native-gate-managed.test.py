"""Check on a small branch that managed tests run on what the native gate built for them, and that none get lost."""

import unittest
from unittest import mock

from native_gate_fixture import (FAULT, HERE, PLAIN, RENDER_CPP, RENDER_TESTS, SCRIPT, TOOLING, TOOLING_DATA,
                                 TOOLING_VERIFY, TOOLING_VERIFY_DEPENDENCY, TOOLING_WORKFLOW, GateCase, cases, without)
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

    def test_a_part_of_a_suite_may_be_empty_but_not_the_whole_suite(self):
        """The classes that a part names may be gone since the suite was divided."""
        self.cache("splits/Vulkan-renderer.json", [["G.Gone"], ["G.One", "G.Two"], ["G.Three", "G.Four", "G.Five", "G.New"]])
        self.cache("classes/Vulkan-renderer.json", {f"G.{name}": 1 for name in ("One", "Two", "Three", "Four", "Five", "New")})
        self.cache("splits/Tests-ordinary.json", [["Architecture.Gone"], ["Architecture.One"]])
        self.fixture.append(RENDER_TESTS, "class More { }\n")
        self.fixture.write("KhaozEngine.Tests/Tests.cs", "class Empty { }\n")
        run = self.fixture.gate(*HERE, *without("managed", "gpu"))
        self.assertEqual(run.states("failed"), {"Tests ordinary parts"}, run.output)
        self.assertIn("Vulkan renderer roster", run.states("passed"))


    def test_the_last_part_runs_a_class_with_no_timing(self):
        test = "G.Unmeasured.A"
        self.fixture.append(RENDER_TESTS, cases(test, NativeRendererGpu="Required", Category="Diagnostic"))
        run = self.fixture.gate(*HERE, *without("gpu"))
        renderer = [name for name in run.steps if name.removeprefix("Vulkan renderer ").isdigit()]
        renderer.sort(key=lambda name: int(name.rsplit(" ", 1)[1]))
        self.assertGreater(len(renderer), 1)
        self.assertEqual([name for name in renderer if [test, "Passed"] in run.steps[name]["data"]["cases"]], [renderer[-1]])

    def test_local_fault_parts_keep_product_filters_and_share_one_roster(self):
        extra = "F.Extra.A"
        self.cache("classes/Vulkan-renderer-faults-1.json", {"F.One": 85, "F.Extra": 85})
        self.fixture.append(RENDER_TESTS, cases(extra, Category="Diagnostic"))
        run = self.fixture.gate(*HERE, *without("gpu"))
        divided = {name for name in run.states("passed") if name.startswith("Vulkan renderer faults 1 ")}
        self.assertGreater(len(divided), 1)
        self.assertCountEqual([case for name in divided for case in run.steps[name]["data"]["cases"]],
                              [["F.One.A", "Passed"], [extra, "Passed"]])
        self.assertIn("Vulkan renderer faults roster", run.states("passed"))

    def test_the_steps_that_draw_and_no_others_get_a_shader_cache(self):
        self.fixture.append(RENDER_TESTS, "class More { }\n")
        self.fixture.append(RENDER_CPP, "int more = 1;\n")
        self.fixture.gate(*HERE, *without("native-tests", "managed", "gpu"), KE_GPU_TESTS="1")
        tests = [caches for caches, arguments in zip(self.fixture.called("dotnet", "caches"), self.fixture.called("dotnet"))
                 if arguments[0] == "vstest"]
        self.assertEqual({draws for draws, _ in tests}, {True, False})
        self.assertEqual([draws for draws, _ in tests], [own for _, own in tests])
        self.assertEqual({own for _, own in self.fixture.called("ctest", "caches")}, {True})
        self.assertEqual({call[call.index("-j") + 1] for call in self.fixture.called("ctest")}, {"1"}, "its cases share one cache")

    def test_selected_script_classes_have_separate_cold_parts_and_reuse_receipts(self):
        self.cache("classes/ScriptProbe.Tests-scripts.json", {})
        self.cache("splits/ScriptProbe.Tests-scripts.json", [])
        self.fixture.append(SCRIPT, "# first change\n")
        run = self.fixture.gate(*HERE)
        self.assertEqual(run.code, 0, run.output)
        members = {name: step for name, step in run.steps.items() if step["data"].get("classes")}
        self.assertCountEqual([list(step["data"]["classes"]) for step in members.values()],
                              [["Tooling.Direct"], ["Tooling.Indirect"]])
        self.assertEqual(len({step["part"] for step in members.values()}), 2)
        self.assertLessEqual(members.keys(), self.fixture.gate(*HERE).states("unchanged"))

        for path in (SCRIPT, TOOLING_WORKFLOW, TOOLING_DATA, f"{TOOLING_VERIFY}/Program.cs",
                     f"{TOOLING_VERIFY_DEPENDENCY}/Support.cs", f"{TOOLING}/Fixture.cs"):
            with self.subTest(path=path):
                self.fixture.append(path, "# another change\n")
                changed = self.fixture.gate(*HERE)
                self.assertEqual(changed.code, 0, changed.output)
                self.assertLessEqual(members.keys(), changed.states("passed"))

    def test_script_verdict_checks_exact_trx_owners_and_reports_all_skipped_classes(self):
        nested = f"{TOOLING}/Nested.cs"
        self.fixture.write(nested,
                           'namespace Tooling; public class Container { public class Nested { string Script = "probe.sh"; '
                           '[Fact(Skip = "Windows only")] public void Run() {} } }\n'
                           + cases("Tooling.Container+Nested.Run", outcome="NotExecuted", display="SkippedOnMac"))
        self.fixture.commit("add a Windows-only class")
        self.fixture.append(SCRIPT, "# changed\n")
        run = self.fixture.gate(*HERE)
        self.assertEqual(run.code, 0, run.output)
        self.assertTrue(any("Tooling.Container.Nested" in note for note in run.summary["left to Product CI"]), run.output)
        self.assertTrue(any(step["data"].get("skipped classes") == ["Tooling.Container.Nested"] for step in run.steps.values()))

        direct = f"{TOOLING}/Direct.cs"
        self.fixture.replace(direct, cases("Tooling.Direct.Run"), cases("Other.Tooling.Direct.Run", display="Tooling.Direct.Run"))
        run = self.fixture.gate(*HERE)
        self.assertEqual(run.code, 1, run.output)
        self.assertTrue(any("Tooling.Direct" in run.steps[name]["reason"] for name in run.states("failed")), run.output)
        self.assertTrue(any("Tooling.Container.Nested" in note for note in run.summary["left to Product CI"]), run.output)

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
