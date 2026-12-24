import copy
import unittest

from compare_receipts import compare
from present_idle import check_present_idle
from test_compare_receipts import receipt, run_record


def step(phase, mode, width, height, generation, presents):
    return {"phase": phase, "mode": mode, "width": width, "height": height, "generation": generation,
            "presents": presents, "driverResult": 0}


def idle_receipt():
    row = receipt("cpp", "sdl")
    for key in ("frames", "lastPresent", "closingWork", "successor", "generationCosts"):
        del row[key]
    row["deviceFeatures"].update(presentFence=None, presentQueueIdle=True)
    row["presentIdle"] = [step("initial", "Windowed", 320, 240, 1, 8), step("resized", "Windowed", 480, 360, 2, 17),
                          step("fullscreen", "BorderlessFullscreen", 1280, 1024, 3, 26),
                          step("windowed", "Windowed", 480, 360, 4, 35)]
    return row


class PresentIdleTests(unittest.TestCase):
    def test_every_retired_swapchain_passes_on_the_queue_idle_route(self):
        self.assertEqual(list(check_present_idle(idle_receipt(), "X11")), [])

    def test_broken_receipts_fail_the_named_contract(self):
        def fenced(row): row["deviceFeatures"].update(presentFence="VK_KHR_swapchain_maintenance1", presentQueueIdle=False)
        def unreported(row): del row["deviceFeatures"]["presentQueueIdle"]
        def errors(row): row["validation"]["errors"] = 1
        def unclosed(row): row["closed"] = False
        def leaked(row): row["windowGone"] = False
        def managed(row): row["actualProvider"] = "managed"
        def silk(row): row["windowHost"] = "silk"
        def crashed(row): row.update(processExit=-11, error={"operation": "fullscreen", "type": "process-exit"})
        def shortened(row): row["presentIdle"].pop()
        def covered(row): row["presentIdle"][2].update(width=480, height=360)
        def reused(row): row["presentIdle"][1]["generation"] = 1
        def stalled(row): row["presentIdle"][3]["presents"] = 27
        def rejected(row): row["presentIdle"][3]["driverResult"] = -1000001004
        for change, expected in ((fenced, ["route"]), (unreported, ["route"]), (errors, ["validation"]),
                                 (unclosed, ["close"]), (leaked, ["close"]), (managed, ["provider"]), (silk, ["window"]),
                                 (crashed, ["fullscreen", "process-exit"]), (shortened, ["steps"]),
                                 (covered, ["transition:fullscreen"]), (reused, ["generation:resized"]),
                                 (stalled, ["present:windowed"]), (rejected, ["present:windowed"])):
            with self.subTest(change=change.__name__):
                row = idle_receipt()
                change(row)
                self.assertEqual(list(check_present_idle(row, "X11")), expected)

    def test_a_candidate_on_the_queue_idle_route_never_qualifies(self):
        control, candidate = receipt("managed", "sdl"), receipt("cpp", "sdl")
        expected = run_record(control)

        def paired(row):
            return compare(control, row, "linux-arm64-x11", "X11", False, expected, "sdl")

        self.assertEqual(paired(copy.deepcopy(candidate)), [])
        candidate["deviceFeatures"].update(presentFence=None, presentQueueIdle=True)
        self.assertEqual(paired(candidate), ["cpp:device-features"])


if __name__ == "__main__":
    unittest.main()
