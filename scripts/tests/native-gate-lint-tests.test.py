"""Check on a small branch that the native gate runs the Python tests of the native scripts that a change reaches."""

import unittest

from native_gate_fixture import HERE, GateCase, without
from required_test_lists import REQUIRED


class LintTests(GateCase):
    def test_a_changed_list_runs_the_tests_of_the_native_scripts_before_everything_expensive(self):
        self.fixture.append(REQUIRED, "# FAULT lists\n")
        self.fixture.commit("change a list")
        for final in ((), ("--final",)):
            with self.subTest(final=final):
                run = self.fixture.gate(*final, "--base", "HEAD~1")
                self.assertEqual((run.code, run.states("failed")), (1, {"test_lists"}), run.output)
                self.assertIn("native tests", run.states("not run"))
                self.assertRegex("\n".join(run.summary["left to Product CI"]), "test_native_handoff.*: Test: native-lint")
        self.fixture.replace(REQUIRED, "# FAULT lists", "# Other lists")
        self.assertIn("test_lists", self.fixture.gate(*HERE, *without("checks")).states("passed"))
        self.assertNotIn("test_lists", self.listed(*HERE, *without("checks")))
        self.fixture.append(REQUIRED, "# more\n")
        self.assertEqual("changed files", self.listed(*HERE, *without("checks")).get("test_lists"))


if __name__ == "__main__":
    unittest.main()
