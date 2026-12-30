"""Check how the native gate divides the renderer suite into parts. No run here saves times, which would divide it anew."""

import unittest

from native_gate_fixture import METAL, SHARDED, GateCase
from native_gate.receipts import read_json

VULKAN_TIMES = "classes/Vulkan-renderer.json"


class Splits(GateCase):
    def setUp(self):
        super().setUp()
        self.cache("splits/Vulkan-renderer.json", None)
        self.fixture.append("KhaozEngine.Render3D/Scene.cs", "class More { }\n")

    def renderer_parts(self):
        plan = self.plan()
        steps = [step for part in plan.parts for step in part.steps if step.name.removeprefix("Vulkan renderer ").isdigit()]
        return sorted(steps, key=lambda step: int(step.name.rsplit(" ", 1)[1]))

    def test_suites_of_the_renderer_run_in_parts_that_leave_no_class_out(self):
        steps = self.renderer_parts()
        named = {name for step in steps for name in step.details.get("classes", ())}
        self.assertGreater(len(steps), 1)
        self.assertEqual(set(steps[-1].details["without"]), named)
        self.assertLessEqual(SHARDED | METAL, self.selected())

    def test_a_saved_split_renews_when_another_class_is_measured(self):
        weights = read_json(self.fixture.times / VULKAN_TIMES)
        old = [step.filter for step in self.renderer_parts()]
        self.cache(VULKAN_TIMES, weights | {"G.NewlyMeasured": 120})
        self.assertNotEqual([step.filter for step in self.renderer_parts()], old)

    def test_a_saved_split_renews_when_classes_outgrow_their_part(self):
        weights = read_json(self.fixture.times / VULKAN_TIMES)
        pair = next(step.details["classes"] for step in self.renderer_parts() if len(step.details.get("classes", ())) > 1)
        self.cache(VULKAN_TIMES, weights | dict.fromkeys(pair, 90))
        steps = self.renderer_parts()
        locations = {next((step.name for step in steps if name in step.details.get("classes", ())), steps[-1].name)
                     for name in pair}
        self.assertEqual(len(locations), len(pair))

    def test_a_saved_split_keeps_its_filters_on_a_busier_machine(self):
        weights = read_json(self.fixture.times / VULKAN_TIMES)
        old = [step.filter for step in self.renderer_parts()]
        self.cache(VULKAN_TIMES, {name: seconds * 1.4 for name, seconds in weights.items()})
        self.assertEqual([step.filter for step in self.renderer_parts()], old)


if __name__ == "__main__":
    unittest.main()
