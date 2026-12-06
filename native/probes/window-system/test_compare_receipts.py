import copy
import hashlib
import unittest

from compare_receipts import compare


def receipt(provider):
    return {
        "provider": provider,
        "actualProvider": provider,
        "pinned": True,
        "windowKind": "X11",
        "windowHandleTag": 2,
        "profile": "linux-arm64-x11",
        "session": "same-session",
        "commit": "f" * 40,
        "os": "Linux",
        "compositor": "Xvfb",
        "driverVersion": 1,
        "driverId": 13,
        "apiVersion": (1 << 22) | (3 << 12),
        "driverUuid": "fedcba9876543210" * 2,
        "deviceUuid": "0123456789abcdef" * 2,
        "abi": 22,
        "artifacts": dict.fromkeys(("smoke", "native", "loader", "icd", "icdManifest", "validation",
                                    "validationManifest", "vulkanManaged", "windowing"),
                                   "a" * 64),
        "validation": {"mode": "Sync", "layer": "VK_LAYER_KHRONOS_validation", "closed": True, "errors": 0},
        "graphicsQueue": 0,
        "presentQueue": 0,
        "closed": True,
        "minimize": "unavailable-in-session",
        "error": None,
        "frames": [
            {"phase": phase, "width": width, "height": height, "vsync": vsync,
             "present": "accepted", "driverResult": 0, "presentMode": 2, "generation": generation, "rowPitch": width * 4, "order": "BGRA", "rgba": rgba,
             "digest": hashlib.sha256(bytes.fromhex(rgba) * (width * height)).hexdigest(), "uniform": True}
            for generation, phase, width, height, vsync, rgba in [
                (1, "initial", 320, 240, True, "ff0000ff"),
                (2, "resized", 480, 360, True, "0000ffff"),
                (3, "restored", 320, 240, True, "ff0000ff"),
                (4, "immediate", 320, 240, False, "0000ffff")]
        ],
    }


class ComparisonTests(unittest.TestCase):
    def setUp(self):
        self.control = receipt("managed")
        self.candidate = receipt("cpp")

    def check(self, candidate):
        return compare(self.control, candidate, "linux-arm64-x11", "X11", False)

    def test_matched_comparison_accepts_different_native_row_padding(self):
        self.candidate["frames"][0]["rowPitch"] += 32
        self.assertEqual(self.check(self.candidate), [])

    def test_broken_receipts_fail_the_named_contract(self):
        cases = {
            "inputs": [("session", "different"), ("driverVersion", 2), ("deviceUuid", "d" * 32),
                       ("abi", 23), ("artifacts", {"smoke": "e" * 64}),
                       ("compositor", "different"), ("os", "different"), ("driverUuid", "e" * 32),
                       ("driverId", 10), ("apiVersion", (1 << 22) | (2 << 12)),
                       ("commit", "e" * 40)],
            "provider": [("actualProvider", "managed"), ("pinned", False)],
            "window": [("windowKind", "Wayland"), ("profile", "linux-x64-x11"), ("windowHandleTag", 3)],
            "queues": [("presentQueue", -1), ("presentQueue", 1)],
            "validation": [("validation", dict(self.candidate["validation"], errors=1)),
                           ("validation", dict(self.candidate["validation"], closed=False)),
                           ("validation", dict(self.candidate["validation"], layer=None))],
            "close": [("closed", False)],
            "minimize": [("minimize", None)],
        }
        for rule, edits in cases.items():
            for key, value in edits:
                with self.subTest(rule=rule, field=key):
                    self.assertIn(f"cpp:{rule}", self.check(dict(self.candidate, **{key: value})))

    def test_capture_and_present_have_independent_witnesses(self):
        cases = [
            ("capture", "rowPitch", 12), ("capture", "order", "ARGB"),
            ("capture", "rgba", "00000000"), ("capture", "uniform", False),
            ("capture", "digest", "c" * 64), ("present", "present", "out-of-date"),
            ("present", "driverResult", -1000001004), ("mode", "presentMode", 1),
            ("transition", "width", 480), ("transition", "vsync", False),
            ("generation", "generation", 0), ("mode", "presentMode", 3),
        ]
        for rule, key, value in cases:
            with self.subTest(rule=rule, field=key):
                candidate = copy.deepcopy(self.candidate)
                candidate["frames"][0][key] = value
                self.assertIn(f"cpp:{rule}:initial", self.check(candidate))

    def test_missing_step_cannot_count_as_coverage(self):
        self.candidate["frames"].pop(1)
        self.assertIn("cpp:transition:resized", self.check(self.candidate))

    def test_one_frame_per_phase_in_transition_order(self):
        self.candidate["frames"].append(self.candidate["frames"][0])
        self.assertIn("cpp:roster", self.check(self.candidate))
        self.candidate["frames"].pop()
        self.candidate["frames"][:2] = reversed(self.candidate["frames"][:2])
        self.assertIn("cpp:order", self.check(self.candidate))

    def test_win32_requires_a_minimize_and_a_present_after_restore(self):
        for receipt in (self.control, self.candidate):
            receipt.update(profile="win32-lavapipe", windowKind="Win32", windowHandleTag=1, minimize="observed",
                           minimizeObservation={"width": 0, "height": 0, "renderSuppressed": True})
            receipt["frames"].append(dict(receipt["frames"][0], phase="unminimized", vsync=False, generation=5))

        self.assertEqual(compare(self.control, self.candidate, "win32-lavapipe", "Win32", True), [])
        missing_minimize = dict(self.candidate, minimizeObservation=None)
        self.assertEqual(compare(self.control, missing_minimize, "win32-lavapipe", "Win32", True), ["cpp:minimize"])
        missing_restore = dict(self.candidate, frames=self.candidate["frames"][:-1])
        self.assertEqual(compare(self.control, missing_restore, "win32-lavapipe", "Win32", True),
                         ["cpp:transition:unminimized"])

    def test_failure_ownership_uses_the_failing_operation(self):
        self.candidate["error"] = {"operation": "resized", "type": "Failure"}
        self.assertEqual(self.check(self.candidate), ["candidate-only:resized"])
        self.control["error"] = {"operation": "resized", "type": "Failure"}
        self.assertEqual(self.check(self.candidate), ["shared:resized"])
        self.control["error"]["operation"] = "open"
        self.assertEqual(self.check(self.candidate), ["managed:open", "cpp:resized"])


if __name__ == "__main__":
    unittest.main()
