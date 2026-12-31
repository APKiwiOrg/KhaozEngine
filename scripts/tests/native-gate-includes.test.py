"""Check that a final run with precompiled headers asks Product CI for the include check, and when it needs none."""

import unittest

from native_gate_fixture import RENDER_CPP, GateCase, hosted_job, hosted_run
from native_gate.gate import Gate, Options
from native_gate.planner import Planner


class Includes(GateCase):
    def test_a_second_final_run_asks_again_and_runs_no_step(self):
        self.fixture.append(RENDER_CPP, "int more = 1;\n")
        self.fixture.commit("native")
        head = self.fixture.git("rev-parse", "HEAD")
        for conclusion, code, state in (("no run", 4, "open"), (None, 4, "open"), ("failure", 1, "red"), ("success", 0, "green")):
            with self.subTest(conclusion):
                self.fixture.product_ci(*([] if conclusion == "no run" else [hosted_run(head, [hosted_job(conclusion)])]))
                run = self.fixture.gate("--final")
                self.assertEqual((run.code, (run.summary["include check"] or {}).get("state")), (code, state), run.output)
                self.assertIn(run.summary["include check"]["address"], run.output)
                ran = [tool for tool in ("cmake", "ctest", "dotnet") if self.fixture.called(tool)]
                self.assertEqual(bool(ran), conclusion == "no run", f"the steps of a later run: {ran}")

    def test_only_a_final_run_with_the_headers_needs_it_after_a_change_of_native_files(self):
        mac, linux = "osx-arm64", "linux-x64"
        for path, host, final, environment, needed in (
                (RENDER_CPP, mac, True, {}, True), ("native/CMakeLists.txt", mac, True, {}, True),
                ("KhaozEngine.Plain/Plain.cs", mac, True, {}, False), ("scripts/native_gate/steps.py", mac, True, {}, False),
                ("docs/notes.md", mac, True, {}, False), (RENDER_CPP, mac, False, {}, False), (RENDER_CPP, linux, True, {}, False),
                (RENDER_CPP, mac, True, {"GITHUB_ACTIONS": "true"}, False)):
            with self.subTest(path, host=host, final=final, **environment):
                self.fixture.rid = host
                self.addCleanup(setattr, self.fixture, "rid", mac)
                self.fixture.append(path, "\n")
                with self.fixture.inside(self.fixture.environment(**environment)):
                    gate = Gate(self.fixture.root, Options(base="HEAD", final=final), "plan")
                    self.assertEqual(Planner(gate).needs_include_check, needed)
                self.fixture.restore()


if __name__ == "__main__":
    unittest.main()
