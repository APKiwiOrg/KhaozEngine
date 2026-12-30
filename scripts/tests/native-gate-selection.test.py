"""Check on a small branch what a change makes a working run of the native gate build, run and lint."""

import unittest

from pathlib import Path

from native_gate_fixture import (DOCUMENTS, HERE, METAL, ON_NATIVE, ORDINARY, OTHER_SCRIPT, SCRIPT as TOOLING_SCRIPT,
                                 SHARDED, SUITES, TOOLING, GateCase, cases, lint, without)
from required_test_lists import DATA_FILES, MODULES, REQUIRED, SCRIPT
from native_gate.receipts import read_json
from native_gate.rosters import read_results

VULKAN_TIMES = "classes/Vulkan-renderer.json"


class Selection(GateCase):
    def setUp(self):
        super().setUp()
        self.cache("splits/Vulkan-renderer.json", None)

    def test_a_native_source_selects_every_suite_that_loads_the_library(self):
        self.fixture.append("native/src/gpu/gpu.cpp", "int more = 1;\n")
        self.assertEqual(self.selected(), {
            *lint("src/gpu/gpu.cpp"), "managed build 1", *DOCUMENTS, *ON_NATIVE, *SUITES} - {"Plain.Tests ordinary"})

    def test_checks_guards_and_lint_come_before_everything_else(self):
        self.fixture.append("native/src/gpu/gpu.cpp", "int more = 1;\n")
        for final, early in ((False, {"checks", "lint"}), (True, {"checks", "guards", "lint"})):
            with self.subTest(final=final):
                self.build(final)
                parts = {part.name: part for part in self.fixture.plan(final=final).parts}
                kind = {name: name.rstrip("-0123456789") for name in parts}
                first = {name for name in parts if kind[name] in early}
                self.assertEqual({kind[name] for name in first}, early)
                self.assertLessEqual({"native-tests", "managed-build", "gpu"}, set(kind.values()))
                for name, part in parts.items():
                    self.assertEqual(first.intersection(part.needs), set() if name in first else first, name)
                self.assertFalse([part.name for part in self.fixture.plan(final=final, go_on="the library is the same").parts
                                  if first.intersection(part.needs)])

    def test_a_native_area_that_few_tests_reach_selects_those(self):
        loads = {*ORDINARY, "Physics.Tests native"} - {"Plain.Tests ordinary"}
        for source, suites in (("audio/audio.cpp", {"Audio.Tests ordinary"}), ("physics/world.cpp", loads)):
            self.fixture.append(f"native/src/{source}", "int more = 1;\n")
            self.assertEqual(self.selected() & SUITES, suites)
            self.fixture.restore()
        self.fixture.append("native/tests/test_render.cpp", "int more = 1;\n")
        self.assertEqual(self.selected() & SUITES, set())

    def test_a_changed_header_is_linted_through_one_source(self):
        self.fixture.append("native/src/render/render.hpp", "// A comment.\n")
        plan = self.plan()
        self.assertEqual({step.name for part in plan.parts for step in part.steps if step.name.startswith("tidy")}, lint("tests/test_render.cpp"))
        self.assertIn("lint of 10 other sources: Test: native-tidy", plan.notes.hosted)

    def test_a_managed_file_selects_the_tests_of_its_users(self):
        self.fixture.append("KhaozEngine.Plain/Plain.cs", "class More { }\n")
        self.assertEqual(self.selected(), {"managed build 1", "Plain.Tests ordinary", *DOCUMENTS})
        self.fixture.restore()
        self.fixture.append("native/managed/KhaozNative.Render.g.cs", "// changed\n")
        self.assertEqual(self.selected() & SUITES, SUITES - {"Plain.Tests ordinary"})

    def test_required_names_selects_working_sources_and_holds_every_roster_input(self):
        source = "KhaozEngine.Plain.Tests/Tests.cs"
        self.fixture.append(source, "// Changed test.\n")
        run = self.fixture.gate(*without("checks"), *HERE)
        self.assertIn("required test names", run.states("passed"), run.output)
        listed = self.listed(*without("checks"), *HERE)
        self.assertNotIn("required test names", listed)
        for path in (source, REQUIRED, SCRIPT, *DATA_FILES, *MODULES):
            with self.subTest(path=path):
                file = self.fixture.root / path
                previous = file.read_bytes() if file.exists() else None
                self.fixture.append(path, "\n")
                try:
                    listed = self.listed(*without("checks"), *HERE)
                    self.assertEqual("changed files", listed.get("required test names"))
                finally:
                    if previous is None:
                        file.unlink()
                    else:
                        file.write_bytes(previous)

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

    def test_a_wide_change_keeps_the_changed_tests_and_the_shortest_within_the_budget(self):
        self.cache("timings.json", {"Audio.Tests ordinary": 500, "Tests ordinary": 300, "Physics.Tests ordinary": 100, "Physics.Tests native": 100})
        self.fixture.append("native/src/gpu/gpu.cpp", "int more = 1;\n")
        self.fixture.append("KhaozEngine.Audio.Tests/Tests.cs", "// More.\n")
        plan = self.plan()
        steps = {step.name for part in plan.parts for step in part.steps} | {step.name for step, _ in plan.unchanged}
        self.assertEqual(steps & SUITES, SUITES - {"Plain.Tests ordinary", "Tests ordinary"})
        self.assertRegex("\n".join(plan.notes.hosted), r"the tests of 1 managed projects, .*, KhaozEngine\.Tests: Test: product")

    def test_a_change_that_no_suite_builds_is_left_to_product_ci(self):
        # A file that Git ran nothing for before counts by its mode as well.
        (self.fixture.root / "scripts/example.sh").chmod(0o755)
        self.assertEqual(self.listed(*HERE).keys(), DOCUMENTS)
        self.fixture.append("KhaozEngine.Updates.Tool/Tool.cs", "class More { }\n")
        run = self.fixture.gate("--list", *HERE)
        self.assertRegex(run.output, r"the compile of 1 projects .*: Linux x64 product\n  the tests of the repository's scripts: ")

    def script_cases(self, run):
        evidence = (self.fixture.root / Path(step["log"]).with_suffix("") / "results.trx"
                    for step in run.steps.values() if "log" in step)
        return {result.name for path in evidence if path.is_file() for result in read_results(path)[1]
                if result.owner and result.owner.startswith("Tooling.") and result.outcome == "Passed"}

    def test_script_runs_direct_and_interpolated_helper_cases_in_working_and_final_modes(self):
        self.fixture.append(TOOLING_SCRIPT, "# changed\n")
        self.fixture.commit("change a script")
        for args in ((), ("--final",)):
            with self.subTest(final=bool(args)):
                run = self.fixture.gate(*args, "--no-receipts")
                self.assertEqual(run.code, 0, run.output)
                self.assertEqual(self.script_cases(run), {"Tooling.Direct.Run", "Tooling.Indirect.Run"})

    def test_script_runs_an_inherited_test_under_its_concrete_name(self):
        self.fixture.write(f"{TOOLING}/Base.cs",
                           'namespace Tooling; abstract class Base<T> { string Script = "other-probe.pl"; '
                           '[Fact] public void Run() {} }\n')
        self.fixture.write(f"{TOOLING}/Derived.cs",
                           'namespace Tooling; abstract class Middle<T> : Base<T> {} '
                           'class Open<T> : Middle<T> {} class Concrete : Middle<int> {}\n'
                           + cases("Tooling.Concrete.Run"))
        self.fixture.commit("add inherited tests")
        self.fixture.append(OTHER_SCRIPT, "# changed\n")
        run = self.fixture.gate(*HERE)
        self.assertEqual(run.code, 0, run.output)
        self.assertEqual(self.script_cases(run), {"Tooling.Other.Run", "Tooling.Concrete.Run"})

    def test_tooling_project_change_selects_every_class_that_reaches_a_script(self):
        self.fixture.append(f"{TOOLING}/Fixture.cs", "// Changed fixture.\n")
        run = self.fixture.gate(*HERE)
        self.assertEqual(run.code, 0, run.output)
        self.assertEqual(self.script_cases(run), {"Tooling.Direct.Run", "Tooling.Indirect.Run", "Tooling.Other.Run"})

    def test_suites_of_the_renderer_run_in_parts_that_leave_no_class_out(self):
        self.fixture.append("KhaozEngine.Render3D/Scene.cs", "class More { }\n")
        steps = self.renderer_parts()
        named = {name for step in steps for name in step.details.get("classes", ())}
        self.assertGreater(len(steps), 1)
        self.assertEqual(set(steps[-1].details["without"]), named)
        self.assertLessEqual(SHARDED | METAL, self.selected())

    def renderer_parts(self):
        plan = self.plan()
        steps = [step for part in plan.parts for step in part.steps if step.name.removeprefix("Vulkan renderer ").isdigit()]
        return sorted(steps, key=lambda step: int(step.name.rsplit(" ", 1)[1]))

    def test_a_saved_split_renews_when_another_class_is_measured(self):
        self.fixture.append("KhaozEngine.Render3D/Scene.cs", "class More { }\n")
        weights = read_json(self.fixture.times / VULKAN_TIMES)
        old = [step.filter for step in self.renderer_parts()]
        self.cache(VULKAN_TIMES, weights | {"G.NewlyMeasured": 120})
        self.assertNotEqual([step.filter for step in self.renderer_parts()], old)

    def test_a_saved_split_renews_when_classes_outgrow_their_part(self):
        self.fixture.append("KhaozEngine.Render3D/Scene.cs", "class More { }\n")
        weights = read_json(self.fixture.times / VULKAN_TIMES)
        pair = next(step.details["classes"] for step in self.renderer_parts() if len(step.details.get("classes", ())) > 1)
        self.cache(VULKAN_TIMES, weights | dict.fromkeys(pair, 90))
        steps = self.renderer_parts()
        locations = {next((step.name for step in steps if name in step.details.get("classes", ())), steps[-1].name)
                     for name in pair}
        self.assertEqual(len(locations), len(pair))

    def test_a_saved_split_keeps_its_filters_on_a_busier_machine(self):
        self.fixture.append("KhaozEngine.Render3D/Scene.cs", "class More { }\n")
        weights = read_json(self.fixture.times / VULKAN_TIMES)
        old = [step.filter for step in self.renderer_parts()]
        self.cache(VULKAN_TIMES, {name: seconds * 1.4 for name, seconds in weights.items()})
        self.assertEqual([step.filter for step in self.renderer_parts()], old)


if __name__ == "__main__":
    unittest.main()
