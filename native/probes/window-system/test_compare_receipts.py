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
        "nativeInputs": "1" * 40,
        "processExit": 0,
        "loadedNative": {"rid": "linux-arm64", "abi": 22, "sha256": "a" * 64},
        "instanceFeatures": {"apiVersion": (1 << 22) | (3 << 12),
                             "surfaceExtension": "VK_KHR_xlib_surface", "surface": True, "syncValidation": True},
        "deviceFeatures": {"swapchain": True, "dynamicRendering": True, "synchronization2": True,
                           "timelineSemaphore": True, "presentFence": "VK_KHR_swapchain_maintenance1"},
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
             "present": "accepted", "driverResult": 0, "presentMode": 2, "supportedPresentModes": [2], "generation": generation, "rowPitch": width * 4, "order": "BGRA", "rgba": rgba,
             "digest": hashlib.sha256(bytes.fromhex(rgba) * (width * height)).hexdigest(), "uniform": True}
            for generation, phase, width, height, vsync, rgba in [
                (1, "initial", 320, 240, True, "ff0000ff"),
                (2, "resized", 480, 360, True, "0000ffff"),
                (3, "restored", 320, 240, True, "ff0000ff"),
                (4, "immediate", 320, 240, False, "0000ffff")]
        ],
    }


def stage(expected, rid):
    source = {"commit": expected["commit"], "native_inputs": expected["nativeInputs"], "tree": "2" * 40}
    return {"rid": rid, "abi": expected["abi"], "sha256": expected["artifacts"]["native"], "size": 128,
            "producer": {"repository": "APKiwiOrg/KhaozEngine", "workflow": "product-ci.yml", "run": 13, "attempt": 1,
                         "rid_artifacts": {f"khaoz-native-stage-{rid}": {"id": 42, "sha256": "d" * 64}}},
            "consumer_source": source, "producer_source": source}


class ComparisonTests(unittest.TestCase):
    def setUp(self):
        self.control = receipt("managed")
        self.candidate = receipt("cpp")
        self.candidate["deviceFeatures"]["presentFence"] = "VK_EXT_swapchain_maintenance1"
        self.expected = {key: self.control[key] for key in
                         ("commit", "nativeInputs", "abi", "profile", "session", "os", "compositor", "artifacts")}
        self.expected = copy.deepcopy(self.expected)
        self.expected["stage"] = stage(self.expected, "linux-arm64")

    def check(self, candidate):
        return compare(self.control, candidate, "linux-arm64-x11", "X11", False, self.expected)

    def test_matched_comparison_accepts_different_native_row_padding(self):
        self.candidate["frames"][0]["rowPitch"] += 32
        self.assertEqual(self.check(self.candidate), [])

    def test_admitted_managed_queue_idle_fallback_cannot_qualify(self):
        self.assertEqual(self.check(self.candidate), [])
        self.control["deviceFeatures"]["presentFence"] = None
        self.assertEqual(self.check(self.candidate), ["managed:device-features"])

    def test_present_fence_witness_must_name_a_maintenance_extension(self):
        self.assertEqual(self.check(self.candidate), [])
        for provider in (self.control, self.candidate):
            with self.subTest(provider=provider["provider"]):
                features = provider["deviceFeatures"]
                witness = features["presentFence"]
                features["presentFence"] = "VK_KHR_swapchain"
                self.assertEqual(self.check(self.candidate), [f"{provider['provider']}:device-features"])
                features["presentFence"] = witness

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
            ("supported-modes", "supportedPresentModes", None),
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
        self.candidate["frames"][0].pop("phase")
        self.control["validation"]["errors"] = 1
        failures = self.check(self.candidate)
        self.assertIn("cpp:roster", failures)
        self.assertIn("managed:validation", failures)

    def test_win32_requires_a_minimize_and_a_present_after_restore(self):
        for receipt in (self.control, self.candidate):
            receipt.update(profile="win32-lavapipe", windowKind="Win32", windowHandleTag=1, minimize="observed",
                           minimizeObservation={"width": 0, "height": 0, "renderSuppressed": True})
            receipt["frames"].append(dict(receipt["frames"][0], phase="unminimized", vsync=False, generation=5))

        self.expected.update(profile="win32-lavapipe", stage=stage(self.expected, "win-x64"))
        for row in (self.control, self.candidate):
            row["loadedNative"]["rid"] = "win-x64"
            row["instanceFeatures"]["surfaceExtension"] = "VK_KHR_win32_surface"
        self.assertEqual(compare(self.control, self.candidate, "win32-lavapipe", "Win32", True, self.expected), [])
        missing_minimize = dict(self.candidate, minimizeObservation=None)
        self.assertEqual(compare(self.control, missing_minimize, "win32-lavapipe", "Win32", True, self.expected), ["cpp:minimize"])
        missing_restore = dict(self.candidate, frames=self.candidate["frames"][:-1])
        self.assertEqual(compare(self.control, missing_restore, "win32-lavapipe", "Win32", True, self.expected),
                         ["cpp:transition:unminimized"])

    def test_same_wrong_identity_fails_even_when_both_providers_agree(self):
        for key, value in (("commit", "e" * 40), ("nativeInputs", "3" * 40), ("abi", 20),
                           ("artifacts", dict(self.control["artifacts"], native="c" * 64)),
                           ("loadedNative", dict(self.control["loadedNative"], sha256="c" * 64))):
            with self.subTest(field=key):
                managed, cpp = (dict(row, **{key: value}) for row in (self.control, self.candidate))
                self.assertIn("managed:inputs", compare(managed, cpp, "linux-arm64-x11", "X11", False, self.expected))
                self.assertIn("cpp:inputs", compare(managed, cpp, "linux-arm64-x11", "X11", False, self.expected))

    def test_missing_or_mismatched_stage_cannot_qualify(self):
        verified_stage = self.expected["stage"]
        wrong_checkout = dict(verified_stage["consumer_source"], commit="e" * 40)
        for verified in (None, dict(verified_stage, sha256="b" * 64),
                         dict(verified_stage, consumer_source=wrong_checkout)):
            with self.subTest(verified=verified):
                self.expected["stage"] = verified
                self.assertEqual(self.check(self.candidate), ["harness:unverified-stage"])

    def test_required_feature_witnesses_are_independent(self):
        for group, key in (("instanceFeatures", "surface"), ("instanceFeatures", "syncValidation"),
                           ("instanceFeatures", "apiVersion"), ("instanceFeatures", "surfaceExtension"),
                           ("deviceFeatures", "timelineSemaphore"), ("deviceFeatures", "synchronization2"),
                           ("deviceFeatures", "dynamicRendering"), ("deviceFeatures", "swapchain")):
            with self.subTest(feature=key):
                row = dict(self.candidate, **{group: dict(self.candidate[group], **{key: False})})
                expected = "instance-features" if group == "instanceFeatures" else "device-features"
                self.assertIn(f"cpp:{expected}", self.check(row))

    def test_complete_timed_out_process_cannot_qualify(self):
        for exit_status in ("timeout", 1, False):
            with self.subTest(exit_status=exit_status):
                self.assertIn("cpp:process-exit", self.check(dict(self.candidate, processExit=exit_status)))

    def test_vsync_uses_each_available_rung(self):
        for modes, selected in (([2, 3, 1, 0], (3, 1)), ([2, 0], (2, 0))):
            with self.subTest(modes=modes):
                for row in (self.control, self.candidate):
                    for frame in row["frames"]:
                        frame.update(supportedPresentModes=modes, presentMode=selected[0 if frame["vsync"] else 1])
                self.assertEqual(self.check(self.candidate), [])
                for row in (self.control, self.candidate):
                    row["frames"][-1]["presentMode"] = 2
                self.assertIn("managed:mode:immediate", self.check(self.candidate))
                self.assertIn("cpp:mode:immediate", self.check(self.candidate))

    def test_failure_ownership_uses_the_failing_operation(self):
        failure = {"operation": "resized", "call": "vkQueuePresentKHR", "result": -4, "type": "VulkanResultException"}
        self.candidate.update(error=failure, processExit=1)
        self.assertIn("candidate-only:resized", self.check(self.candidate))
        self.control.update(error=failure, processExit=1)
        self.assertIn("shared:resized", self.check(self.candidate))
        for key, value in (("operation", "open"), ("call", "vkCreateSwapchainKHR"), ("result", -1)):
            with self.subTest(field=key):
                self.control["error"] = dict(failure, **{key: value})
                self.assertIn(f"managed:{self.control['error']['operation']}", self.check(self.candidate))
                self.assertIn("cpp:resized", self.check(self.candidate))
        self.control.update(error=failure, processExit="timeout")
        self.assertNotIn("shared:resized", self.check(self.candidate))
        self.control.update(processExit=1, driverUuid="e" * 32)
        self.assertNotIn("shared:resized", self.check(self.candidate))
        self.control.update(driverUuid=self.candidate["driverUuid"])
        self.expected["stage"] = None
        self.assertNotIn("shared:resized", self.check(self.candidate))

    def test_other_providers_validation_failure_survives_an_exception(self):
        for provider, other in (("managed", "cpp"), ("cpp", "managed")):
            with self.subTest(provider=provider):
                throwing, dirty = ({**row} for row in ((self.control, self.candidate) if provider == "managed"
                                                        else (self.candidate, self.control)))
                throwing.update(error={"operation": "resized"}, processExit=1)
                dirty.update(validation=dict(dirty["validation"], errors=1), processExit=1)
                managed, cpp = (throwing, dirty) if provider == "managed" else (dirty, throwing)
                failures = compare(managed, cpp, "linux-arm64-x11", "X11", False, self.expected)
                self.assertIn(f"{provider}:resized", failures)
                self.assertIn(f"{other}:validation", failures)


if __name__ == "__main__":
    unittest.main()
