"""Check on a small branch that the native gate runs the test classes of the repository's scripts, each in its own part."""

import unittest

from native_gate_fixture import (HERE, SCRIPT, TOOLING, TOOLING_DATA, TOOLING_VERIFY, TOOLING_VERIFY_DEPENDENCY,
                                 TOOLING_WORKFLOW, GateCase, cases)


class Scripts(GateCase):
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


if __name__ == "__main__":
    unittest.main()
