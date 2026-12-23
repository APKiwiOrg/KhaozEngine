import copy
import hashlib
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

from compare_receipts import compare, profile_rid, qualify

WINDOW_SYSTEMS = {"Win32": (1, "VK_KHR_win32_surface"), "X11": (2, "VK_KHR_xlib_surface"),
                  "Wayland": (3, "VK_KHR_wayland_surface")}


def frame(generation, phase, width, height, vsync, rgba):
    return {"phase": phase, "width": width, "height": height, "vsync": vsync,
            "present": "accepted", "driverResult": 0, "presentMode": 2, "supportedPresentModes": [2],
            "generation": generation, "rowPitch": width * 4, "order": "BGRA", "rgba": rgba,
            "digest": hashlib.sha256(bytes.fromhex(rgba) * (width * height)).hexdigest(), "uniform": True}


def receipt(provider, host="silk"):
    row = {
        "provider": provider,
        "actualProvider": provider,
        "pinned": True,
        "windowKind": "X11",
        "windowHandleTag": 2,
        "windowHost": host,
        "windowRoute": "platform-window" if (host, provider) == ("sdl", "cpp") else "borrowed-handles",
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
            frame(1, "initial", 320, 240, True, "ff0000ff"),
            frame(2, "resized", 480, 360, True, "0000ffff"),
            frame(3, "restored", 320, 240, True, "ff0000ff"),
            frame(4, "immediate", 320, 240, False, "0000ffff"),
        ],
    }
    if host == "sdl":
        row.update(windowGone=True, lastPresent={"presents": 1, "driverResult": 0, "submissionFinished": True},
                   closingWork={"finishedAtClose": False, "closeMilliseconds": 250.5})
        shared = ("actualProvider", "pinned", "windowKind", "windowHandleTag", "windowHost", "windowRoute",
                  "windowGone", "lastPresent", "closingWork", "closed", "validation")
        row["successor"] = copy.deepcopy({key: row[key] for key in shared})
        row["successor"]["frames"] = [frame(1, "successor", 320, 240, True, "0000ffff")]
        if provider == "cpp":
            row["generationCosts"] = [{"step": step, "generations": int(step != "idle"), "frames": 30}
                                      for step in ("initial", "resized", "restored", "idle", "immediate")]
    return row


def on_profile(row, profile, kind):
    """Move a receipt to another profile, with the step its window system adds."""
    tag, extension = WINDOW_SYSTEMS[kind]
    row.update(profile=profile, driverId=10 if profile.endswith("swiftshader") else 13)
    row["loadedNative"]["rid"] = profile_rid(profile, kind)
    row["instanceFeatures"]["surfaceExtension"] = extension
    for window in filter(None, (row, row.get("successor"))):
        window.update(windowKind=kind, windowHandleTag=tag)
    if kind == "Win32":
        row.update(minimize="observed", minimizeObservation={"width": 0, "height": 0, "renderSuppressed": True})
        row["frames"].append(frame(5, "unminimized", 320, 240, False, "ff0000ff"))
        if "generationCosts" in row:
            row["generationCosts"].append({"step": "unminimized", "generations": 1, "frames": 30})
    return row


def run_record(row):
    expected = copy.deepcopy({key: row[key] for key in
                              ("commit", "nativeInputs", "abi", "profile", "session", "os", "compositor", "artifacts")})
    return dict(expected, stage=stage(expected, "linux-arm64"))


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
        self.expected = run_record(self.control)

    def check(self, candidate):
        return compare(self.control, candidate, "linux-arm64-x11", "X11", False, self.expected, "silk")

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
        for row in (self.control, self.candidate):
            on_profile(row, "win32-lavapipe", "Win32")
        self.expected.update(profile="win32-lavapipe", stage=stage(self.expected, "win-x64"))

        def check(candidate):
            return compare(self.control, candidate, "win32-lavapipe", "Win32", True, self.expected, "silk")

        self.assertEqual(check(self.candidate), [])
        sized = dict(self.candidate, minimizeObservation={"width": 320, "height": 240, "renderSuppressed": True})
        self.assertEqual(check(sized), [])
        missing_minimize = dict(self.candidate, minimizeObservation=None)
        self.assertEqual(check(missing_minimize), ["cpp:minimize"])
        missing_restore = dict(self.candidate, frames=self.candidate["frames"][:-1])
        self.assertEqual(check(missing_restore), ["cpp:transition:unminimized"])

    def test_same_wrong_identity_fails_even_when_both_providers_agree(self):
        for key, value in (("commit", "e" * 40), ("nativeInputs", "3" * 40), ("abi", 20),
                           ("artifacts", dict(self.control["artifacts"], native="c" * 64)),
                           ("loadedNative", dict(self.control["loadedNative"], sha256="c" * 64))):
            with self.subTest(field=key):
                managed, cpp = (dict(row, **{key: value}) for row in (self.control, self.candidate))
                self.assertIn("managed:inputs", compare(managed, cpp, "linux-arm64-x11", "X11", False, self.expected, "silk"))
                self.assertIn("cpp:inputs", compare(managed, cpp, "linux-arm64-x11", "X11", False, self.expected, "silk"))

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
                failures = compare(managed, cpp, "linux-arm64-x11", "X11", False, self.expected, "silk")
                self.assertIn(f"{provider}:resized", failures)
                self.assertIn(f"{other}:validation", failures)


class SdlHostTests(unittest.TestCase):
    def setUp(self):
        self.pair = {provider: receipt(provider, "sdl") for provider in ("managed", "cpp")}
        self.expected = run_record(self.pair["managed"])

    def check(self, host="sdl"):
        return compare(self.pair["managed"], self.pair["cpp"], "linux-arm64-x11", "X11", False, self.expected, host)

    def assert_each_breaks(self, provider, target, cases):
        """Break one fact at a time and require exactly the named refusal."""
        for rule, key, value in cases:
            with self.subTest(provider=provider, rule=rule, field=key, value=value):
                self.assertEqual(self.check(), [])
                with patch.dict(target, {key: value}):
                    self.assertEqual(self.check(), [f"{provider}:{rule}"])

    def test_a_pair_qualifies_only_on_the_host_it_ran_on(self):
        self.assertEqual(self.check(), [])
        self.assertEqual(self.check("silk"), ["managed:window-host", "cpp:window-host", "cpp:window-route"])
        silk = [receipt(provider) for provider in ("managed", "cpp")]
        self.assertEqual(compare(*silk, "linux-arm64-x11", "X11", False, self.expected, "silk"), [])
        failures = compare(*silk, "linux-arm64-x11", "X11", False, self.expected, "sdl")
        for refusal in ("managed:window-host", "cpp:window-host", "cpp:window-route", "cpp:successor"):
            self.assertIn(refusal, failures)

    def test_a_replay_names_the_host_it_checks(self):
        with tempfile.TemporaryDirectory() as folder:
            files = [Path(folder) / name for name in ("managed.json", "cpp.json", "expected.json")]
            for path, row in zip(files, (*self.pair.values(), self.expected), strict=True):
                path.write_text(json.dumps(row), encoding="utf-8")
            command = [sys.executable, "-B", Path(__file__).with_name("compare_receipts.py"), "linux-arm64-x11", "X11", *files]
            exits = {host: subprocess.run([*command, *host], capture_output=True).returncode
                     for host in (("--host", "sdl"), ("--host", "silk"), ())}
        self.assertEqual({("--host", "sdl"): 0, ("--host", "silk"): 1, (): 2}, exits)

    def test_host_and_route_come_from_the_receipt(self):
        for provider, wrong_route in (("managed", "platform-window"), ("cpp", "borrowed-handles")):
            cases = [("window-host", "windowHost", "silk"), ("window-host", "windowHost", None),
                     ("window-route", "windowRoute", wrong_route), ("window-route", "windowRoute", None)]
            self.assert_each_breaks(provider, self.pair[provider], cases)

    def test_close_starts_with_unfinished_work_and_leaves_no_window(self):
        cases = [("window-gone", "windowGone", False), ("window-gone", "windowGone", None),
                 ("last-present", "lastPresent", None),
                 ("last-present", "lastPresent", {"presents": 0, "driverResult": 0}),
                 ("last-present", "lastPresent", {"presents": 1, "driverResult": -1000001004}),
                 ("pending-close", "closingWork", None), ("pending-close", "closingWork", {}),
                 ("pending-close", "closingWork", {"finishedAtClose": None}),
                 ("pending-close", "closingWork", {"finishedAtClose": True})]
        for provider, row in self.pair.items():
            self.assert_each_breaks(provider, row, cases)
            row["lastPresent"]["submissionFinished"] = False
            self.assertEqual(self.check(), [])

    def test_a_fresh_window_must_present_and_close(self):
        for provider, row in self.pair.items():
            self.assert_each_breaks(provider, row, [("successor", "successor", None)])
            window = row["successor"]
            dirty = dict(window["validation"], errors=1)
            self.assert_each_breaks(provider, window, [
                ("successor:provider", "pinned", False), ("successor:window", "windowKind", "Wayland"),
                ("successor:window-host", "windowHost", "silk"), ("successor:validation", "validation", dirty),
                ("successor:close", "closed", False), ("successor:window-gone", "windowGone", False),
                ("successor:last-present", "lastPresent", None),
                ("successor:pending-close", "closingWork", {"finishedAtClose": True}),
                ("successor:roster", "frames", [])])
            self.assert_each_breaks(provider, window["frames"][0], [
                ("successor:capture", "digest", "c" * 64), ("successor:present", "present", "missing"),
                ("successor:transition", "width", 480), ("successor:generation", "generation", 0)])

    def test_each_step_costs_what_the_lease_promises(self):
        costs = {row["step"]: row for row in self.pair["cpp"]["generationCosts"]}
        for step, row in costs.items():
            refused = {"idle": [1], "immediate": [0, 2]}.get(step, [0, 3])
            cases = [("generations", value) for value in (*refused, None)] + [("frames", 29)]
            self.assert_each_breaks("cpp", row, [(f"generation-cost:{step}", key, value) for key, value in cases])
        self.assert_each_breaks("cpp", self.pair["cpp"], [
            ("generation-costs", "generationCosts", value) for value in (None, list(costs.values())[:-1])])
        for step in ("initial", "resized", "restored"):
            costs[step]["generations"] = 2
        self.assertEqual(self.check(), [])

    def test_win32_restore_from_minimized_has_its_own_cost(self):
        for row in self.pair.values():
            on_profile(row, "win32-lavapipe", "Win32")
        costs = self.pair["cpp"]["generationCosts"]
        unminimized = costs.pop()
        self.expected.update(profile="win32-lavapipe", stage=stage(self.expected, "win-x64"))

        def check():
            return compare(self.pair["managed"], self.pair["cpp"], "win32-lavapipe", "Win32", True, self.expected, "sdl")

        self.assertEqual(check(), ["cpp:generation-costs"])
        costs.append(unminimized)
        self.assertEqual(check(), [])
        for provider, row in self.pair.items():
            observed = row["minimizeObservation"]
            for key in ("width", "height"):
                with self.subTest(provider=provider, dimension=key):
                    row["minimizeObservation"] = dict(observed, **{key: 1})
                    self.assertEqual(check(), [f"{provider}:minimize"])
            row["minimizeObservation"] = observed

    def test_a_profile_needs_both_pairs(self):
        rows = {(host, provider): receipt(provider, host) for host in ("silk", "sdl") for provider in ("managed", "cpp")}

        def failures():
            return qualify(lambda host, provider: rows[host, provider], "linux-arm64-x11", "X11", self.expected)

        self.assertEqual(failures(), {"silk": [], "sdl": []})
        for key in rows:
            for broken in ({"provider": key[1], "error": {"operation": "open", "type": "missing-receipt"}},
                           dict(rows[key], processExit="timeout")):
                with self.subTest(run=key, broken=broken.get("processExit")):
                    whole, rows[key] = rows[key], broken
                    result = failures()
                    self.assertTrue(result.pop(key[0]))
                    self.assertEqual(list(result.values()), [[]])
                    rows[key] = whole


if __name__ == "__main__":
    unittest.main()
