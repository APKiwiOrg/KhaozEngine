"""Check packaged player evidence without launching a desktop."""

from contextlib import redirect_stdout
from copy import deepcopy
import hashlib
import importlib
from io import StringIO
import json
import os
from pathlib import Path
import runpy
import shutil
import struct
import sys
from types import SimpleNamespace
import unittest
from unittest.mock import patch
from xml.etree import ElementTree as ET
from zipfile import ZipFile
import zlib

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from packed_gpu_assets import CellRefusal, LIBRARIES, sha256
from packed_gpu_gate_cells import opened, stock, write
import packed_gpu_showcase_build as builder
import packed_gpu_showcase_receipt as checker
from packed_gpu_showcase_receipt import check_activity, check_device, check_receipt
import packed_gpu_window
from packed_gpu_window import WINDOW_HOSTS

RUNNER = importlib.import_module("run-packed-gpu-showcase")


def scene(path, width, height):
    def chunk(kind, data):
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data))

    row = b"".join(bytes([x % 256, 12, 143, 255]) for x in range(width))
    header = struct.pack(">IIBBBBB", width, height, 8, 6, 0, 0, 0)
    path.write_bytes(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", header)
                     + chunk(b"IDAT", zlib.compress((b"\0" + row) * height)) + chunk(b"IEND", b""))
    return hashlib.sha256(row * height).hexdigest()


class ShowcaseEvidenceTests(unittest.TestCase):
    def setUp(self):
        window = runpy.run_path(str(Path(__file__).with_name("packed-gpu-window.test.py")))
        fixture = window["WindowReceiptTests"]()
        fixture.setUp()
        self.addCleanup(fixture.doCleanups)
        self.root = fixture.root
        self.startup, (_, _, self.images, *_) = fixture.fixture("win32-lavapipe")
        stock(self.startup)
        adapter = self.startup["started"]["adapter"]
        adapter.update(compute=True, maxColorAttachments=8, maxRenderTexture2DDimension=16384)
        adapter["vulkan"]["presentation"].update(apiVersion=4206592, graphicsQueue=0, presentQueue=0, completion="KhrFence")

    def hardware(self):
        started = self.startup["started"]
        adapter = started["adapter"]
        adapter.update(name="Hardware GPU", software=False)
        adapter["vulkan"].update(driver="VkPhysicalDeviceProperties.driverVersion=2479161344")
        adapter["vulkan"]["presentation"].update(driverId=4, instanceFeatures=3)
        started["validation"].update(apiRequested=False, apiArmed=False)
        return started, adapter, {"loader": {"path": r"C:\Windows\System32\vulkan-1.dll", "sha256": "5" * 64}}

    def test_only_hosted_allows_the_pinned_software_driver(self):
        check_device(self.startup, True, self.images, self.images)
        with self.assertRaises(CellRefusal) as error:
            check_device(self.startup, False, self.images, None)
        self.assertEqual("SOFTWARE_ADAPTER", error.exception.reason)
        changed = deepcopy(self.images)
        changed["loader"]["sha256"] = "0" * 64
        with self.assertRaises(CellRefusal) as error:
            check_device(self.startup, True, changed, self.images)
        self.assertEqual("VULKAN_PROFILE", error.exception.reason)

    def test_hardware_needs_the_engines_own_default_and_present_support(self):
        started, adapter, images = self.hardware()
        check_device(self.startup, False, images, None)
        for obj, key, value, reason in (
            (self.startup, "pin", "vulkan-native", "STOCK_DEFAULT"),
            (self.startup, "backend", "Direct3D11Native", "STOCK_DEFAULT"),
            (started, "selectionSource", "EnvironmentOverride", "STOCK_DEFAULT"),
            (started, "selectionSource", "FallbackAfterFailure", "STOCK_DEFAULT"),
            (started["provider"], "type", "KhaozEngine.Gpu.Vulkan.Internal.VulkanBackendProvider", "STOCK_DEFAULT"),
            (started["device"], "type", "other", "STOCK_DEFAULT"),
            (adapter, "compute", False, "FEATURE_FLOOR"),
            (adapter, "name", "", "PRESENT_SUPPORT"),
            (adapter["vulkan"]["presentation"], "instanceFeatures", 1, "PRESENT_SUPPORT"),
            (adapter["vulkan"], "driver", "hardware", "DRIVER_VERSION"),
            (adapter["vulkan"], "driver", "VkPhysicalDeviceProperties.driverVersion=0", "DRIVER_VERSION"),
            (images["loader"], "path", r"D:\test\vulkan-1.dll", "VULKAN_LOADER"),
        ):
            with self.subTest(key=key):
                old, obj[key] = obj[key], value
                with self.assertRaises(CellRefusal) as error:
                    check_device(self.startup, False, images, None)
                self.assertEqual(reason, error.exception.reason)
                obj[key] = old

    def test_a_receipt_names_its_present_completion_and_only_hosted_runs_demand_fences(self):
        def refusal(hosted, images, **changes):
            present = self.startup["started"]["adapter"]["vulkan"]["presentation"]
            with patch.dict(present, changes):
                try:
                    check_device(self.startup, hosted, images, images)
                except CellRefusal as error:
                    return error.reason
            return None

        routes = {"KhrFence": 0x1f, "ExtFence": 0x2f, "QueueIdle": 0x4f}
        for hosted in (True, False):
            images = self.images if hosted else self.hardware()[2]
            for completion, features in routes.items():
                with self.subTest(hosted=hosted, completion=completion):
                    self.assertEqual("VULKAN_PRESENT_FENCE" if hosted and completion == "QueueIdle" else None,
                                     refusal(hosted, images, completion=completion, deviceFeatures=features))
            for completion, features in ((None, 0x1f), ("QueueIdle", 0x1f), ("KhrFence", 0x4f), ("KhrFence", 0x3f),
                                         (None, 0x0f), ("QueueIdle", 0x0f)):
                with self.subTest(hosted=hosted, completion=completion, features=features):
                    self.assertEqual("PRESENT_COMPLETION", refusal(hosted, images, completion=completion, deviceFeatures=features))

    def activity(self, hosted=False):
        rows = []
        def capture(action, w, h, mode="Windowed", vsync=True, maximized=False):
            number = len(rows) + 1
            path = self.root / f"{number}.png"
            request = dict(action=action, mode=mode, vsync=vsync, width=w, height=h)
            observed = dict(mode=mode, maximized=maximized, vsync=vsync, appliedVsync=vsync,
                            width=w, height=h, logicalWidth=w // 2, logicalHeight=h // 2,
                            framebufferWidth=w, framebufferHeight=h, swapchainWidth=w, swapchainHeight=h,
                            supportedModes=[1, 2], presentMode=2 if vsync else 1, generation=number,
                            attemptsBefore=number, attemptsAfter=number + 1, driverResult=0)
            if mode == "BorderlessFullscreen":
                request["monitor"] = dict(x=-1920, y=40, width=w, height=h)
                observed.update(x=-1920, y=40, border="Hidden", state="Normal")
            image = dict(file=path.name, width=w, height=h, rgbaSha256=scene(path, w, h),
                         sha256=sha256(path), sceneColors=64)
            rows.append(dict(request=request, observed=observed, image=image, worldFrame=number))

        capture("world", 1024, 640)
        if not hosted:
            capture("resize", 910, 540)
            capture("maximize", 1920, 1000, maximized=True)
            capture("restore", 910, 540)
            capture("F10", 1280, 720)
            capture("F10", 1600, 900)
            capture("F10", 1024, 640)
            capture("F7", 1024, 640, vsync=False)
            capture("F7", 1024, 640)
            capture("F9", 1920, 1080, "BorderlessFullscreen")
            capture("F9", 1920, 1080, "ExclusiveFullscreen")
            capture("F9", 1024, 640)
        return dict(menuSeen=not hosted, roomEntered=True, worldFrames=len(rows), captures=rows, errors=[],
                    cleanClose=True, ownerVerdict="pending" if hosted else "pass", renderers=["Native"])

    def test_hosted_requires_a_rendered_world_capture_and_clean_close(self):
        report = self.activity(True)
        check_activity(report, self.root, True)
        for key, value in (("roomEntered", False), ("worldFrames", 0), ("cleanClose", False),
                           ("errors", ["DeviceLoss"]), ("captures", [])):
            with self.subTest(key=key), self.assertRaises(CellRefusal):
                check_activity(report | {key: value}, self.root, True)
        for key, value in (("rgbaSha256", "0" * 64), ("sceneColors", 120)):
            changed = deepcopy(report)
            changed["captures"][0]["image"][key] = value
            with self.subTest(key=key), self.assertRaises(CellRefusal):
                check_activity(changed, self.root, True)
        path = self.root / report["captures"][0]["image"]["file"]
        path.write_bytes(b"changed")
        with self.assertRaises(CellRefusal) as error:
            check_activity(report, self.root, True)
        self.assertEqual("CAPTURE_HASH", error.exception.reason)

    def distributed(self):
        player = self.root / "player"
        player.mkdir()
        for name in ("khaoz_native.dll", "clrjit.dll", "coreclr.dll", "inventory.json"):
            (player / name).write_bytes(name.encode())
        with ZipFile(player / "native.nupkg", "w") as package:
            for rid, name in LIBRARIES.items():
                if rid != "linux-arm64":
                    package.writestr(f"runtimes/{rid}/native/{name}", f"{rid} library")
        manifest = player / "manifest.json"
        manifest.write_text(json.dumps(dict(inventory_sha256=sha256(player / "inventory.json"))))
        files = {path.name: sha256(path) for path in player.glob("*.dll")}
        contract = dict(version="25.0.0", abi=29, native="khaoz_native.dll", files=files, managed={"engine.dll": "e" * 64},
                        nativePackage="native.nupkg", packageSha256=sha256(player / "native.nupkg"),
                        manifestSha256=sha256(manifest))
        (player / "player.json").write_text(json.dumps(contract))
        player_hash = sha256(player / "player.json")
        self.startup["started"]["nativeModule"].update(path=r"C:\player\khaoz_native.dll", sha256=files[contract["native"]])
        report = self.activity(True) | self.ran(None) | dict(schema=1, profile="hosted-lavapipe", launch="abc", rid="win-x64",
            runtime=".NET 10.0.16", windowsBuild="10.0.26100", playerSha256=player_hash, bundle=contract,
            loaded=contract["managed"], runtimeModules={name: files[name] for name in ("coreclr.dll", "clrjit.dll")},
            startup=self.startup, windowsVulkan=self.images, playerPath=r"C:\player\KhaozEngine.Showcase.exe")
        path = self.root / "showcase.json"

        def check(changed, requested=None, rid="win-x64", renderer=None):
            path.write_text(json.dumps(changed))
            with patch.object(checker, "host_rid", return_value=rid):
                check_receipt(path, player, player_hash, requested=requested, hosted=True, images=self.images, launch="abc",
                              renderer=renderer)

        return report, check

    @staticmethod
    def ran(requested):
        """What a run records that asked for this window host, or for none."""
        return opened(requested) | dict(environment={None: {}, "silk": dict(KE_WINDOW_PROVIDER="silk"),
                                                     "sdl": dict(KE_WINDOW_PROVIDER="native")}[requested])

    def test_receipt_binds_the_launch_and_runtime_to_the_distributed_player(self):
        report, check = self.distributed()
        check(report)
        for key, value in (("launch", "previous"), ("loaded", {}), ("runtimeModules", {}), ("playerSha256", "a" * 64)):
            with self.subTest(key=key), self.assertRaises(CellRefusal):
                check(report | {key: value})

    def test_a_jpeg_is_decoded_by_the_library_built_for_the_checking_machine(self):
        report, check = self.distributed()
        image = report["captures"][0]["image"]
        source = self.root / image["file"]
        rgba = checker.decode_png(source, source.read_bytes(), image["width"], image["height"])
        jpeg = self.root / "1.jpg"
        jpeg.write_bytes(b"\xff\xd8\xff\xd9")
        image.update(file=jpeg.name, sha256=sha256(jpeg))
        used = []

        def decode(path, data, width, height, native):
            used.append(native.read_bytes().decode())
            return rgba

        def refusal(rid):
            with self.assertRaises(CellRefusal) as error:
                check(report, rid=rid)
            return error.exception.reason

        with patch.object(checker, "decode_jpeg", decode):
            for rid in ("win-x64", "osx-arm64", "linux-x64"):
                check(report, rid=rid)
            decoded = ["khaoz_native.dll", "osx-arm64 library", "linux-x64 library"]
            self.assertEqual(decoded, used)
            for case, rid in (("no build for this machine", "osx-x64"), ("not in the package", "linux-arm64")):
                with self.subTest(case=case):
                    self.assertEqual("CAPTURE_DECODER", refusal(rid))
            with ZipFile(self.root / "player/native.nupkg", "a") as package:
                package.writestr("added", "after the player was built")
            self.assertEqual("PACKAGE_HASH", refusal("osx-arm64"))
            self.assertEqual(decoded, used)

    def test_a_receipt_shows_the_variables_of_the_run_it_is_checked_as(self):
        report, check = self.distributed()
        for host in ("silk", "sdl"):
            with patch.object(packed_gpu_window, "STOCK_HOST", host):
                runs = {requested: report | self.ran(requested) for requested in (None, "silk", "sdl")}
                for requested, control in runs.items():
                    check(control, requested)
                unset = runs[None]
                for case, requested, changed in (
                    ("stock run with its own host's variable", None, runs[host]),
                    ("named host without a variable", host, unset),
                    ("backend pin", None, unset | dict(environment=dict(KE_GRAPHICS_BACKEND="vulkan-native"))),
                    ("blank backend pin", None, unset | dict(environment=dict(KE_GRAPHICS_BACKEND=""))),
                    ("no record", None, {key: value for key, value in unset.items() if key != "environment"}),
                ):
                    with self.subTest(stock=host, case=case), self.assertRaises(CellRefusal) as error:
                        check(changed, requested)
                    self.assertEqual("PLAYER_ENVIRONMENT", error.exception.reason)

    def test_a_hardware_run_holds_no_engine_variable_but_its_window_hosts(self):
        def refusal(requested, hosted=False, **variables):
            try:
                checker.check_environment(dict(environment=variables), requested, hosted)
            except CellRefusal as error:
                return error.reason
            return None

        self.assertIsNone(refusal(None, VK_SDK_PATH=r"C:\VulkanSDK"))
        self.assertIsNone(refusal("sdl", KE_WINDOW_PROVIDER="native", VK_SDK_PATH=r"C:\VulkanSDK"))
        self.assertIsNone(refusal(None, hosted=True, KE_SHOWCASE_ROOM="3D"))
        for requested, variables in ((None, dict(KE_RENDERER="native")), (None, dict(ke_renderer="native")),
                                     ("sdl", dict(KE_WINDOW_PROVIDER="native", KE_VULKAN_VALIDATION=""))):
            with self.subTest(requested=requested, variables=variables):
                self.assertEqual("PLAYER_ENVIRONMENT", refusal(requested, **variables))

    def test_a_receipt_names_the_renderer_that_drew_and_matches_the_renderer_requested(self):
        report, check = self.distributed()
        managed = report | dict(environment=dict(KE_RENDERER="managed"), renderers=["Managed"])
        check(report)
        check(managed, renderer="managed")
        for reason, changed, renderer in (
            ("RENDERER", {key: value for key, value in report.items() if key != "renderers"}, None),
            ("RENDERER", report | dict(renderers=[]), None),
            ("RENDERER", report | dict(renderers=["Managed", "Native"]), None),
            ("RENDERER", managed | dict(renderers=["Native"]), "managed"),
            ("RENDERER", report | dict(renderers=["Managed"]), None),
            ("PLAYER_ENVIRONMENT", managed, None),
            ("PLAYER_ENVIRONMENT", managed | dict(environment={}), "managed"),
        ):
            with self.subTest(reason=reason, renderers=changed.get("renderers"), requested=renderer):
                with self.assertRaises(CellRefusal) as error:
                    check(changed, renderer=renderer)
                self.assertEqual(reason, error.exception.reason)

    def test_receipt_names_the_expected_window_host_on_that_hosts_route(self):
        report, check = self.distributed()
        for host, other in (("silk", "sdl"), ("sdl", "silk")):
            control = report | self.ran(host)
            check(control, host)
            for reason, changed in (
                ("WINDOW_HOST", {key: value for key, value in control.items() if key != "windowHost"}),
                ("WINDOW_HOST", control | dict(windowHost=None)),
                ("WINDOW_HOST", report | opened(other)),
                ("WINDOW_ROUTE", {key: value for key, value in control.items() if key != "windowRoute"}),
                ("WINDOW_ROUTE", control | dict(windowRoute=opened(other)["windowRoute"])),
            ):
                with self.subTest(host=host, reason=reason, window=changed.get("windowHost")):
                    with self.assertRaises(CellRefusal) as error:
                        check(changed, host)
                    self.assertEqual(reason, error.exception.reason)

    def test_hosted_run_needs_a_checked_receipt_from_every_window_host(self):
        self.assertEqual(["silk", "sdl"], list(WINDOW_HOSTS))
        plain = ("showcase.json", "hosted.json", "window.log")
        managed = ("showcase-managed.json", "hosted-managed.json", "window-managed.log")
        for stock, files in (("silk", {"silk": plain, "sdl": ("showcase-sdl.json", "hosted-sdl.json", "window-sdl.log")}),
                             ("sdl", {"silk": ("showcase-silk.json", "hosted-silk.json", "window-silk.log"), "sdl": plain})):
            with patch.object(packed_gpu_window, "STOCK_HOST", stock):
                self.check_hosted_run(files | {f"{stock}-managed": managed})

    def test_the_player_starts_on_both_window_hosts_and_once_more_on_the_managed_renderer(self):
        evidence, publish, feed = (self.root / name for name in ("evidence", "player", "feed"))
        for directory in (evidence, self.root / "player-cwd", feed):
            directory.mkdir()
        write(publish / "player.json", {})
        manifest_hash = sha256(write(feed / "manifest.json", {}))
        write(evidence / "handoff.json", dict(commit="abc", manifestSha256=manifest_hash, nativePackage="native.nupkg",
                                              packageSha256="d" * 64, playerSha256=sha256(publish / "player.json")))
        system = self.root / "windows/System32"
        system.mkdir(parents=True)
        for name in ("vulkan-1.dll", "driver.dll", "layer.dll"):
            (system / name).write_bytes(name.encode())
        icd = write(system / "icd.json", {"ICD": {"library_path": str(system / "driver.dll")}})
        layer = write(system / "layer.json", {"layer": {"library_path": str(system / "layer.dll")}})
        parent = dict(SYSTEMROOT=str(system.parent), GITHUB_SHA="abc", KE_WSI_LAVAPIPE_ICD=str(icd),
                      KE_WSI_VALIDATION_MANIFEST=str(layer), KE_GRAPHICS_BACKEND="d3d11-native", KE_WINDOW_PROVIDER="other")
        for stock_host, other, variable in (("silk", "sdl", "native"), ("sdl", "silk", "silk")):
            launches, checks = {}, []

            def start(command, cwd, env, **_):
                launches[Path(command[0]).parent.name] = (command, env)
                write(Path(command[0]).parent / "checks" / env["KE_PACKED_WINDOW_LAUNCH"] / "showcase.json", {})
                return SimpleNamespace(returncode=0)

            def accept(*_, requested, renderer, **__):
                checks.append((requested, renderer))
                return {"captures": [{"image": {"sha256": "e" * 64}}], "renderers": ["Managed"]}

            for name in ("silk", "sdl", f"{stock_host}-managed"):
                shutil.rmtree(self.root / f"run-{name}", ignore_errors=True)
            with (self.subTest(stock=stock_host), patch.object(packed_gpu_window, "STOCK_HOST", stock_host),
                  patch.dict(os.environ, parent), patch.object(RUNNER.subprocess, "run", start),
                  patch.object(RUNNER, "check_receipt", accept), redirect_stdout(StringIO())):
                for host, renderer in RUNNER.launches():
                    RUNNER.run_host(self.root, feed, manifest_hash, host, renderer)
                variables = {run: (env.get("KE_GRAPHICS_BACKEND"), env.get("KE_WINDOW_PROVIDER"), env.get("KE_RENDERER"))
                             for run, (_, env) in launches.items()}
                self.assertEqual({f"run-{stock_host}": (None, None, None), f"run-{other}": (None, variable, None),
                                  f"run-{stock_host}-managed": (None, None, "managed")}, variables)
                self.assertEqual({(None, None), (other, None), (None, "managed")}, set(checks))
                self.assertEqual({f"run-{stock_host}": "stock", f"run-{other}": other, f"run-{stock_host}-managed": "stock"},
                                 {run: command[command.index("--window-host") + 1] for run, (command, _) in launches.items()})

    def test_the_build_prints_the_stock_session_with_the_players_own_hashes(self):
        write(self.root / "player/player.json", {})
        player = dict(commit="abc", nativePackage="native.nupkg", packageSha256="d" * 64, manifestSha256="e" * 64,
                      managed={}, files={})
        with (patch.object(RUNNER, "build", return_value=player), redirect_stdout(StringIO()) as output,
              patch.object(sys, "argv", ["showcase", "build", "--feed", "f", "--manifest-sha256", "e" * 64,
                                         "--work", str(self.root)])):
            RUNNER.main()
        command = output.getvalue().splitlines()[-1].split()
        named = dict(zip(command[-14::2], command[-13::2]))
        self.assertEqual({"--profile": "hardware", "--window-host": "stock", "--engine-commit": "abc",
                          "--native-package": "native.nupkg", "--package-sha256": "d" * 64, "--manifest-sha256": "e" * 64,
                          "--player-sha256": sha256(self.root / "player/player.json")}, named)

    def test_the_player_is_a_console_program_so_a_refused_start_is_readable(self):
        projects = (Path(builder.APP) / f"{builder.APP}.csproj", builder.PROJECTS[builder.QUALIFICATION], Path("Directory.Packages.props"))
        with patch.object(builder.subprocess, "check_output", return_value="\0".join(map(str, projects)).encode()):
            graph, _ = builder.prepare(self.root, self.root / "feed", "10.0.100", "25.0.0")
        head = ET.parse(graph[builder.APP][0])
        self.assertEqual("Exe", head.findtext("PropertyGroup/OutputType"))

    def test_the_owner_checks_a_run_without_variables_by_naming_no_host(self):
        _, adapter, _ = self.hardware()
        report = {"windowHost": "sdl", "startup": self.startup}
        for arguments, requested in (([], None), (["--host", "silk"], "silk")):
            with (self.subTest(arguments=arguments), patch.object(RUNNER, "check_receipt", return_value=report) as check,
                  patch.object(sys, "argv", ["showcase", "check", "--receipt", "r", "--player", "p", "--player-sha256", "h",
                                             *arguments]), redirect_stdout(StringIO()) as output):
                RUNNER.main()
                self.assertEqual(requested, check.call_args.kwargs["requested"])
                self.assertEqual({"adapter": adapter["name"], "driver": adapter["vulkan"]["driver"], "presentCompletion": "KhrFence"},
                                 json.loads(output.getvalue().splitlines()[-1]))

    def check_hosted_run(self, files):
        evidence = self.root / "evidence"

        def run(changes):
            shutil.rmtree(evidence, ignore_errors=True)
            evidence.mkdir()

            def player(work, feed, manifest_hash, host, renderer=None):
                name = RUNNER.run_name(host, renderer)
                receipt, witness, log = (evidence / entry for entry in files[name])
                log.touch()
                receipt.write_text(json.dumps(dict(windowHost=host)))
                witness.write_text(json.dumps(dict(receiptSha256=sha256(receipt))))
                changes.get(name, lambda *_: None)(receipt, witness)

            with patch.object(RUNNER, "run_host", player):
                RUNNER.hosted(self.root, None, None)

        def refuse(receipt, witness):
            raise CellRefusal("PLAYER_EXIT", code=1)

        def answer_as_another_host(receipt, witness):
            receipt.write_text(json.dumps(dict(windowHost="other")))
            witness.write_text(json.dumps(dict(receiptSha256=sha256(receipt))))

        run({})
        for host in files:
            for name, change in (("refused", refuse), ("other host", answer_as_another_host),
                                 ("no loader log", lambda *_: (evidence / files[host][2]).unlink()),
                                 ("no receipt", lambda receipt, _: receipt.unlink()),
                                 ("unchecked receipt", lambda _, witness: witness.unlink()),
                                 ("changed receipt", lambda receipt, _: receipt.write_text(json.dumps(dict(windowHost=host, x=1))))):
                with self.subTest(files=files[host], name=name):
                    with self.assertRaises(CellRefusal) as error:
                        run({host: change})
                    self.assertEqual(("HOSTED_RECEIPTS", dict(hosts=[host])),
                                     (error.exception.reason, error.exception.identifiers))

    def test_hardware_captures_need_distinct_files_even_when_the_pixels_match(self):
        report = self.activity()
        first, second = (row["image"] for row in report["captures"][6:8])
        self.assertEqual(first["rgbaSha256"], second["rgbaSha256"])
        check_activity(report, self.root, False)
        missing = self.root / second["file"]
        missing.unlink()
        second["file"] = "./" + first["file"]
        with self.subTest(alias="relative"), self.assertRaises(CellRefusal):
            check_activity(report, self.root, False)
        missing.hardlink_to(self.root / first["file"])
        second["file"] = missing.name
        with self.subTest(alias="hardlink"), self.assertRaises(CellRefusal):
            check_activity(report, self.root, False)

    def test_hardware_rechecks_the_decoded_image(self):
        report = self.activity()
        image = report["captures"][0]["image"]
        path = self.root / image["file"]
        for key, value in (("rgbaSha256", "0" * 64), ("sceneColors", 60)):
            original, image[key] = image[key], value
            with self.subTest(key=key), self.assertRaises(CellRefusal):
                check_activity(report, self.root, False)
            image[key] = original
        for data in (b"bad image", (self.root / "2.png").read_bytes()):
            path.write_bytes(data)
            image["sha256"] = sha256(path)
            with self.subTest(length=len(data)), self.assertRaises(CellRefusal):
                check_activity(report, self.root, False)

    def test_f10_requires_the_requested_pixels_at_the_framebuffer_and_swapchain(self):
        report = self.activity()
        check_activity(report, self.root, False)
        for target in ("framebuffer", "swapchain"):
            changed = deepcopy(report)
            row = changed["captures"][5]
            row["observed"].update(swapchainWidth=1280, swapchainHeight=720)
            if target == "framebuffer":
                row["observed"].update(framebufferWidth=1280, framebufferHeight=720)
                row["image"].update(width=1280, height=720, rgbaSha256=scene(self.root / "6.png", 1280, 720),
                                    sha256=sha256(self.root / "6.png"))
            with self.subTest(target=target), self.assertRaises(CellRefusal):
                check_activity(changed, self.root, False)
            if target == "framebuffer":
                scene(self.root / "6.png", 1600, 900)

    def test_borderless_requires_the_intended_monitor_rectangle_and_normal_hidden_window(self):
        report = self.activity()
        bounds = report["captures"][9]["request"]["monitor"]
        for group, key, value in (
            ("observed", "x", 0), ("observed", "y", 0), ("observed", "border", "Resizable"),
            ("observed", "state", "Fullscreen"), ("request", "monitor", None),
            ("request", "monitor", bounds | {"width": 2560}), ("request", "monitor", bounds | {"height": 1440}),
        ):
            changed = deepcopy(report)
            changed["captures"][9][group][key] = value
            with self.subTest(key=key), self.assertRaises(CellRefusal):
                check_activity(changed, self.root, False)
        row = report["captures"][9]
        row["request"].update(width=1024, height=640, monitor=None)
        row["observed"].update(width=1024, height=640, framebufferWidth=1024, framebufferHeight=640,
                               swapchainWidth=1024, swapchainHeight=640, logicalWidth=512, logicalHeight=320)
        path = self.root / row["image"]["file"]
        row["image"].update(width=1024, height=640, rgbaSha256=scene(path, 1024, 640), sha256=sha256(path))
        with self.subTest(fallback="old window size"), self.assertRaises(CellRefusal):
            check_activity(report, self.root, False)

    def test_owner_requires_observed_transitions_scene_pixels_and_a_verdict(self):
        report = self.activity()
        check_activity(report, self.root, False)
        for index, group, key, value in (
            (0, "image", "sceneColors", 1), (1, "image", "width", 123),
            (2, "observed", "maximized", False), (3, "observed", "height", 777),
            (4, "request", "width", 777), (5, "observed", "width", 777),
            (7, "observed", "appliedVsync", True), (8, "observed", "attemptsAfter", 0),
            (9, "observed", "mode", "Windowed"), (10, "request", "mode", "Windowed"),
            (11, "observed", "driverResult", -1),
        ):
            changed = deepcopy(report)
            changed["captures"][index][group][key] = value
            with self.subTest(index=index), self.assertRaises(CellRefusal):
                check_activity(changed, self.root, False)
        for key, value in (("ownerVerdict", "pending"), ("menuSeen", False), ("captures", report["captures"][:-1])):
            with self.subTest(key=key), self.assertRaises(CellRefusal):
                check_activity(report | {key: value}, self.root, False)


if __name__ == "__main__":
    unittest.main()
