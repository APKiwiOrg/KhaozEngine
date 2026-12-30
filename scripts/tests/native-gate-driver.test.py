"""Check on a small branch what the native gate leaves out and excuses for the Vulkan driver of a Mac, and nothing more."""

import json
import unittest

from native_gate_fixture import HERE, LISTS, RENDER_TESTS, VULKAN_TESTS, GateCase, without

FILE = "scripts/native-gate-moltenvk.json"


class Driver(GateCase):
    def gate(self, **groups):
        """Run the GPU suites with other groups in the lists, each named by its suite."""
        names = {"candidate": "Vulkan candidate", "renderer": "Vulkan renderer", "faults": "Vulkan renderer faults"}
        lists = [group for group in LISTS if group["suite"] not in [names[name] for name in groups]]
        self.fixture.write(FILE, json.dumps(lists + [{"suite": names[name], "reason": "none", **group} for name, group in groups.items()]))
        self.fixture.append(RENDER_TESTS, "class More { }\n")
        self.fixture.append(VULKAN_TESTS, "class More { }\n")
        return self.fixture.gate(*HERE, *without("gpu"))

    def only(self, run, steps):
        """The run failed in these steps alone, and each names its test."""
        self.assertEqual(run.states("failed"), steps.keys(), run.output)
        for step, name in steps.items():
            self.assertIn(name, run.steps[step]["reason"])

    def test_tests_that_the_driver_cannot_run_are_left_to_product_ci_and_a_known_failure_is_excused(self):
        run = self.gate()
        self.assertEqual(run.states("failed"), set(), run.output)
        self.assertEqual(run.steps["Vulkan candidate"]["data"]["tests"], 1)
        self.assertIn("2 rows of 1 tests in Vulkan candidate: no driver here", run.summary["left to Product CI"])
        self.assertIn("1 known failures", run.output)

    def test_a_left_out_name_that_no_test_has_fails_the_suite(self):
        self.only(self.gate(candidate={"absent": ["V.Absent.A", "V.Gone.A"]}), {"Vulkan candidate": "V.Gone.A"})

    def test_another_required_test_that_is_missing_still_fails_the_suite(self):
        self.fixture.replace(VULKAN_TESTS, "// test V.One.A ", "// test V.Other.A ")
        self.only(self.gate(), {"Vulkan candidate": "V.One.A"})

    def test_a_known_failure_is_excused_for_its_text_alone(self):
        self.only(self.gate(faults={"failures": {"F.Two.A": "golden 'two' regressed"}}), {"Vulkan renderer faults 2": "F.Two.A"})
        run = self.gate(faults={"failures": {"F.Two.A": ""}})
        self.assertEqual((run.code, run.steps), (2, {}), run.output)

    def test_a_known_failure_that_no_test_has_fails_the_suite(self):
        run = self.gate(faults={"failures": {"F.Two.A": "golden 'one' regressed", "F.Gone.A": "golden"}},
                        renderer={"failures": {"G.Gone.A": "golden"}})
        self.only(run, {"Vulkan renderer faults roster": "F.Gone.A", "Vulkan renderer roster": "G.Gone.A"})

    def test_a_known_failure_that_did_not_run_fails_the_suite(self):
        self.fixture.replace(RENDER_TESTS, "F.Two.A outcome=Failed", "F.Two.A outcome=NotExecuted")
        self.only(self.gate(), {"Vulkan renderer faults roster": "F.Two.A"})

    def test_a_known_failure_that_passes_is_named(self):
        run = self.gate(renderer={"failures": {"G.One.A": "golden"}})
        self.assertEqual((run.states("failed"), run.summary["known failures that did not fail"]), (set(), ["G.One.A"]), run.output)
        self.assertIn("G.One.A", run.output)

    def test_the_lists_name_suites_of_the_gate(self):
        self.fixture.write(FILE, json.dumps([{"suite": "Vulkan rendered", "reason": "none", "failures": {"G.One.A": "golden"}}]))
        self.fixture.append(RENDER_TESTS, "class More { }\n")
        run = self.fixture.gate(*HERE, *without("gpu"))
        self.assertEqual((run.code, run.steps), (2, {}), run.output)

    def test_another_host_has_no_lists(self):
        self.fixture.rid = "linux-x64"
        self.addCleanup(setattr, self.fixture, "rid", "osx-arm64")
        run = self.gate()
        self.assertEqual(run.states("failed"), {"Vulkan candidate", "Vulkan renderer faults 2"}, run.output)


if __name__ == "__main__":
    unittest.main()
