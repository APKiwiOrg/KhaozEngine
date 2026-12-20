"""Exercise exact packaged window qualification decisions without opening a window."""

from copy import deepcopy
import hashlib
import json
from pathlib import Path
import shutil
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from ci_product_pr_routes import desktop_packed_window_matrix
from packed_gpu_assets import CellRefusal
from packed_gpu_window import PROFILES, check_window_receipt, read_window_receipt
from packed_gpu_window_launch import library_form, manifest_image

VERSION = "25.0.0"
DIGEST = "a" * 64


class WindowReceiptTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name).resolve()
        self.log = self.root / "window.log"
        self.log.write_text("", encoding="utf-8")

    def fixture(self, profile_name):
        profile = PROFILES[profile_name]
        metal = profile.kind == "Cocoa"
        windows = profile.kind == "Win32"
        swiftshader = profile_name == "win32-swiftshader"
        selector = "metal-native" if metal else "vulkan-native"
        api = "Metal" if metal else "Vulkan"
        backend = api + "Native"
        device = "CppMetalWindowDevice" if metal else "CppGpuWindowDevice"
        image = self.root / {"Cocoa": "libkhaoz_native.dylib", "Win32": "khaoz_native.dll"}.get(
            profile.kind, "libkhaoz_native.so")
        session_type = {"X11": "x11", "Wayland": "wayland"}.get(profile.kind)
        manifest_name = "swiftshader.json" if swiftshader else "lvp_icd.json"
        session = dict(launch="fresh-launch", sessionId=22, sessionType=session_type,
                       display=":99" if session_type == "x11" else None,
                       waylandDisplay=None, waylandRuntime=None, waylandSocket=None,
                       icdManifest=None if metal else str(self.root / manifest_name))
        if session_type == "wayland":
            session.update(waylandDisplay="ke-wsi", waylandRuntime=str(self.root), waylandSocket=str(self.root / "ke-wsi"))
        driver_name = "SwiftShader" if swiftshader else "llvmpipe"
        extension = "dll" if windows else "so"
        images = {} if metal else {
            role: {"path": str(self.root / f"{name}.{extension}"), "sha256": fill * 64}
            for role, name, fill in (("loader", "vulkan", "b"), ("driver", driver_name, "e" if swiftshader else "c"),
                                     ("validation", "validation", "d"))
        }
        instance_features = {"Cocoa": None, "Win32": 0x13, "X11": 0x15, "Wayland": 0x19}[profile.kind]

        def assembly(name):
            return {"assembly": f"{name}, Version={VERSION}.0, Culture=neutral, PublicKeyToken=null"}

        provider_assembly = f"KhaozEngine.Gpu.{api}"
        started = {
            "selectionSource": "EnvironmentOverride", "windowKind": profile.kind,
            "provider": assembly(provider_assembly) | {"type": f"{provider_assembly}.Internal.Cpp.Cpp{api}Provider"},
            "device": assembly(provider_assembly) | {"type": f"{provider_assembly}.Internal.Cpp.{device}"},
            "gpuAssembly": assembly("KhaozEngine.Gpu"), "nativeAssembly": assembly("KhaozEngine.Native"),
            "qualificationAssembly": assembly("KhaozEngine.Gpu.Qualification"),
            "windowingAssembly": assembly("KhaozEngine.Windowing"),
            "nativeModule": {"path": str(image), "sha256": DIGEST, "runtimeIdentifier": profile.rid,
                             "actualAbi": 29, "expectedAbi": 29},
            "adapter": {"nativeBackend": backend, "name": "Apple GPU" if metal else driver_name,
                        "completionFences": True, "software": not metal,
                        "vulkan": None if metal else {"adapterKey": "uuid:" + "e" * 32, "driver": driver_name,
                                                       "presentation": {"driverId": 10 if swiftshader else 13,
                                                                        "driverUuid": "f" * 32,
                                                                        "instanceFeatures": instance_features,
                                                                        "deviceFeatures": 0x1f}}},
            "validation": {"apiRequested": True, "apiArmed": True, "errorCount": None if metal else 0,
                           "requestedMode": None if metal else "Sync", "observedMode": None if metal else "Sync",
                           "deviceClass": "MTLDebugDevice" if metal else None},
        }
        frames = []
        for index, (phase, width, height, vsync, rgba) in enumerate((
                ("initial", 320, 240, True, "ff0000ff"), ("resized", 480, 360, False, "0000ffff"))):
            scale = 2 if metal else 1
            pixels = width * height * scale * scale
            frames.append({"logicalWidth": width, "logicalHeight": height,
                           "framebufferWidth": width * scale, "framebufferHeight": height * scale,
                           "requestedVsync": vsync, "appliedVsync": vsync,
                           "present": None if metal else {"mode": 2 if vsync else 1, "supportedModes": [1, 2],
                                                          "generation": index + 1, "attemptsBefore": index,
                                                          "attemptsAfter": index + 1, "driverResult": 0},
                           "screenshot": {"phase": phase, "width": width * scale, "height": height * scale,
                                          "uniform": True, "vsync": vsync, "rgba": rgba,
                                          "digest": hashlib.sha256(bytes.fromhex(rgba) * pixels).hexdigest()}})

        window = {"mode": "framework-dependent-jit", "session": deepcopy(session), "frames": frames,
                  "windowClosed": True, "deviceClosed": True, "linuxVulkan": deepcopy(images) if session_type else None,
                  "metalRegistryId": 5 if metal else None, "metalAppleFamily": 7 if metal else None,
                  "displayedPresentation": "pending-physical-witness" if metal else "queue-accepted"}
        runtime = {"packageVersion": VERSION, "architecture": "Arm64" if profile.rid.endswith("arm64") else "X64",
                   "os": "Fixture OS", "dynamicCodeSupported": True, "disposed": True, "window": window,
                   "windowsVulkan": deepcopy(images) if windows else None}
        return {"schema": 1, "pin": selector, "backend": backend, "runtimeMode": "JIT", "started": started,
                "packed": runtime}, (profile, session, images, VERSION, 29, image, DIGEST, self.log)

    def assert_refuses_changes(self, reason, changes, profile="linux-x64-x11"):
        receipt, expected = self.fixture(profile)
        check_window_receipt(receipt, 0, *expected)
        for path, value in changes:
            with self.subTest(path=path):
                altered = deepcopy(receipt)
                target = altered
                for key in path[:-1]:
                    target = target[key]
                target[path[-1]] = value
                with self.assertRaises(CellRefusal) as failure:
                    check_window_receipt(altered, 0, *expected)
                self.assertEqual(reason, failure.exception.reason)

    def test_missing_player_receipt_keeps_exit_and_log(self):
        receipt, expected = self.fixture("linux-x64-x11")
        path = self.root / "window.json"
        path.write_text(json.dumps(receipt), encoding="utf-8")
        check_window_receipt(read_window_receipt(path, 0, self.log), 0, *expected)
        path.unlink()
        with self.assertRaises(CellRefusal) as failure:
            read_window_receipt(path, 12, self.log)
        self.assertEqual("PLAYER_RECEIPT", failure.exception.reason)
        self.assertEqual({"scenario": "window", "exit": 12, "log": str(self.log)}, failure.exception.identifiers)

    def test_wrong_window_session(self):
        session = ("packed", "window", "session")
        self.assert_refuses_changes("WINDOW_SESSION", (
            (("started", "windowKind"), "Wayland"),
            (session + ("display",), ":100"),
            (session + ("icdManifest",), "other-icd.json"),
            (session + ("launch",), "previous-launch"),
        ))

    def test_provider_and_device_fallback(self):
        self.assert_refuses_changes("WRONG_PROVIDER", (
            (("started", "provider", "type"), "OtherProvider"),
            (("started", "provider", "type"), "KhaozEngine.Gpu.Vulkan.Internal.VulkanBackendProvider"),
            (("started", "device", "type"), "KhaozEngine.Gpu.Vulkan.Internal.Cpp.CppGpuDevice"),
        ))

    def test_other_driver(self):
        self.assert_refuses_changes("ADAPTER_IDENTITY", (
            (("started", "adapter", "vulkan", "presentation", "driverId"), 10),
        ))

    def test_other_loaded_icd(self):
        self.assert_refuses_changes("VULKAN_PROFILE", (
            (("packed", "window", "linuxVulkan", "driver", "sha256"), "f" * 64),
        ))

    def test_windows_profiles_require_their_own_software_adapter_and_module(self):
        for name, other, crossed_driver in (("win32-lavapipe", "win32-swiftshader", 10),
                                             ("win32-swiftshader", "win32-lavapipe", 13)):
            with self.subTest(profile=name):
                crossed, _ = self.fixture(other)
                self.assert_refuses_changes("WINDOW_SESSION", (
                    (("packed", "window", "session", "icdManifest"), crossed["packed"]["window"]["session"]["icdManifest"]),
                ), name)
                self.assert_refuses_changes("ADAPTER_IDENTITY", (
                    (("started", "adapter", "vulkan", "presentation", "driverId"), crossed_driver),
                    (("started", "adapter", "software"), False),
                ), name)
                self.assert_refuses_changes("VULKAN_PROFILE", (
                    (("packed", "windowsVulkan", "driver"), crossed["packed"]["windowsVulkan"]["driver"]),
                    (("packed", "windowsVulkan", "driver", "sha256"), "f" * 64),
                ), name)

    def test_native_surface_matches_wayland_session(self):
        field = ("started", "adapter", "vulkan", "presentation", "instanceFeatures")
        self.assert_refuses_changes("VULKAN_SURFACE", ((field, 0x15), (field, 0x18)), "linux-x64-wayland")

    def test_vulkan_requires_synchronization_validation(self):
        field = ("started", "adapter", "vulkan", "presentation", "instanceFeatures")
        self.assert_refuses_changes("VULKAN_SYNC_VALIDATION", ((field, 0x09),), "linux-x64-wayland")

    def test_vulkan_requires_one_maintenance_present_fence(self):
        field = ("started", "adapter", "vulkan", "presentation", "deviceFeatures")
        self.assert_refuses_changes("VULKAN_PRESENT_FENCE", ((field, 0x0f), (field, 0x3f)), "linux-x64-wayland")
        receipt, expected = self.fixture("linux-x64-wayland")
        receipt["started"]["adapter"]["vulkan"]["presentation"]["deviceFeatures"] = 0x2f
        check_window_receipt(receipt, 0, *expected)

    def test_vulkan_mode_can_fall_back_to_fifo_with_immediate_requested(self):
        for supported, initial_mode, resized_mode in (([2], 2, 2), ([1, 2, 3], 3, 1), ([0, 2], 2, 0)):
            with self.subTest(supported=supported):
                receipt, expected = self.fixture("linux-x64-x11")
                frames = receipt["packed"]["window"]["frames"]
                for frame, mode in zip(frames, (initial_mode, resized_mode), strict=True):
                    frame["present"].update(supportedModes=supported, mode=mode)
                check_window_receipt(receipt, 0, *expected)

    def test_native_image_path_and_bytes(self):
        for reason, field, value in (("NATIVE_PATH", "path", str(self.root / "other.so")),
                                     ("NATIVE_HASH", "sha256", "f" * 64)):
            with self.subTest(reason=reason):
                self.assert_refuses_changes(reason, ((("started", "nativeModule", field), value),))

    def test_qualified_package_version_and_window_assembly(self):
        self.assert_refuses_changes("PACKAGE_VERSION", ((("packed", "packageVersion"), "24.0.0"),))
        self.assert_refuses_changes("ASSEMBLY_IDENTITY", (
            (("started", "windowingAssembly", "assembly"), "KhaozEngine.Windowing, Version=24.0.0.0, Culture=neutral"),
        ))

    def test_close_and_retained_validation(self):
        window = ("packed", "window")
        self.assert_refuses_changes("WINDOW_CLOSE", (
            (window + ("windowClosed",), False),
            (window + ("deviceClosed",), False),
        ))
        self.assert_refuses_changes("VALIDATION_PROFILE", ((("started", "validation", "errorCount"), 1),))

    def test_resize_vsync_and_exact_screenshot(self):
        frame = ("packed", "window", "frames", 1)
        self.assert_refuses_changes("WINDOW_RESIZE", ((frame + ("logicalWidth",), 320),))
        self.assert_refuses_changes("WINDOW_VSYNC", ((frame + ("appliedVsync",), True),))
        self.assert_refuses_changes("WINDOW_SCREENSHOT", ((frame + ("screenshot", "digest"), "f" * 64),))
        self.assert_refuses_changes("WINDOW_PRESENT", ((frame + ("present", "driverResult"), -1),))

    def test_hosted_cocoa_keeps_physical_witness_pending(self):
        self.assert_refuses_changes("WINDOW_MODE", (
            (("packed", "window", "displayedPresentation"), "displayed"),
        ), "cocoa")
        receipt, expected = self.fixture("cocoa")
        self.log.write_text("-[MTLDebugRenderCommandEncoder validate]: failed assertion\n", encoding="utf-8")
        with self.assertRaises(CellRefusal) as failure:
            check_window_receipt(receipt, 0, *expected)
        self.assertEqual("VALIDATION_ERRORS", failure.exception.reason)


class WindowRosterTests(unittest.TestCase):
    def test_dispatch_covers_the_seven_requested_host_profiles(self):
        roster = {profile: (job["rid"], job["runner"]) for job in desktop_packed_window_matrix()
                  for profile in job["profiles"].split()}
        self.assertEqual({
            "linux-x64-x11": ("linux-x64", "ubuntu-26.04"),
            "linux-x64-wayland": ("linux-x64", "ubuntu-26.04"),
            "linux-arm64-x11": ("linux-arm64", "ubuntu-26.04-arm"),
            "linux-arm64-wayland": ("linux-arm64", "ubuntu-26.04-arm"),
            "win32-lavapipe": ("win-x64", "windows-2025"),
            "win32-swiftshader": ("win-x64", "windows-2025"),
            "cocoa": ("osx-arm64", "macos-26"),
        }, roster)
        self.assertEqual({name: rid for name, (rid, _) in roster.items()},
                         {name: profile.rid for name, profile in PROFILES.items()})


class ManifestImageTests(unittest.TestCase):
    def setUp(self):
        self.root = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.root)
        self.icds = self.root / "icd.d"
        self.icds.mkdir()
        self.env = {"LD_LIBRARY_PATH": str(self.root / "search")}

    def manifest(self, library):
        path = self.icds / "lvp_icd.json"
        path.write_text(json.dumps({"ICD": {"library_path": library, "api_version": "1.3.0"}}))
        return path

    def library(self, directory, name, contents):
        directory.mkdir(parents=True, exist_ok=True)
        path = directory / name
        path.write_bytes(contents)
        return path

    def test_library_path_follows_the_vulkan_loader_rules(self):
        absolute = self.library(self.root / "drivers", "libabsolute_lvp.so", b"absolute")
        relative = self.library(self.icds / "lib", "librelative_lvp.so", b"relative")
        dotted = self.library(self.icds, "libdotted_lvp.so", b"dotted")
        searched = self.library(self.root / "search", "libsearched_lvp.so", b"searched")
        self.library(self.icds, "libsearched_lvp.so", b"decoy beside the manifest")
        for library, expected in ((str(absolute), absolute), ("lib/librelative_lvp.so", relative),
                                  ("./libdotted_lvp.so", dotted), ("libsearched_lvp.so", searched)):
            with self.subTest(library=library):
                image = manifest_image(self.manifest(library), "ICD", self.env)
                self.assertEqual(str(expected.resolve()), image["path"])
                self.assertEqual(hashlib.sha256(expected.read_bytes()).hexdigest(), image["sha256"])

    def test_library_form_follows_each_platform_separator_rule(self):
        posix = (("/usr/lib/x86_64-linux-gnu/libvulkan_lvp.so", "absolute"), ("./libvulkan_lvp.so", "relative"),
                 ("lib/libvulkan_lvp.so", "relative"), ("libvulkan_lvp.so", "bare"), (r".\vk_swiftshader.dll", "bare"))
        windows = ((r"D:\a\_temp\mesa\bin\vulkan_lvp.dll", "absolute"), ("D:/a/_temp/mesa/bin/vulkan_lvp.dll", "absolute"),
                   (r".\vk_swiftshader.dll", "relative"), ("./vk_swiftshader.dll", "relative"),
                   (r"bin\vulkan_lvp.dll", "relative"), ("vulkan-1.dll", "bare"))
        for platform, cases in ((False, posix), (True, windows)):
            for library, form in cases:
                with self.subTest(windows=platform, library=library):
                    self.assertEqual(form, library_form(library, windows=platform))

    def test_an_unresolved_bare_library_is_a_profile_refusal(self):
        self.library(self.root / "search", "libsearched_lvp.so", b"searched")
        manifest_image(self.manifest("libsearched_lvp.so"), "ICD", self.env)
        absent = "libke_absent_" + hashlib.sha256(str(self.root).encode()).hexdigest()[:12] + ".so"
        with self.assertRaises(CellRefusal) as failure:
            manifest_image(self.manifest(absent), "ICD", self.env)
        self.assertEqual("VULKAN_PROFILE", failure.exception.reason)

if __name__ == "__main__":
    unittest.main()
