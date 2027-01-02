"""Check on a small branch that the native gate divides a long suite without losing a test, and runs what draws alone."""

import unittest

from native_gate_fixture import HERE, NATIVE_TESTS, RENDER_CPP, RENDER_TESTS, GateCase, cases, without
from native_gate.receipts import read_json
from native_gate.timings import remember


class Suites(GateCase):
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

    def test_one_slow_run_does_not_cut_a_suite_into_more_parts(self):
        suite, usual = "classes/Vulkan-renderer.json", {"G.One": 70, "G.Two": 65, "G.Three": 60, "G.Four": 27, "G.Five": 22, "G.New": 4}
        slow = {name: 4 * seconds for name, seconds in usual.items()}
        self.fixture.append(RENDER_CPP, "int more = 1;\n")
        self.build()

        def parts(*runs):
            with self.fixture.inside():
                for run in runs:
                    remember({suite: run})
            return [step.name for part in self.fixture.plan().parts for step in part.steps if step.name.startswith("Vulkan renderer ")]

        self.cache(suite, usual)
        self.cache(f"recent/{suite}", {})
        before = parts(*[usual] * 5)
        self.assertCountEqual(parts(slow), before)
        self.assertEqual(read_json(self.fixture.times / suite), usual, "a gate of an older branch reads this file")
        self.assertGreater(len(parts(slow, slow)), len(before))

    def test_the_native_tests_are_three_steps_beside_each_other(self):
        self.fixture.append(RENDER_CPP, "int beside = 1;\n")
        self.cache("timings.json", {name: 100 for name in NATIVE_TESTS})
        self.build()
        parts = [part for part in self.fixture.plan().parts if part.name.startswith("native-tests")]
        self.assertEqual([len(part.steps) for part in parts], [1, 1, 1])
        self.assertFalse({part.name for part in parts} & {need for part in parts for need in part.needs})
        run = self.fixture.gate(*HERE, *without("native-tests"))
        self.assertLessEqual(NATIVE_TESTS, run.states("passed"), run.output)
        # The fixture runs one part after another.
        self.assertEqual({moment["parts"] for name in NATIVE_TESTS for moment in run.steps[name]["machine"]}, {1})
        calls = self.fixture.called("ctest")
        # Both parts without a driver run the two cases that every roster asks for.
        self.assertEqual({name: run.steps[name]["data"]["tests"] for name in NATIVE_TESTS},
                         {"native tests": 3, "native tests of worlddata": 3, "native tests on Vulkan": 1})
        self.assertEqual({call[call.index("-j") + 1] for call in calls}, {"4"})
        self.assertEqual(len({call[call.index("--test-dir") + 1] for call in calls}), 3, "CTest writes where it starts")


if __name__ == "__main__":
    unittest.main()
