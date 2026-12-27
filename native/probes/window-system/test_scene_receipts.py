import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

from scene_receipts import CAPTURES, FRAMES, HOSTS, RENDERERS, check_profiles, compare
from test_compare_receipts import on_profile, receipt, run_record, stage

PROFILE = "win32-lavapipe"
KIND = "Win32"


class SceneReceiptTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        self.runs = {}
        for host in HOSTS:
            for renderer in RENDERERS:
                row = on_profile(receipt("cpp", host), PROFILE, KIND)
                row.update(renderer=renderer, captures=[], sceneFrames=[])
                self.runs[host, renderer] = row
                for index in range(FRAMES):
                    width, height = (480, 320) if index < 60 else (600, 400)
                    row["sceneFrames"].append({
                        "index": index, "renderer": renderer, "previewRenderer": renderer,
                        "packetDigest": f"{index + 1:016x}", "width": width, "height": height,
                        "generation": 1 if index < 60 else 2, "drawable": True,
                        "presentAttempts": 1, "presents": 1, "presentResult": 0,
                    })
                    if index not in CAPTURES:
                        continue
                    path = self.pixels(host, renderer, index)
                    row["captures"].append({"index": index, "width": width, "height": height,
                                            "sourceFormat": "B8G8R8A8UNorm", "file": path.name})
                    stripe = b"".join(bytes((index, shade, 30, 255)) for shade in range(16))
                    path.write_bytes(stripe * (width * height // 16))
        self.expected = run_record(self.runs["silk", "managed"])
        self.expected["stage"] = stage(self.expected, "win-x64")
        self.native = self.runs["sdl", "native"]

    def pixels(self, host, renderer, index):
        return self.root / f"profile-scene-{PROFILE}-{host}-{renderer}-{index}.rgba"

    def check(self):
        for (host, renderer), row in self.runs.items():
            path = self.root / f"profile-scene-{PROFILE}-{host}-{renderer}.json"
            path.write_text(json.dumps(row), encoding="utf-8")
        return compare(self.root, PROFILE, KIND, self.expected)

    def test_all_four_runs_pair_each_capture(self):
        result = self.check()
        self.assertEqual(result["failures"], [])
        self.assertEqual(len(result["comparisons"]), 24)
        self.assertEqual({row["maxChannelDifference"] for row in result["comparisons"]}, {0})

    def test_run_identity_and_validation_must_match(self):
        cases = [
            ("renderer", "managed", "renderer"),
            ("windowHost", "silk", "window-host"),
            ("windowRoute", "borrowed-handles", "window-route"),
            ("validation", dict(self.native["validation"], errors=1), "validation"),
            ("processExit", 1, "run:process-exit"),
            ("processExit", "timeout", "run:process-exit"),
            ("error", {"operation": "scene", "type": "InvalidOperationException"}, "run:scene"),
            ("cleanupError", {"operation": "close"}, "cleanup"),
            ("deviceLoss", {"operation": "scene"}, "cleanup"),
            ("closed", False, "close"),
            ("windowGone", False, "close"),
            ("nativeInputs", "0" * 40, "inputs"),
            ("actualProvider", "managed", "provider"),
            ("pinned", False, "provider"),
            ("windowHandleTag", 0, "window"),
            ("deviceFeatures", dict(self.native["deviceFeatures"], dynamicRendering=False), "device-features"),
        ]
        for key, value, reason in cases:
            with self.subTest(field=key, value=value), patch.dict(self.native, {key: value}):
                self.assertEqual(self.check()["failures"], [f"sdl:native:{reason}"])
        self.runs["sdl", "native"] = {}
        self.assertEqual(self.check()["failures"], ["sdl:native:missing-receipt"])

    def test_each_draw_names_the_renderer_that_recorded_it(self):
        frame = self.native["sceneFrames"][41]
        for key, value, reason in (("renderer", "managed", "frame-renderer:41"),
                                   ("previewRenderer", "managed", "frame-renderer:41"),
                                   ("packetDigest", None, "packet:41"), ("height", 0, "extent:41"),
                                   ("index", 40, "frame-roster")):
            with self.subTest(field=key), patch.dict(frame, {key: value}):
                self.assertIn(f"sdl:native:{reason}", self.check()["failures"])
        for frame in self.native["sceneFrames"]:
            frame["renderer"] = frame["previewRenderer"] = "managed"
        self.native["renderer"] = "managed"
        result = self.check()
        self.assertIn("sdl:native:renderer", result["failures"])
        self.assertIn("sdl:native:frame-renderer:119", result["failures"])
        self.assertEqual({row["maxChannelDifference"] for row in result["comparisons"]}, {0})

    def test_a_capture_needs_the_resized_drawable_and_its_own_present(self):
        self.native["captures"].pop()
        self.assertEqual(self.check()["failures"], ["sdl:native:capture-roster", "sdl:native:missing-capture:115"])
        frame = self.native["sceneFrames"][85]
        for key, value in (("drawable", False), ("presents", 0), ("presentResult", -1000001004)):
            with self.subTest(field=key), patch.dict(frame, {key: value}):
                self.assertIn("sdl:native:capture-present:85", self.check()["failures"])
        with patch.dict(frame, width=480):
            self.assertIn("sdl:native:capture-extent:85", self.check()["failures"])
        for frame in self.native["sceneFrames"]:
            frame["generation"] = 1
        self.assertIn("sdl:native:resize-generation", self.check()["failures"])

    def test_a_capture_is_a_new_picture_in_a_known_format(self):
        capture = self.native["captures"][1]
        for key, value, reason in (("sourceFormat", "R16G16B16A16SFloat", "capture-format:45"),
                                   ("file", self.native["captures"][0]["file"], "capture-file:45")):
            with self.subTest(field=key), patch.dict(capture, {key: value}):
                self.assertEqual(self.check()["failures"], [f"sdl:native:{reason}"])
        original = self.pixels("sdl", "native", 45).read_bytes()
        self.pixels("sdl", "native", 45).write_bytes(original[:-4])
        self.assertEqual(self.check()["failures"], ["sdl:native:capture-size:45"])
        self.pixels("sdl", "native", 45).unlink()
        self.assertEqual(self.check()["failures"], ["sdl:native:capture-file:45"])
        for host in HOSTS:
            for renderer in RENDERERS:
                self.pixels(host, renderer, 45).write_bytes(self.pixels(host, renderer, 40).read_bytes())
        self.assertEqual(self.check()["failures"], [f"{host}:{renderer}:stale-capture:45"
                                                   for host in HOSTS for renderer in RENDERERS])

    def test_scenes_without_a_verified_stage_or_a_shared_driver_do_not_qualify(self):
        with patch.dict(self.native, driverVersion=self.native["driverVersion"] + 1):
            self.assertEqual(self.check()["failures"], ["sdl/managed:sdl/native:driver", "silk/native:sdl/native:driver"])
        self.expected["stage"] = None
        self.assertEqual(self.check()["failures"], ["unverified-stage"])

    def test_equal_pixels_with_different_packets_do_not_pair(self):
        self.native["sceneFrames"][85]["packetDigest"] = "1" * 16
        result = self.check()
        self.assertEqual(result["failures"], ["sdl/managed:sdl/native:packet:85", "silk/native:sdl/native:packet:85"])
        self.assertFalse(any(row["index"] == 85 and row["pair"].endswith("sdl/native") for row in result["comparisons"]))

    def test_a_picture_with_only_the_hud_does_not_show_the_scene(self):
        width, height = CAPTURES[40]
        original = self.pixels("sdl", "native", 40).read_bytes()
        overlay = original[:width * 4 * (height // 4)]
        pixels = overlay + bytes((0, 0, 0, 255)) * (width * height - len(overlay) // 4)
        for host in HOSTS:
            for renderer in RENDERERS:
                self.pixels(host, renderer, 40).write_bytes(pixels)
        self.assertEqual(self.check()["failures"], [f"{host}:{renderer}:scene:40"
                                                   for host in HOSTS for renderer in RENDERERS])

    def test_paired_bar_gates_delta_and_population_independently(self):
        path = self.pixels("sdl", "native", 40)
        original = path.read_bytes()
        allowed = len(original) // 4000
        for delta, count, succeeds in ((2, allowed, True), (2, allowed + 1, False), (3, 1, False)):
            with self.subTest(delta=delta, pixels=count):
                modified = bytearray(original)
                modified[:count * 4:4] = bytes([original[0] + delta]) * count
                path.write_bytes(modified)
                expected = [] if succeeds else ["sdl/managed:sdl/native:pixels:40", "silk/native:sdl/native:pixels:40"]
                self.assertEqual(self.check()["failures"], expected)

    def test_every_scene_profile_of_the_system_is_required(self):
        def write(profile, **change):
            path = self.root / f"profile-scene-{profile}-comparison.json"
            path.write_text(json.dumps(dict(report, profile=profile) | change), encoding="utf-8")

        report = self.check()
        self.assertEqual(check_profiles(self.root, "win-x64"), ["win32-lavapipe:missing-profile"])
        write(PROFILE)
        self.assertEqual(check_profiles(self.root, "win-x64"), [])
        write("linux-x64-x11")
        self.assertEqual(check_profiles(self.root, "linux-x64"), ["linux-x64-wayland:missing-profile"])
        write("linux-x64-wayland")
        self.assertEqual(check_profiles(self.root, "linux-x64"), [])
        for change, reason in ((dict(failures=["unverified-stage"]), "failed"),
                               (dict(comparisons=report["comparisons"][1:]), "incomplete-profile")):
            write("linux-x64-wayland", **change)
            self.assertEqual(check_profiles(self.root, "linux-x64"), [f"linux-x64-wayland:{reason}"])
