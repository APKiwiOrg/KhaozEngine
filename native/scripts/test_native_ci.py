"""Check required native results and the selected domain through the lint wiring."""

from collections import Counter
from contextlib import contextmanager, redirect_stdout
import hashlib
from io import StringIO
import json
import os
from pathlib import Path
import re
import runpy
import shlex
import shutil
import struct
import subprocess
import sys
import tarfile
import tempfile
import textwrap
import unittest
from unittest.mock import patch
import xml.etree.ElementTree as ET

SCRIPTS = Path(__file__).resolve().parent
WORKFLOW = SCRIPTS.parents[1] / ".github/workflows/product-ci.yml"
WINDOWS_ACTION = SCRIPTS.parents[1] / ".github/actions/native-windows-test/action.yml"
WINDOWS_SCRIPT = SCRIPTS.parents[1] / "scripts/native-windows-ci.ps1"
SANITIZER_IMAGE = SCRIPTS.parent / "ci/sanitizer.Dockerfile"
REQUIRED_TEST_GATE = runpy.run_path(str(SCRIPTS / "check-required-tests.py"))
# The required cases of each renderer suite. The number catches a test that is lost without notice.
RENDERER_CASES = 1251
CHECK_RESULTS = REQUIRED_TEST_GATE["check_results"]
RENDER_FAULT_SUITE = "managed-gpu-render-faults"
RENDER_FAULT_PARTS = ("1", "2", "3")
LOADER_NAMES = [
    "KhaozEngine.Tests.Native.NativeLoaderTests." + name for name in (
        "LoaderRefusesUninstalledLibrary", "LoaderRefusesWhenHostResolutionFails", "LoaderRefusesStaleAbi",
        "LoaderRefusesMissingDiagnosticExport", "LoaderRefusesMissingAbiExport", "LastErrorIsThreadLocal", "LastErrorIsValidUtf8",
        "GpuBindingsMatchNativeLayout", "RenderBindingsMatchNativeLayout", "AssetsBindingsMatchNativeLayout",
        "ProducersBindingsMatchNativeLayout",
        "ChildResolvesStagedLibraryFromTestOutput", "NativeGateHonorsOptIn(value: null)",
        'NativeGateHonorsOptIn(value: "0")', 'NativeGateHonorsOptIn(value: "1")',
        'DeferredNativeTheoryReportsFailure(source: "empty", installed: True)',
        'DeferredNativeTheoryReportsFailure(source: "empty", installed: False)',
        'DeferredNativeTheoryReportsFailure(source: "null", installed: True)',
        'DeferredNativeTheoryReportsFailure(source: "throw", installed: False)',
        "LoaderAcceptsCurrentAbi(flattened: False)", "LoaderAcceptsCurrentAbi(flattened: True)",
        "LayoutComparisonUsesNativeSizeAndOffsets(fixture: 0, matches: True)",
        "LayoutComparisonUsesNativeSizeAndOffsets(fixture: 1, matches: False)",
    )
]
WORLD_PROJECT = "KhaozEngine.WorldData.Tests/KhaozEngine.WorldData.Tests.csproj"
WORLD_CLASS = "KhaozEngine.Tests.WorldData."
MANAGED_TRACE = WORLD_CLASS + "TileTraceTests.TileTraceMatchesGolden"
NATIVE_TRACE = "worlddata.TilesTrace"
TILES = SCRIPTS.parent / "tests/fixtures/tiles"
TILE_HEADER_SIZE = 32
CTEST_NAMES = ["abi.AbiHeaderIsC11", "khaoz_native_abi"]
TILEWORLD_TRIG_NAMES = (
    "KhaozEngine.Tests.TileWorld.GroundMaterialSteepTests.The_validator_reports_when_a_steep_bands_portable_cosines_collapse",
    "KhaozEngine.Tests.TileWorld.TileCollisionBoxPlacementTests.A_non_cardinal_box_centre_uses_the_correctly_rounded_sine",
    "KhaozEngine.Tests.TileWorld.TileCollisionBoxPlacementTests.A_non_cardinal_box_orientation_uses_the_correctly_rounded_half_angle",
    "KhaozEngine.Tests.TileWorld.TileObjectPlacementTests.Local_to_world_uses_the_correctly_rounded_yaw_basis",
)
TILEWORLD_JUDGE_NAMES = tuple(
    f'KhaozEngine.Tests.TileWorld.Saves.SavedWorldJudgeTests.Every_save_leaves_the_files_that_the_frozen_engine_leaves(group: "{group}")'
    for group in ("base", "edits", "saving", "order", "rare", "editing", "walks", "prefabs", "refused", "stopped"))
RENDER_STEEP_NAMES = (
    "KhaozEngine.Tests.Render3D.TileGroundSteepShadingTests.A_band_collapsed_by_portable_cosine_is_refused",
    "KhaozEngine.Tests.Render3D.TileGroundSteepShadingTests.Triplanar_and_steep_band_pack_portable_cosines",
    "KhaozEngine.Tests.TileWorld.TileGroundSteepCompanionsTests.An_adjacent_degree_companion_packs_distinct_portable_cosines",
)

WINDOWS_WINDOW_CASE = "KhaozEngine.Tests.Windowing.AppWindowDisposalTests.VulkanNative_follows_an_SDL_window_through_its_life"


def canvas_cases(backend):
    scene = f"KhaozEngine.Tests.Render3D.NativeSceneRendererTests.{backend}Canvas"
    return (
        *(f"{scene}PreservesBoxCoverageAndOrder(scale: {scale})" for scale in (1, 1.25, 1.5, 2)),
        *(f'{scene}ShapesMatchCpuReference(shape: "{shape}")'
          for shape in ("corners", "rounded-fractional-edges", "samplers", "frames", "arc", "triangle", "fills", "clips", "unsnapped-clip-edges", "transforms", "snapping", "snapped-shadow-clip", "arc-modes",
                        "shadow-outer", "shadow-inset", "shadow-cutout", "shadow-solid", "layers", "mask", "inline-layer", "fill-modes", "picture-corners")),
        *(f'{scene}MatchesTheSpriteBatchContract(item: "{item}")'
          for item in ("box", "picture", "tinted", "rounded", "clip", "additive")),
        *(f"{scene}LettersMatchTheirOutlines(scale: {scale})" for scale in (1, 1.25, 1.5, 2)),
        *(f"{scene}NamesTheRowWithAnInvalidTexture(foreign: {foreign})" for foreign in ("False", "True")),
        *(f"{scene}LayerMatchesInlineDevicePixels(scale: {scale})" for scale in (1.25, 1.5)),
        f"{scene}LayerAtRestIsOnePictureUnderItsMotion",
        f"{scene}LayerClampsAdditiveColorLikeTheTarget",
        f"{scene}LayerPoolReusesAndReleasesResizedTargets",
        f"{scene}ReusesManagedStorageAtWarmCounts",
        f"{scene}InterleavesSpriteRunsAndLayers",
        f"{scene}KeepsInlineScissorPixels",
        f"{scene}MovesTheWholeWindow",
        f"{scene}ClosingWindowsDrawWithoutCoveringInput",
        f"{scene}PreservesKeyedNoticeEntrance",
        f"{scene}RibbonsUseOnlyUpdateTime",
        f"{scene}TooltipRepeatsEntranceAfterMissingAFrame",
        f"{scene}MotionSettingsKeepControlTransitions",
        f"{scene}OrdersThemedWidgetsWithSpriteRuns",
        f"{scene}ClipsScrollLightAndLayersWindows",
        f"{scene}OverlayWidgetsUseThemeGeometryAndState",
        f"{scene}OverlayWidgetsRefreshOnReload",
        f"{scene}SpriteFontFollowsPassClipAndEditWidth",
        f"KhaozEngine.Tests.Render3D.NativeSceneRendererTests.{backend}ThemedButtonUsesThePointerAndFrameClock",
        f"{scene}BatchKeepsItsWarmStorage",
        f"{scene}MatchesTheTransformedSpritePass",
        f"{scene}PiecesMatchExact",
        f"{scene}KeepsClipBoundariesAndRecoversFromRefusal",
        f"{scene}DisposalCanBeRetriedOnTheRecordingThread",
        f"{scene}DrawsZoomedThemeTextBesideSprites",
        f"{scene}KeepsEverythingUnderAnUnevenZoom",
        f"{scene}RepeatsARefusedUpload",
        f"{scene}KeepsTextBlendUnderARoundedClip",
        f"KhaozEngine.Tests.Render3D.NativeSceneRendererTests.{backend}CanvasPaintsPremultipliedPictureMixes",
        f"KhaozEngine.Tests.Render3D.NativeSceneRendererTests.{backend}ThemeDrawsLightInsideAFadingWindow",
        f"KhaozEngine.Tests.Render3D.NativeSceneRendererTests.{backend}ThemeDrawsTheLayersInOrder",
        f"KhaozEngine.Tests.Render3D.NativeSceneRendererTests.{backend}ThemeFramesRetainTheirEndsAndRepeatPeriod",
        f"KhaozEngine.Tests.Render3D.NativeSceneRendererTests.{backend}ThemeTextClipsAtTheCssBaseline",
        f"KhaozEngine.Tests.Render3D.NativeSceneRendererTests.{backend}ThemeIconsUseTheirOutlineAndStatePaint",
        f"KhaozEngine.Tests.Render3D.NativeSceneRendererTests.{backend}ThemeFillsMixBeforeApplyingCoverage",
        f"KhaozEngine.Tests.Render3D.NativeSceneRendererTests.{backend}ThemeReloadKeepsItsLastGoodImage",
    )


def results(suite, names, skipped=None, message=""):
    root = ET.Element("testsuite" if suite == "ctest" else "TestRun")
    if suite != "ctest":
        ET.SubElement(root, "Counters", total=str(len(names)))
    for name in names:
        if suite != "ctest":
            ET.SubElement(root, "UnitTestResult", testName=name, outcome="NotExecuted" if name == skipped else "Passed")
        else:
            case = ET.SubElement(root, "testcase", name=name, status="notrun" if name == skipped else "run")
            if name == skipped:
                ET.SubElement(case, "skipped", message=message)
    return root


def renderer_fault_rows():
    planner = str(WORKFLOW.parents[2] / "scripts/gpu-test-shards.py")
    parse_filter = runpy.run_path(planner)["parse_filter"]
    required = REQUIRED_TEST_GATE["REQUIRED"][RENDER_FAULT_SUITE]
    rows = {}
    for part in RENDER_FAULT_PARTS:
        emitted = subprocess.check_output([sys.executable, "-B", planner, "fault-filter", part], text=True)
        selected = parse_filter(emitted.strip())
        rows[part] = sorted(row for row in required if selected(row.split("(", 1)[0]))
    return rows


def renderer_part_rows(suite):
    """The required cases each part's vstest filter selects, on top of the unsplit selection."""
    planner = str(SCRIPTS.parents[1] / "scripts/gpu-test-shards.py")
    plan = runpy.run_path(planner)

    def emitted(*part):
        command = [sys.executable, "-B", planner, "native-renderer-filter", "vulkan-native", *part]
        return subprocess.check_output(command, text=True).strip()

    selection = f"&({emitted()})"
    required = REQUIRED_TEST_GATE["REQUIRED"][suite]
    rows = {}
    for part, _ in plan["NATIVE_RENDERER_PARTS"]:
        text = emitted(part)
        if not text.endswith(selection):
            raise AssertionError(f"Part {part} does not keep the renderer selection")
        selected = plan["parse_filter"](text.removesuffix(selection))
        rows[part] = sorted(row for row in required if selected(row.split("(", 1)[0]))
    return rows


DROPPED_COMPANION = "TileNativeWorldTests.EqualCatalogsReuseTheVersionAndRememberTheLastSelection"
PRODUCT_SEGMENTS = ((14001, 14003), (14100, 14100))
PRODUCT_STEPS = [
    "opcode\tsegment\tstep\toperation\tcase\tpair\tphase",
    "15\t14001\t14001\tregion-of\tsigned-seam\t-\tcontrol",
    "15\t14001\t14002\tarea\tbelow-limit\tarea-edge\tbefore",
    "15\t14001\t14003\tarea\tat-limit\tarea-edge\tafter",
    "15\t14100\t14100\tread-corner\tlegacy-owner\t-\tcontrol",
    "",
]


def tile_faults():
    """Name each single corruption of a loaded inventory."""
    def step(value):
        return lambda inventory: next(
            entry for entry in inventory["common"] + inventory["pending"] if entry["step"] == value)

    def flip(entry, name, digit):
        text = list(entry[name])
        text[digit] = "0" if text[digit] == "1" else "1"
        entry[name] = "".join(text)

    first, second, header, residency = step(1), step(2), step(2001), step(10001)
    witness, repeat, product = step(1001), step(1002), step(14013)

    def managed(inventory):
        return inventory["companions"]["managed"]

    return {
        "control": lambda r: r.update(control="0" + r["control"][1:]),
        "tree": lambda r: r.update(tree="0" + r["tree"][1:]),
        "schema": lambda r: r.update(schema=2),
        "opcode version": lambda r: r.update(opcodeVersion=2),
        "last family name": lambda r: r["families"][24].update(name="Covers"),
        "last family bound": lambda r: r["families"][24].update(last=25999),
        "family common count": lambda r: r["families"][24].update(commonCount=1),
        "family pending count": lambda r: r["families"][1].update(pendingCount=5),
        "total count": lambda r: r.update(commonCount=429),
        "partial registry": lambda r: r["families"].pop(),
        "duplicate common step": lambda r: second(r).update(step=1),
        "duplicate pending step": lambda r: repeat(r).update(step=1001),
        "pending opcode": lambda r: witness(r).update(opcode=3),
        "pending payload": lambda r: flip(witness(r), "input", 1),
        "paired payload": lambda r: flip(header(r), "input", 1),
        "native input": lambda r: header(r).update(nativeInput="{}"),
        "native side": lambda r: header(r).update(executingSides=["managed", "native-metadata"]),
        "managed only": lambda r: first(r).update(executingSides=["managed"]),
        "swapped sides": lambda r: first(r).update(executingSides=["native", "managed"]),
        "unprojected frame byte": lambda r: flip(residency(r), "expected", 37),
        "projected frame byte": lambda r: flip(residency(r), "expected", 59),
        "pending frame byte": lambda r: flip(witness(r), "expected", -1),
        "residency input": lambda r: r["residencyCanonical"].reverse(),
        "product side": lambda r: product(r).update(executingSides=["managed", "native-ground"]),
        "product operation": lambda r: product(r).update(operation="square-sum"),
        "product case": lambda r: product(r).update(case="at-limit"),
        "product pair": lambda r: product(r).update(pair="area-corner"),
        "product phase": lambda r: product(r).update(phase="after"),
        "product payload": lambda r: flip(product(r), "input", -1),
        "product frame byte": lambda r: flip(product(r), "expected", -1),
        "product native input": lambda r: product(r).update(nativeInput="{}"),
        "extra product input": lambda r: product(r).update(extraInput="00"),
        "dropped companion": lambda r: managed(r).pop("capture"),
        "renamed companion": lambda r: managed(r).update(capture=managed(r)["selection"]),
        "added companion": lambda r: managed(r).update(extra=managed(r)["selection"]),
    }


def rebuild_tile_digests(tiles):
    """Rewrite tiles.sha256 to match whatever tiles.expected holds."""
    golden = (tiles / "tiles.expected").read_bytes()
    lines, families = [], {}
    start = TILE_HEADER_SIZE
    while start < len(golden):
        step, _, end = REQUIRED_TEST_GATE["tile_frame"](golden, start)
        lines.append(f"step {step} {hashlib.sha256(golden[start:end]).hexdigest()}")
        families.setdefault(step // 1000 + 1, bytearray()).extend(golden[start:end])
        start = end
    lines += [f"family {opcode} {hashlib.sha256(frames).hexdigest()}" for opcode, frames in families.items()]
    lines += [f"all {hashlib.sha256(golden[TILE_HEADER_SIZE:]).hexdigest()}", ""]
    (tiles / "tiles.sha256").write_text("\n".join(lines))


def drop_tile_step(tiles, step):
    """Remove one command from every fixture and recompute the counts and digests."""
    path = tiles / "inventory.json"
    inventory = json.loads(path.read_bytes())
    index, entry = next((i, row) for i, row in enumerate(inventory["common"]) if row["step"] == step)
    del inventory["common"][index]
    inventory["commonCount"] -= 1
    inventory["families"][entry["opcode"] - 1]["commonCount"] -= 1
    path.write_text(json.dumps(inventory))

    count = struct.pack("<I", inventory["commonCount"])
    payload = bytes.fromhex(entry["input"])
    command = struct.pack("<III", step, entry["opcode"], len(payload)) + payload
    for name, record in (("tiles.trace", command), ("tiles.expected", bytes.fromhex(entry["expected"]))):
        stream = (tiles / name).read_bytes()
        rows = stream[TILE_HEADER_SIZE:]
        if rows.count(record) != 1:
            raise ValueError(f"Expected one {name} record for step {step}")
        (tiles / name).write_bytes(stream[:TILE_HEADER_SIZE - 4] + count + rows.replace(record, b""))
    rebuild_tile_digests(tiles)


def trace_report(side, names, skipped=None, change=None, target=None, tiles=TILES):
    managed = side == "managed"
    case = MANAGED_TRACE if managed else NATIVE_TRACE
    report = results("managed" if managed else "ctest", names, skipped)
    if case not in names:
        return report
    raw = (tiles / "inventory.json").read_bytes()
    hashes = [line.split() for line in (tiles / "tiles.sha256").read_text().splitlines()]
    counts = Counter(str(int(row[1]) // 1000 + 1) for row in hashes if row[0] == "step")
    record = {
        "case": case, "side": side, "schema": 1, "inventory": hashlib.sha256(raw).hexdigest(),
        "families": {row[1]: {"count": counts[row[1]], "digest": row[2]} for row in hashes if row[0] == "family"},
        "all": hashes[-1][1],
        "companions": {"callbacks": "passed", "residency": "passed"} if managed else {},
    }
    if change:
        change(record)
    if managed:
        result = report.find(f"UnitTestResult[@testName='{target or case}']")
        stdout = ET.SubElement(ET.SubElement(result, "Output"), "StdOut")
    else:
        result = report.find(f"testcase[@name='{target or case}']")
        stdout = ET.SubElement(result, "system-out")
    stdout.text = "KETT " + json.dumps(record)
    return report


def trace_cases(side):
    if side == "native":
        return CTEST_NAMES + (SCRIPTS.parent / "ci/required-ctest/worlddata.txt").read_text().splitlines()
    companions = json.loads((TILES / "inventory.json").read_bytes())["companions"]["managed"]
    witnesses = {WORLD_CLASS + f"TileOracleTests.W0cWitnessMatchesFrozenRows(step: {step})" for step in range(1001, 1007)}
    return sorted({WORLD_CLASS + case for case in companions.values()} | witnesses |
                  REQUIRED_TEST_GATE["REQUIRED"]["managed-worlddata"])


class NativeCiTests(unittest.TestCase):
    def test_headless_linux_refuses_each_optional_library_family(self):
        check = ["sh", str(SCRIPTS.parent / "smoke/check-headless-linux.sh")]
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            libraries = root / "system libraries"
            libraries.mkdir()
            self.assertEqual(subprocess.run([*check, str(libraries)]).returncode, 0)
            for name in ("libX11.so.6", "libXext.so.6", "libXfixes.so.3", "libXi.so.6", "libXrandr.so.2",
                         "libxcb.so.1", "libwayland-client.so.0", "libxkbcommon.so.0",
                         "libasound.so.2", "libpulse.so.0", "libpipewire-0.3.so.0", "libvulkan.so.1"):
                with self.subTest(name=name):
                    library = libraries / name
                    library.touch()
                    result = subprocess.run([*check, str(libraries)], capture_output=True)
                    self.assertEqual(result.returncode, 1)
                    library.unlink()

    def test_headless_linux_checks_alternate_loader_paths(self):
        check = ["sh", str(SCRIPTS.parent / "smoke/check-headless-linux.sh")]
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            libraries = root / "system libraries"
            alternate = root / "alternate libraries"
            libraries.mkdir()
            alternate.mkdir()
            cache_tool = root / "ldconfig"
            cache_tool.write_text('#!/bin/sh\ncat "$HEADLESS_FIXTURE_CACHE"\n')
            cache_tool.chmod(0o700)
            cache = root / "cache.txt"
            for location in ("LD_LIBRARY_PATH", "symlink", "cache"):
                with self.subTest(location=location):
                    environment = os.environ.copy()
                    environment.pop("LD_LIBRARY_PATH", None)
                    link = libraries / "nested"
                    if location == "symlink":
                        link.symlink_to(alternate, target_is_directory=True)
                    elif location == "LD_LIBRARY_PATH":
                        environment[location] = str(alternate)
                    args = [*check, str(libraries)]
                    library = alternate / "libvulkan.so.1"
                    if location == "cache":
                        environment["PATH"] = f"{root}{os.pathsep}{environment['PATH']}"
                        environment["HEADLESS_FIXTURE_CACHE"] = str(cache)
                        args.insert(-1, "--loader-cache")
                        cache.write_text("")
                    self.assertEqual(subprocess.run(args, env=environment).returncode, 0)
                    library.touch()
                    if location == "cache":
                        cache.write_text(f"libvulkan.so.1 (libc6) => {alternate}/renamed.so\n")
                    self.assertEqual(subprocess.run(args, env=environment, capture_output=True).returncode, 1)
                    library.unlink()
                    if location == "symlink":
                        link.unlink()

    def test_headless_linux_prunes_only_unsearchable_directories(self):
        check = ["sh", str(SCRIPTS.parent / "smoke/check-headless-linux.sh")]
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            libraries = root / "system libraries"
            private = root / "private"
            libraries.mkdir()
            private.mkdir()
            (libraries / "linked private").symlink_to(private, target_is_directory=True)
            (private / "libvulkan.so.1").touch()
            credentials = {}
            if os.geteuid() == 0:
                root.chmod(0o755)
                credentials = {"user": 65534, "group": 65534, "extra_groups": []}
            try:
                for mode, expected in ((0o000, 0), (0o111, 1)):
                    with self.subTest(mode=oct(mode)):
                        private.chmod(mode)
                        result = subprocess.run([*check, str(libraries)], capture_output=True, text=True,
                                                **credentials)
                        self.assertEqual(result.returncode, expected, result.stderr)
            finally:
                private.chmod(0o700)

    def test_headless_smoke_resolves_loader_paths_from_probe_directory(self):
        step = WORKFLOW.read_text(encoding="utf-8").split(
            "- name: 'Test: native package JIT on headless Linux SDK'\n", 1)[1].split("\n      - name: ", 1)[0]
        self.assertRegex(step, r'native/smoke/run\.sh "\$RID" jit /out --headless-linux /\S')
        run = ["sh", str(SCRIPTS.parent / "smoke/run.sh")]
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp).resolve()
            source = root / "source"
            libraries = root / "system libraries"
            bin_dir = root / "bin"
            for directory in (source, libraries, bin_dir):
                directory.mkdir()
            for name, script in {
                "dotnet": (
                    '[ "$1" != publish ] || exit 0\n'
                    'pwd > "$HEADLESS_PROBE_CWD"\n'
                    'printf "PASS %s %s\\n" "$2" "$3"\n'
                ),
                "ldconfig": "exit 0\n",
                "mkdir": (
                    '"$HEADLESS_REAL_MKDIR" "$@" || exit\n'
                    'if [ "$1" != -p ] && [ "${HEADLESS_POISON_CWD:-}" = 1 ]; then touch "$1/libvulkan.so.1"; fi\n'
                ),
            }.items():
                tool = bin_dir / name
                tool.write_text("#!/bin/sh\n" + script)
                tool.chmod(0o700)
            for loader_path in ("../runtime", "."):
                for forbidden in (False, True):
                    with self.subTest(loader_path=loader_path, forbidden=forbidden):
                        out = Path(tempfile.mkdtemp(dir=root))
                        runtime = out / "runtime"
                        runtime.mkdir()
                        marker = out / "probe-cwd"
                        environment = {
                            **os.environ, "PATH": f"{bin_dir}{os.pathsep}{os.environ['PATH']}",
                            "KHAOZ_NATIVE_FEED": str(root),
                            "KHAOZ_NATIVE_VERSION": "1.0.0", "NUGET_PACKAGES": str(out / "cache"),
                            "HEADLESS_PROBE_CWD": str(marker), "HEADLESS_REAL_MKDIR": shutil.which("mkdir"),
                            "HEADLESS_POISON_CWD": str(int(forbidden and loader_path == ".")),
                        }
                        if forbidden and loader_path == "../runtime":
                            (runtime / "libvulkan.so.1").touch()
                        result = subprocess.run([*run, "linux-x64", "jit", str(out), "--headless-linux", str(libraries), loader_path],
                                                cwd=source, env=environment, capture_output=True, text=True)
                        self.assertEqual(result.returncode, int(forbidden), result.stderr or result.stdout)
                        if forbidden:
                            self.assertFalse(marker.exists())
                        else:
                            self.assertEqual(Path(marker.read_text().strip()), out / "working")

    def test_same_count_cannot_replace_a_required_case(self):
        for suite, names in (("loader", LOADER_NAMES), ("ctest", CTEST_NAMES)):
            self.assertEqual(CHECK_RESULTS(results(suite, names), suite), len(names))
            for name in names:
                with self.subTest(suite=suite, name=name), self.assertRaises(ValueError):
                    CHECK_RESULTS(results(suite, ["unrelated" if item == name else item for item in names]), suite)

    def test_textured_golden_requires_named_passes_and_native_identity(self):
        primary = "KhaozEngine.Tests.Gpu.GoldenSnapshotTests.Golden3D_TexturedMesh"
        companion = "KhaozEngine.Tests.Gpu.GoldenSnapshotShaderTraceTests.Golden3D_TexturedMeshUsesOnlyBundledShaders"
        suite = "vulkan-textured-candidate"
        proof = {"mode": "candidate", "provider": "CppVulkanProvider", "device": "CppGpuDevice", "adapter": "llvmpipe (LLVM)",
                 "software_adapter": True, "validation_armed": True, "validation_errors": 0, "disposed": True}

        def run_result(override=None, skipped=None):
            report = results(suite, [primary, companion], skipped=skipped)
            for entry in report.findall("UnitTestResult"):
                receipt = proof if entry.get("testName") == primary else override
                if receipt is not None:
                    ET.SubElement(ET.SubElement(entry, "Output"), "StdOut").text = (
                        "KE_TEXTURED_GOLDEN_PROOF " + json.dumps(receipt))
            return report

        self.assertEqual(CHECK_RESULTS(run_result(proof), suite), 2)
        cases = (
            (None, None), ({**proof, "device": "OtherDevice"}, None), ({**proof, "provider": "OtherProvider"}, None),
            ({**proof, "adapter": "OtherAdapter"}, None), ({**proof, "software_adapter": False}, None),
            ({**proof, "validation_armed": False}, None), ({**proof, "validation_errors": 1}, None),
            ({**proof, "disposed": False}, None), (proof, primary),
        )
        for receipt, skipped in cases:
            with self.subTest(receipt=receipt, skipped=skipped), self.assertRaises(ValueError):
                CHECK_RESULTS(run_result(receipt, skipped), suite)

    def test_selected_ctest_domain_requires_each_declared_case(self):
        suite = "ctest"
        domain_cases = ["example.RequiredFirst", "example.RequiredSecond"]
        names = CTEST_NAMES + domain_cases
        with tempfile.TemporaryDirectory() as temp:
            native = Path(temp)
            declaration = native / "ci" / "required-ctest" / "example.txt"
            declaration.parent.mkdir(parents=True)
            declaration.write_text("\n".join(domain_cases) + "\n", encoding="utf-8")
            self.assertEqual(CHECK_RESULTS(results(suite, names), suite, "example", native), len(names))
            for name in domain_cases:
                with self.subTest(name=name), self.assertRaises(ValueError):
                    incomplete = results(suite, ["unrelated" if item == name else item for item in names])
                    CHECK_RESULTS(incomplete, suite, "example", native)

    def test_gpu_manifest_requires_each_case_in_its_job(self):
        abi = "gpu.Abi.DescriptorSize"
        driver = "gpu.Device.BufferTransfer"
        with tempfile.TemporaryDirectory() as temp:
            native = Path(temp)
            declaration = native / "ci" / "required-ctest" / "gpu.txt"
            declaration.parent.mkdir(parents=True)
            declaration.write_text(f"{abi}\n{driver}\n", encoding="utf-8")
            render_abi = "render.Abi.Descriptors"
            render_cpu = "render.Cpu.Packers"
            render_drivers = ["render.Device.Lifetime", "render.Device.Gfx"]
            (declaration.parent / "render.txt").write_text(
                "\n".join([render_abi, render_cpu, *render_drivers]) + "\n", encoding="utf-8")
            for suite, domains, names, required in (
                ("ctest", "gpu", CTEST_NAMES + [abi], abi),
                ("ctest-gpu-abi", "", [abi], abi),
                ("ctest-gpu", "", [driver], driver),
                ("ctest-gpu", "gpu", [driver], driver),
                *(("ctest-gpu", "gpu;render", [driver, *render_drivers], case) for case in render_drivers),
                *(("ctest", "gpu;render", CTEST_NAMES + [abi, render_abi, render_cpu], case)
                  for case in (render_abi, render_cpu)),
            ):
                with self.subTest(suite=suite, domains=domains):
                    self.assertEqual(CHECK_RESULTS(results("ctest", names), suite, domains, native), len(names))
                    for invalid in (["unrelated" if name == required else name for name in names], names + [required]):
                        with self.assertRaises(ValueError):
                            CHECK_RESULTS(results("ctest", invalid), suite, domains, native)

            headless = CTEST_NAMES + [abi, render_abi, render_cpu]
            metal_cases = ["gpu.Metal.Readback", "gpu.Metal.Draw"]
            (declaration.parent / "gpu-metal.txt").write_text("\n".join(metal_cases) + "\n", encoding="utf-8")
            macos_cases = ["render.Metal.Assets", "render.Metal.Gfx", "render.Metal.RecordingMeshes", *metal_cases]
            full_macos = headless + macos_cases
            self.assertEqual(CHECK_RESULTS(results("ctest", full_macos), "ctest", "gpu;render", native,
                                           rid="osx-arm64"), len(full_macos))
            for required in macos_cases:
                with self.subTest(required=required), self.assertRaises(ValueError):
                    incomplete = results("ctest", [name for name in full_macos if name != required])
                    CHECK_RESULTS(incomplete, "ctest", "gpu;render", native, rid="osx-arm64")
            linux = [*headless, "abi.GuardClearsTheUpperRegisterHalves"]
            self.assertEqual(CHECK_RESULTS(results("ctest", linux), "ctest", "gpu;render", native,
                                           rid="linux-x64"), len(linux))
            for report in (results("ctest", headless), results("ctest", linux, linux[-1], "SKIP_RETURN_CODE=77")):
                with self.assertRaises(ValueError):
                    CHECK_RESULTS(report, "ctest", "gpu;render", native, rid="linux-x64")

    def test_only_a_timestamp_case_may_skip_and_only_by_its_own_exit_code(self):
        native = SCRIPTS.parent
        registration = (native / "src/gpu/CMakeLists.txt").read_text(encoding="utf-8")
        declared = set(re.search(r"foreach\(case ([^)]*)\)\s*set_tests_properties\([^)]*SKIP_RETURN_CODE 77\)",
                                 registration)[1].split())
        metal = REQUIRED_TEST_GATE["domain_ctest_names"]("gpu-metal", native)
        timestamps = {name for name in metal if name.startswith("gpu.Metal.MetalTimestamp")}
        self.assertEqual({"gpu.Metal." + case for case in declared}, REQUIRED_TEST_GATE["TIMESTAMP_CTESTS"])
        self.assertLessEqual(REQUIRED_TEST_GATE["TIMESTAMP_CTESTS"], timestamps)
        self.assertIn("skipped_case_exit_code = 77;", (native / "tests/doctest_skip.hpp").read_text(encoding="utf-8"))

        abi, _ = REQUIRED_TEST_GATE["ctest_groups"]("gpu", native)
        later = "gpu.Metal.MetalTimestampOfALaterChange"
        names = sorted({*CTEST_NAMES, *abi, *metal, later})
        timestamp, other = min(REQUIRED_TEST_GATE["TIMESTAMP_CTESTS"]), min(metal - timestamps)
        for skipped, message, accepted in ((timestamp, "SKIP_RETURN_CODE=77", True),
                                           (timestamp, "Unable to find executable", False),
                                           (timestamp, "SKIP_REGULAR_EXPRESSION_MATCHED", False),
                                           (later, "SKIP_RETURN_CODE=77", False),
                                           (other, "SKIP_RETURN_CODE=77", False)):
            with self.subTest(skipped=skipped, message=message):
                report = results("ctest", names, skipped, message)
                if accepted:
                    self.assertEqual(len(names), CHECK_RESULTS(report, "ctest", "gpu", rid="osx-arm64"))
                else:
                    with self.assertRaises(ValueError):
                        CHECK_RESULTS(report, "ctest", "gpu", rid="osx-arm64")
        for fault in ("failure", "error"):
            with self.subTest(fault=fault), self.assertRaises(ValueError):
                report = results("ctest", names, timestamp, "SKIP_RETURN_CODE=77")
                ET.SubElement(next(case for case in report if case.get("name") == timestamp), fault, message="Failed")
                CHECK_RESULTS(report, "ctest", "gpu", rid="osx-arm64")

    def test_hosted_save_stop_suite_requires_an_explicit_opt_out(self):
        name = "worlddata.TilesSaveKills"
        verifier = REQUIRED_TEST_GATE["ctest_passed"]
        for message, output, required, expected in (
            ("SKIP_RETURN_CODE=77", "Hosted save process stops are disabled\n", False, True),
            ("SKIP_RETURN_CODE=77", "Hosted save process stops are disabled\n", True, False),
            ("SKIP_RETURN_CODE=77", "", False, False),
            ("Unable to find executable", "Hosted save process stops are disabled\n", False, False),
        ):
            with self.subTest(message=message, output=output, required=required):
                case = results("ctest", [name], name, message)[0]
                ET.SubElement(case, "system-out").text = output
                self.assertEqual(verifier(case, required), expected)

    def windows_world_data_check(self, build, apart, required):
        mode = r"uses: \./\.github/actions/native-windows-test\n        with:\n          mode: (\w+)\n"
        self.assertEqual((re.findall(mode, build), re.findall(mode, apart)), (["shipping"], ["worlddata"]))
        self.assertRegex(WINDOWS_ACTION.read_text(encoding="utf-8"), r"(?m)^        KE_SAVE_KILLS: '1'$")
        script = WINDOWS_SCRIPT.read_text(encoding="utf-8")
        self.assertRegex(script, r"(?m)^if \(\$Mode -in 'shipping', 'native'\) \{\n"
                                 r"    \$testSelection = @\('--without-tests', 'worlddata'\)\n\}$")
        world_data = re.search(r"\$required = @\(if \(\$Mode -eq 'worlddata'\) \{ '(\S+)' \} else \{ \$testSelection \}\)", script)
        self.assertIsNotNone(world_data)
        (results, options), = re.findall(required, script)
        self.assertTrue(options.endswith(" @required"), options)
        return results, options.replace("$domains", "$DOMAINS").replace("@required", world_data[1])

    @patch("sys.stdout", new_callable=StringIO)
    def test_native_build_refuses_a_skipped_save_stop_suite_on_every_platform(self, _output):
        name = "worlddata.TilesSaveKills"
        workflow = WORKFLOW.read_text(encoding="utf-8")
        builds = [job for job in self.workflow_jobs(workflow) if job.startswith("native-build-")]
        self.assertEqual(sorted(builds), sorted(f"native-build-{platform}" for platform in (
            "linux-x64", "linux-arm64", "osx-arm64", "win-x64")))
        first = self.workflow_job(workflow, builds[0])
        self.assertRegex(first, r"(?m)^    env: &native_build_env\n(?:      .+\n)*      KE_SAVE_KILLS: '1'$")
        self.assertRegex(first, r"(?m)^    steps: &native_build_steps$")
        for job in builds[1:]:
            with self.subTest(job=job):
                body = self.workflow_job(workflow, job)
                self.assertRegex(body, r"(?m)^    env: \*native_build_env$")
                self.assertRegex(body, r"(?m)^    steps: \*native_build_steps$")
        required = r"check-required-tests\.py (\S+) (--suite ctest .+)"
        apart = self.workflow_job(workflow, "native-worlddata")
        self.assertRegex(apart, r"(?m)^      KE_SAVE_KILLS: '1'$")
        self.assertIn("matrix: ${{ fromJSON(needs.scope.outputs.native-physics-matrix) }}", apart)
        in_build, checks = re.findall(required, first), re.findall(required, apart)
        self.assertEqual(["--without-tests worlddata" in options for _, options in in_build], [True, False])
        self.assertEqual((len(checks), "--require-cocoa" in in_build[1][1]), (1, True))
        checks += [in_build[1], self.windows_world_data_check(first, apart, required)]
        self.assertFalse([options for _, options in checks if "--without-tests" in options])
        cases = trace_cases("native")
        with tempfile.TemporaryDirectory() as directory:
            report = Path(directory) / "ctest.xml"
            for ran in (True, False):
                root = trace_report("native", cases)
                if not ran:
                    case = next(case for case in root if case.get("name") == name)
                    case.set("status", "notrun")
                    ET.SubElement(case, "skipped", message="SKIP_RETURN_CODE=77")
                    ET.SubElement(case, "system-out").text = "Hosted save process stops are disabled\n"
                ET.ElementTree(root).write(report)
                for _, options in checks:
                    arguments = [option.replace("$DOMAINS", "worlddata").replace("$RID", "osx-arm64")
                                 for option in shlex.split(options)]
                    with self.subTest(ran=ran, options=options):
                        run = subprocess.run([sys.executable, "-B", str(SCRIPTS / "check-required-tests.py"), str(report),
                                              *arguments], capture_output=True, text=True)
                        self.assertEqual(run.returncode == 0, ran, run.stderr)

    @staticmethod
    def registered_cases(text):
        """The cases that a listing registers on any system. A loop this cannot read leaves a name that is in no list."""
        text = re.sub(r"\b(set|list|function|endfunction|foreach|endforeach|add_test)\s*\(\s*", lambda call: f"{call[1].lower()}(", text, flags=re.IGNORECASE)
        lists = {}
        for name, values in re.findall(r"\b(?:set\(|list\((?:APPEND|PREPEND|INSERT)\s+)(\w+)\s+([^)]*)\)", text):
            lists.setdefault(name, []).extend(values.split())

        def expanded(loop):
            variable, source, values, body = loop.groups()
            whole = f"${{{variable}}}"
            cases = [case for name in values.split() for case in lists.get(name) or [whole]] if source == "LISTS" else values.split()
            return "\n".join(body.replace(whole, case) for case in cases)

        text = re.sub(r"\bfunction\(add_gpu_(?:case|suite) .*?\bendfunction\(\)", "", text, flags=re.DOTALL)
        text = re.sub(r"\bforeach\((\w+)\s+(?:IN\s+(ITEMS|LISTS)\s+)?([^)]*)\)(.*?)\bendforeach\([^)]*\)", expanded, text, flags=re.DOTALL)
        names = set(re.findall(r'\b(?:khaoz_add_doctest|add_gpu_case|add_test)\s*\(\s*(?:NAME\s+)?"?([^\s")]+)', text, re.IGNORECASE))
        for group, cases in re.findall(r"\badd_gpu_suite\((\w+)\s+([^)]*)\)", text):
            names.update(f"gpu.{group}.{case}" for case in cases.split())
        return names

    def test_every_registered_case_is_required(self):
        native = SCRIPTS.parent
        # The native gate runs this test for the files that it finds named here, by two parts of a folder and an ending.
        listings = {path for path in (native.parent / "native/src").rglob("*") if path.name == "CMakeLists.txt" or path.suffix == ".cmake"}
        beside = {native / "tests/CMakeLists.txt", native / "tests/audio/CMakeLists.txt"}
        self.assertEqual(beside, set((native / "tests").rglob("CMakeLists.txt")))
        registered = set().union(*(self.registered_cases(path.read_text(encoding="utf-8")) for path in listings | beside))
        rosters = {path.stem: REQUIRED_TEST_GATE["domain_ctest_names"](path.stem, native)
                   for path in (native / "ci/required-ctest").glob("*.txt")}
        decoder = {"audio_decoder", "audio_decoder_no_vorbis_lpc_to_lsp"}
        self.assertEqual({(domain, name) for domain, names in rosters.items() for name in names - decoder
                          if not name.startswith(domain.partition("-")[0] + ".")}, set())
        required = set().union(*rosters.values(), CTEST_NAMES, *(REQUIRED_TEST_GATE[name] for name in (
            "COCOA_TESTS", "METAL_RENDER_TESTS", "LINUX_X64_TESTS", "UNIX_PHYSICS_TESTS", "MAC_PHYSICS_TESTS")))
        # A step of Product CI runs the first one alone. The other passes by failing, which its own property requires.
        required |= {"platform.CocoaDeferredWarp", "doctest.RefusesEmptySelection"}
        self.assertEqual(registered, required)

    def test_cases_of_one_system_are_required_there(self):
        cases = {"deferred-cancel": ("linux-x64", "linux-arm64", "osx-arm64"), "first-touch": ("osx-arm64",)}
        names = {f"physics.AllocationFailure.{case}": systems for case, systems in cases.items()}
        shared = [*CTEST_NAMES, *REQUIRED_TEST_GATE["domain_ctest_names"]("physics", SCRIPTS.parent)]
        for rid in ("linux-x64", "linux-arm64", "osx-arm64", "win-x64"):
            here = [name for name, systems in names.items() if rid in systems]
            extra = sorted(REQUIRED_TEST_GATE["LINUX_X64_TESTS"]) if rid == "linux-x64" else []
            CHECK_RESULTS(results("ctest", [*shared, *extra, *here]), "ctest", "physics", rid=rid)
            for left_out in here:
                with self.subTest(rid=rid, left_out=left_out), self.assertRaisesRegex(ValueError, re.escape(left_out)):
                    ran = [*shared, *extra, *(name for name in here if name != left_out)]
                    CHECK_RESULTS(results("ctest", ran), "ctest", "physics", rid=rid)

    def test_ctest_gives_metal_and_the_window_server_to_one_case_at_a_time(self):
        # The Vulkan driver of a Mac compiles its shaders with Metal.
        native = SCRIPTS.parent
        rosters = {path.stem: REQUIRED_TEST_GATE["domain_ctest_names"](path.stem, native)
                   for path in (native / "ci/required-ctest").glob("*.txt")}
        shared = rosters["gpu-metal"] | REQUIRED_TEST_GATE["COCOA_TESTS"] | REQUIRED_TEST_GATE["METAL_RENDER_TESTS"]
        driver = set().union(*(REQUIRED_TEST_GATE["ctest_groups"](domain, native)[1] for domain in ("gpu", "render")))
        names = sorted(shared.union(*rosters.values()))
        for system, locked in (("Darwin", shared | driver), ("Linux", shared)):
            with self.subTest(system=system):
                locks = self.ctest_locks(native, names, system)
                self.assertEqual(sorted(locks), names)
                self.assertEqual({name for name, held in locks.items() if held}, locked)
                self.assertEqual(len({tuple(held) for held in locks.values() if held}), 1)

        registration = "".join(path.read_text(encoding="utf-8") for path in (native / "src").rglob("CMakeLists.txt"))
        direct = re.findall(r"add_test\(\s*NAME\s+\"?([\w.]*[.](?:(?:Metal|Device|Wait)[.]|Cocoa)[\w.]*)", registration)
        self.assertEqual(direct, re.findall(r"khaoz_lock_mac_display\(([\w.]+)\)", registration))

    @staticmethod
    def ctest_locks(native, names, system):
        with tempfile.TemporaryDirectory() as directory:
            source, build = Path(directory) / "source", Path(directory) / "build"
            source.mkdir()
            (source / "CMakeLists.txt").write_text(
                "cmake_minimum_required(VERSION 3.28)\nproject(rosters LANGUAGES NONE)\nenable_testing()\n"
                f"set(CMAKE_SYSTEM_NAME {system})\n"
                f'include("{(native / "cmake/Doctest.cmake").as_posix()}")\n'
                + "".join(f"khaoz_add_doctest({name} 1)\n" for name in names))
            subprocess.run(["cmake", "-S", source, "-B", build, "-G", "Ninja"], capture_output=True, check=True)
            listing = json.loads(subprocess.check_output(["ctest", "--test-dir", build, "--show-only=json-v1"]))
        return {test["name"]: [value for row in test["properties"] if row["name"] == "RESOURCE_LOCK" for value in row["value"]]
                for test in listing["tests"]}

    def test_sanitized_driver_step_keeps_leaks_on_and_requires_every_driver_case(self):
        gpu_cases = [line for line in (SCRIPTS.parent / "ci/required-ctest/gpu.txt").read_text().splitlines()
                     if line.startswith(("gpu.Device.", "gpu.Wait."))]
        render_cases = [line for line in (SCRIPTS.parent / "ci/required-ctest/render.txt").read_text().splitlines()
                        if line.startswith("render.Device.")]
        cases = [*gpu_cases, *render_cases]
        with tempfile.TemporaryDirectory() as directory:
            temp = Path(directory)
            fixture = temp / "ctest-fixture.py"
            fixture.write_text("""
import json
import os
from pathlib import Path
import re
import sys
import xml.etree.ElementTree as ET

def options(variable):
    return dict(option.split("=", 1) for option in os.environ[variable].split(":"))

labels = sys.argv[sys.argv.index("-L") + 1]
assert re.fullmatch(labels, "gpu-driver")
assert not re.fullmatch(labels, "gpu-abi")
assert os.environ["KE_VULKAN_DEVICE"] == "llvmpipe"
assert options("ASAN_OPTIONS")["detect_leaks"] == "1"
assert options("ASAN_OPTIONS")["abort_on_error"] == "1"
assert options("UBSAN_OPTIONS")["halt_on_error"] == "1"
leak_options = options("LSAN_OPTIONS")
assert int(leak_options["exitcode"]) != 0
suppressions = Path(leak_options["suppressions"]).read_text().splitlines()
modules = {line.strip() for line in suppressions if line.strip() and not line.lstrip().startswith("#")}
assert modules <= {"leak:libvulkan_lvp.so", "leak:libLLVM.so.20.1",
                   "leak:libvulkan.so.1", "leak:libVkLayer_khronos_validation.so"}

suite = ET.Element("testsuite")
for case in json.loads(os.environ["NATIVE_DRIVER_CASES"]):
    ET.SubElement(suite, "testcase", name=case, status="run")
ET.ElementTree(suite).write(sys.argv[sys.argv.index("--output-junit") + 1])
""")
            ctest = temp / "ctest"
            ctest.write_text('#!/bin/sh\nexec "$NATIVE_TEST_PYTHON" "$NATIVE_CTEST_FIXTURE" "$@"\n')
            ctest.chmod(0o700)
            env = {**os.environ, "PATH": f"{temp}{os.pathsep}{os.environ['PATH']}",
                   "NATIVE_TEST_PYTHON": sys.executable, "NATIVE_CTEST_FIXTURE": str(fixture),
                   "ASAN_OPTIONS": "detect_leaks=0", "UBSAN_OPTIONS": "halt_on_error=0"}
            command = ["sh", str(SCRIPTS / "test-sanitized-gpu-driver.sh"), str(temp), str(temp / "driver.xml"),
                       "gpu;render"]
            for missing in (None, gpu_cases[-1], *render_cases):
                with self.subTest(missing=missing):
                    reported = [case for case in cases if case != missing]
                    result = subprocess.run(command, env={**env, "NATIVE_DRIVER_CASES": json.dumps(reported)},
                                            capture_output=True, text=True)
                    self.assertEqual(int(missing is not None), result.returncode, result.stderr)

    def test_gpu_manifest_rejects_an_empty_abi_or_driver_group(self):
        abi = "gpu.Abi.DescriptorSize"
        driver = "gpu.Device.BufferTransfer"
        with tempfile.TemporaryDirectory() as temp:
            native = Path(temp)
            declaration = native / "ci" / "required-ctest" / "gpu.txt"
            declaration.parent.mkdir(parents=True)
            declaration.write_text(f"{abi}\n{driver}\n", encoding="utf-8")
            self.assertEqual(CHECK_RESULTS(results("ctest", CTEST_NAMES + [abi]), "ctest", "gpu", native),
                             len(CTEST_NAMES) + 1)
            self.assertEqual(CHECK_RESULTS(results("ctest", [driver]), "ctest-gpu", native=native), 1)
            for manifest in (abi, driver):
                declaration.write_text(manifest + "\n", encoding="utf-8")
                for suite, names, domains in (
                    ("ctest", CTEST_NAMES + ([abi] if manifest == abi else []), "gpu"),
                    ("ctest-gpu-abi", CTEST_NAMES + ([abi] if manifest == abi else []), ""),
                    ("ctest-gpu", [driver if manifest == driver else "unrelated"], ""),
                ):
                    with self.subTest(manifest=manifest, suite=suite), self.assertRaises(ValueError):
                        CHECK_RESULTS(results("ctest", names), suite, domains, native)

    def test_required_cases_must_execute_and_pass(self):
        for suite, names in (("loader", LOADER_NAMES), ("ctest", CTEST_NAMES)):
            self.assertEqual(CHECK_RESULTS(results(suite, names), suite), len(names))
            with self.subTest(suite=suite), self.assertRaises(ValueError):
                CHECK_RESULTS(results(suite, names, skipped=names[0]), suite)

    def test_the_cases_of_a_domain_run_in_one_job_only(self):
        world, others = (sorted(REQUIRED_TEST_GATE["domain_ctest_names"](domain, SCRIPTS.parent)) for domain in ("worlddata", "physics"))
        base = [*CTEST_NAMES, *others]
        check = dict(domains="physics;worlddata", without_tests=("worlddata",))
        self.assertEqual(CHECK_RESULTS(results("ctest", base), "ctest", **check), len(base))
        for names in (base[:-1], [*base, world[0]]):
            with self.subTest(last=names[-1]), self.assertRaises(ValueError):
                CHECK_RESULTS(results("ctest", names), "ctest", **check)
        with self.assertRaises(ValueError):
            CHECK_RESULTS(results("ctest", base), "ctest", check["domains"])

    def test_registered_managed_project_must_execute_a_native_case(self):
        suite = "managed"
        self.assertEqual(CHECK_RESULTS(results(suite, ["native case"]), suite), 1)
        with self.assertRaises(ValueError):
            CHECK_RESULTS(results(suite, []), suite)

    def test_prebuilt_managed_projects_require_results_from_vstest(self):
        driver = runpy.run_path(str(SCRIPTS / "run-managed-tests.py"))
        run = driver["run_managed_tests"]

        def vstest(command, **kwargs):
            self.assertEqual(command[:2], ["dotnet", "vstest"])
            self.assertIn(f"/TestCaseFilter:{driver['NATIVE_FILTER']}", command)
            self.assertEqual(kwargs["env"]["KE_NATIVE_TESTS"], "1")
            output = Path(next(arg.partition(":")[2] for arg in command if arg.startswith("/ResultsDirectory:")))
            output.mkdir(parents=True)
            ET.ElementTree(results("managed", cases)).write(output / "native.trx")

        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            project = root / "Quick.Tests.csproj"
            project.write_text("<Project/>")
            assembly = root / "bin/Release/net10.0/Quick.Tests.dll"
            assembly.parent.mkdir(parents=True)
            assembly.touch()
            with patch.dict(run.__globals__, {"ROOT": root}), \
                    patch("subprocess.run", side_effect=vstest), \
                    patch.dict(run.__globals__, {"current_library_digest": lambda *_: "digest",
                                                "stage_test_output": lambda *args, **kwargs: None}):
                # Keep the real required-results checker while the test host returns a fixture TRX.
                with patch("runpy.run_path", return_value=REQUIRED_TEST_GATE):
                    cases = ["A native case"]
                    run([project.name], root, prebuilt_domains="physics")
                    cases = []
                    with self.assertRaises(ValueError) as stopped:
                        run([project.name], root, prebuilt_domains="physics")
                    print(f"Empty prebuilt project: {stopped.exception}", flush=True)

    def test_prebuilt_managed_projects_refuse_other_library_bytes(self):
        from managed_test_output import check_library_copies
        from native_stage import LIBRARIES, sha256

        with tempfile.TemporaryDirectory() as directory:
            output = Path(directory)
            name = LIBRARIES["osx-arm64"]
            flat = output / name
            runtime = output / "runtimes/osx-arm64/native" / name
            runtime.parent.mkdir(parents=True)
            flat.write_bytes(b"current Mac library")
            runtime.write_bytes(flat.read_bytes())
            digest = sha256(flat)
            check_library_copies(output, digest)
            for fault in (None, b"stale Mac library", b"\x7fELF Linux library"):
                with self.subTest(fault=fault):
                    if fault is None:
                        runtime.unlink()
                    else:
                        runtime.write_bytes(fault)
                    with self.assertRaises(ValueError) as stopped:
                        check_library_copies(output, digest)
                    print(f"Library copy fault {fault!r}: {stopped.exception}", flush=True)

    def test_registered_managed_project_refuses_skipped_cases(self):
        suite = "managed"
        names = ["passing native case", "second native case"]
        self.assertEqual(CHECK_RESULTS(results(suite, names), suite), 2)
        with self.assertRaises(ValueError):
            CHECK_RESULTS(results(suite, names, skipped=names[1]), suite)

    def test_managed_render_packet_requires_the_named_round_trip(self):
        suite = "managed-gpu-render-packet"
        case = "KhaozEngine.Tests.Render3D.NativeFramePacketTests.WriterRoundTripsThroughNativePrepare"
        scene_cases = [
            "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanFramePreparesAndRecordsAnAnchoredPacket",
            "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanSceneResolvesItsRegisteredProgram",
            "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanSceneMirrorsSupportedAssetsAndKeepsGapLoads",
            "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanSceneMirrorsSkinnedMeshesAndTheirViews",
            "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.WarmVulkanBackHalfAllocatesNoManagedBytes",
            *canvas_cases("Vulkan"),
        ]
        names = [case, *scene_cases]
        self.assertEqual(CHECK_RESULTS(results(suite, names), suite), len(names))
        with self.assertRaises(ValueError):
            CHECK_RESULTS(results(suite, ["unrelated passing case", *scene_cases]), suite)
        with self.assertRaises(ValueError):
            CHECK_RESULTS(results(suite, names, skipped=case), suite)

    def test_sanitized_renderer_requires_every_paired_case(self):
        suite = "vulkan-paired-renderer"
        prefix = "KhaozEngine.Tests.Gpu.NativeRendererParityTests."
        cases = [
            prefix + "ManagedCaptureControlReachesFullResolutionComparison(differentMesh: False)",
            prefix + "ManagedCaptureControlReachesFullResolutionComparison(differentMesh: True)",
            prefix + "PairedCaptureChecksTheRealPacketsBeforeRecordingNative(changeNativeInput: False)",
            prefix + "PairedCaptureChecksTheRealPacketsBeforeRecordingNative(changeNativeInput: True)",
            "KhaozEngine.Tests.Gpu.NativePointShadowTests.PointShadowsMatchManagedPixelsAtlasesAndUploads"
            '(scenario: "combined")',
            *(f"KhaozEngine.Tests.Gpu.NativeRendererWave6Tests.OccludedFramesResolveLikeManaged({arguments})"
              for arguments in ('preset: Native, entry: "split", outline: False',
                                'preset: Native, entry: "fused", outline: True',
                                'preset: Quality, entry: "split", outline: True',
                                'preset: Performance, entry: "fused", outline: False',
                                'preset: Native, entry: "fine", outline: True',
                                'preset: Quality, entry: "fine", outline: False')),
            *(f"KhaozEngine.Tests.Gpu.NativeRendererCharacterTests.ACharacterSceneMatchesManagedOnEveryFrame({arguments})"
              for arguments in ('image: "resolved", cpuSkinning: False', 'image: "resolved", cpuSkinning: True',
                                'image: "msaa", cpuSkinning: False')),
            *("KhaozEngine.Tests.Gpu.NativeRendererSkinnedShadowTests.CastingSkinsMatchManagedMapsAndPixels"
              f'(row: "combined", cpuSkinning: {cpu})' for cpu in ("False", "True")),
        ]
        self.assertEqual(CHECK_RESULTS(results(suite, cases), suite), len(cases))
        for missing in cases:
            with self.subTest(missing=missing), self.assertRaises(ValueError):
                CHECK_RESULTS(results(suite, [name for name in cases if name != missing]), suite)
        with self.assertRaises(ValueError):
            CHECK_RESULTS(results(suite, cases, skipped=cases[0]), suite)

    def test_native_renderer_dispatch_requires_both_rows_of_an_alternate_scene(self):
        alternate = ('KhaozEngine.Tests.Gpu.NativeRendererFirstFrameTests.P1SceneMatchesManagedPixels'
                     '(name: "Golden_AtmosphereOffMatchesExistingScene", alternate: True)')
        default = alternate.replace("alternate: True", "alternate: False")
        packed_image_alternate = alternate.replace(
            "NativeRendererFirstFrameTests.P1SceneMatchesManagedPixels",
            "NativeRendererPackedImageTests.PreparedImagesMatchManagedUploads")
        scissor_handoff = ("KhaozEngine.Tests.Gpu.NativeSceneRecordingScissorTests."
                           "ManagedScissorAfterNativeSceneUsesTheReboundTarget(extent: 16)")
        settings_parity = ("KhaozEngine.Tests.Gpu.NativeRendererSettingsTests."
                           "SettingsDrawNativelyWithinThePairedPixelBar(row: 32)")
        temporal_settings_parity = settings_parity.replace("row: 32", "row: 55")
        tile_edit = ("KhaozEngine.Tests.Gpu.NativeRendererTileWorldEditTests."
                     "AnEditOfALoadedWorldReachesTheNativeImage(width: 80, height: 56)")
        for suite in ("metal-native-renderer", "vulkan-native-renderer", "windows-vulkan-native-renderer"):
            with self.subTest(suite=suite):
                cases = sorted(REQUIRED_TEST_GATE["REQUIRED"][suite])
                self.assertEqual(len(cases), RENDERER_CASES,
                                 f"{suite} now holds {len(cases)} required cases. When the change means to add or remove "
                                 f"tests, set RENDERER_CASES in native/scripts/test_native_ci.py to {len(cases)}")
                self.assertIn(scissor_handoff, cases)
                backend = "Metal" if suite == "metal-native-renderer" else "Vulkan"
                for case in canvas_cases(backend):
                    self.assertIn(case, cases)
                self.assertEqual(sum("NativeRendererVertexEffectsTests." in case for case in cases), 22)
                self.assertEqual(sum("NativeRendererParticleTests." in case for case in cases), 18)
                for contract in (settings_parity, temporal_settings_parity, tile_edit):
                    self.assertTrue(contract in cases, contract)
                    with self.subTest(contract=contract), self.assertRaises(ValueError):
                        CHECK_RESULTS(results(suite, [name for name in cases if name != contract]), suite)
                with self.assertRaises(ValueError):
                    CHECK_RESULTS(results(suite, cases + [settings_parity]), suite)
                with self.assertRaises(ValueError):
                    CHECK_RESULTS(results(suite, cases, skipped=settings_parity), suite)
                for effect in REQUIRED_TEST_GATE["P7_EFFECTS_CASES"]:
                    with self.subTest(effect=effect), self.assertRaises(ValueError):
                        CHECK_RESULTS(results(suite, [name for name in cases if name != effect]), suite)
                self.assertIn(default, cases)
                self.assertIn(alternate, cases)
                self.assertIn(packed_image_alternate, cases)
                self.assertEqual(CHECK_RESULTS(results(suite, cases), suite), len(cases))

                without_alternate = [name for name in cases if name != alternate]
                with self.assertRaises(ValueError):
                    CHECK_RESULTS(results(suite, without_alternate + ["UnrelatedPassingFact"]), suite)
                with self.assertRaises(ValueError):
                    CHECK_RESULTS(results(suite, without_alternate + [default]), suite)
                with self.assertRaises(ValueError):
                    CHECK_RESULTS(results(suite, cases, skipped=alternate), suite)
                with self.assertRaises(ValueError):
                    CHECK_RESULTS(results(suite, cases, skipped=packed_image_alternate), suite)
                with self.assertRaises(ValueError):
                    CHECK_RESULTS(results(suite, [name for name in cases if name != scissor_handoff]), suite)

    def test_renderer_fault_receipt_requires_each_scenario(self):
        suite = "managed-gpu-render-faults"
        cases = [
            *(
                "KhaozEngine.Tests.Gpu.Render3DSnapshotBackendGpuTests."
                f"CaptureReportsOptInGpuTimeWhenTheDeviceCanSupplyIt(renderer: {renderer}, disableTimestamps: {disabled})"
                for renderer in ("Managed", "Native") for disabled in (False, True)
            ),
            "KhaozEngine.Tests.Gpu.NativeShadowAtlasFaultTests."
            "RefusedMaterialSamplerKeepsBothReceiverSetsUntilRequestChanges(requested: 4)",
            "KhaozEngine.Tests.Gpu.NativeShadowAtlasFaultTests."
            "DisablingShadowsReleasesMaskedAlbedoAfterCompletion(discardRecord: False)",
            "KhaozEngine.Tests.Gpu.NativeShadowAtlasFaultTests."
            "DisablingShadowsReleasesMaskedAlbedoAfterCompletion(discardRecord: True)",
            *(
                "KhaozEngine.Tests.Gpu.NativeShadowAtlasFaultTests."
                f"ARefusedDissolvingRouteLeavesTheCascadesForTheRetry(fault: {fault}, creation: {creation})"
                for fault, creation in ((112, 1), (112, 2), (112, 3), (111, 1), (111, 2), (111, 3), (111, 4), (111, 5))
            ),
            *(
                "KhaozEngine.Tests.Gpu.NativeShadowAtlasFaultTests."
                f"ARefusedDissolvingPointCasterLeavesNoAtlasUntilTheRequestChanges({arguments})"
                for arguments in ("fault: 112, creation: 3, managedCreation: 2", "fault: 112, creation: 4, managedCreation: 3",
                                  *(f"fault: {fault}, creation: {creation}, managedCreation: {creation}"
                                    for fault, creations in ((112, (5, 6, 7)), (111, (1, 2, 3)), (114, (1, 2)))
                                    for creation in creations))
            ),
            *(
                "KhaozEngine.Tests.Gpu.NativeShadowAtlasFaultTests."
                f'ARefusedLoadLeavesNothingBehindAndLoadsOnARetry'
                f'(load: "{load}", buffers: {buffers}, images: {images}, descriptors: {descriptors})'
                for load, buffers, images, descriptors in (
                    ("load", 2, False, True), ("view", 1, False, False), ("displaced view", 2, False, False),
                    ("prop", 13, True, True), ("ground", 4, True, True), ("splat", 4, True, True))
            ),
            *(
                "KhaozEngine.Tests.Gpu.NativeResidencyFaultTests."
                f'AnAdmittedPayloadIsOnTheDeviceOnce(input: "{name}", images: {images}, buffers: {buffers}, '
                f"sets: {sets}, managedSets: {managed}, managedSamplers: {samplers})"
                for name, images, buffers, sets, managed, samplers in (
                    ("model", 4, 4, 1, 3, 0), ("pool", 0, 4, 1, 0, 0), ("ground", 1, 4, 1, 1, 1), ("plants", 0, 2, 1, 1, 0))
            ),
            *(
                "KhaozEngine.Tests.Gpu.NativeResidencyFaultTests."
                f'ARefusedUploadLeavesNothingAndItsRetryPublishes(input: "{name}", kind: {kind}, fault: {fault})'
                for name, kinds in (("model", (0, 1, 2, 3)), ("ground", (0, 1, 2, 3)), ("plants", (1, 2, 3)))
                for kind, fault in ((0, 110), (1, 114), (2, 111), (3, 122)) if kind in kinds
            ),
            "KhaozEngine.Tests.Gpu.NativeResidencyFaultTests.ARefusedGroundSamplerLeavesNothingAndItsRetryPublishes(mipLodBias: 3)",
            *(
                f'KhaozEngine.Tests.Gpu.NativeResidencyFaultTests.AMapUploadLeavesNothingWhereverItIsCancelled(input: "{name}", step: {step})'
                for name, step in (("ground", 1511), ("plants", 487))
            ),
            *(
                "KhaozEngine.Tests.Gpu.NativeResidencyFaultTests."
                f'AnUnloadWaitsForNoDeviceAndFreesBehindItsLastFrame(unloaded: "{unloaded}")'
                for unloaded in ("skin", "texture", "upload", "burst")
            ),
            "KhaozEngine.Tests.Gpu.NativeResidencyFaultTests."
            "WhatAFrameDrewGivesItsMemoryBackWithItsReservation(images: 5)",
            "KhaozEngine.Tests.Gpu.NativeResidencyFaultTests.ALargeArrayTakesTheSecondPlaceAndIsRefusedWithoutOne(side: 1024)",
            "KhaozEngine.Tests.Gpu.NativeGradeFaultTests.GradeSetRefusalKeepsPlainToneUntilTheLookChanges(extent: 64)",
            *(
                "KhaozEngine.Tests.Gpu.NativeGradeFaultTests."
                f'{method}(failure: "{failure}")'
                for method in ("AnUnrecordedGradeFailureLeavesLaterLooksGraded",
                               "AGradeFailureThatCannotBeLoggedKeepsTheView")
                for failure in ("build", "record")
            ),
            "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests."
            "RefusedTargetReplacementKeepsTheGenerationAndEndsTheCaptureSource(extent: 32)",
            "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.FailedFieldReplacementKeepsFullQuality(fault: 75)",
            "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.FailedFieldReplacementKeepsFullQuality(fault: 106)",
            "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.RefusedDecalGrowthKeepsTheRecordedStream(fault: 76)",
            "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.RefusedDecalGrowthKeepsTheRecordedStream(fault: 106)",
            *(
                "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests."
                f"ARefusedWaterResourceIsReleasedAndTheRetryDraws(grid: {grid}, fault: {fault}, resources: {resources})"
                for grid, fault, resources in (("CameraFocused", 110, 3), ("CameraFocused", 114, 5),
                                               ("CameraFocused", 111, 1), ("CameraFocused", 112, 1),
                                               ("Clipmap", 114, 5), ("Clipmap", 111, 2), ("Clipmap", 112, 2))
            ),
            *(
                "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests."
                f"RefusedWaterGrowthKeepsTheRecordedPlanes(grid: {grid}, creation: {creation})"
                for grid, creations in (("CameraFocused", 3), ("Clipmap", 4))
                for creation in range(1, creations + 1)
            ),
            *(
                "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests."
                f'AReplacedShadowAtlasLeavesWithTheWaterSetThatNamedIt(grid: {grid}, water: "{water}")'
                for grid, water in (("CameraFocused", "gone"), ("CameraFocused", "culled"),
                                    ("CameraFocused", "gone after a refused record"), ("Clipmap", "gone"))
            ),
            "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.ASubmittedRefusalCostsTheClipmapGridsItWrote(extent: 48)",
            *(
                "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests."
                f'ASubmittedRefusalCostsTheImageItDrewOver(change: "{change}")'
                for change in ("box under the sun", "skin under the sun", "box beside a lamp", "atmosphere")
            ),
            *(
                "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests."
                f'ARefusedColumnResourceLeavesTheRecordedFrameAndTheRetryDraws(change: "{change}", fault: {fault})'
                for change, faults in (("first water", (110, 114, 111, 112)), ("opted in", (110, 111)),
                                       ("replaced targets", (110, 111, 112)))
                for fault in faults
            ),
            "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.TheColumnCopyLivesAsLongAsManagedKeepsIt(extent: 48)",
            *(
                "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests."
                f'ARefusedFieldUploadLeavesTheRecordedFrameAndTheRetryLoads(upload: "{upload}", kept: {kept})'
                for upload, kept in (("lattice", 0), ("facets", 0), ("first bathymetry", 1), ("replaced bathymetry", 0))
            ),
            *(
                "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests."
                f'ARefusedFieldBindingLeavesTheRecordedFrameAndTheRetryDraws(change: "{change}", fault: {fault}, resources: {resources})'
                for change, fault, resources in (("first fields", 111, 2), ("first fields", 112, 2), ("other fields", 111, 2),
                                                 ("other bathymetry", 111, 3))
            ),
            "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.FieldsLiveAsLongAsManagedKeepsThem(extent: 48)",
            "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.AFieldSetLeavesWithTheFirstFrameThatDoesNotReadTheField(extent: 48)",
            *(
                "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests."
                f"ARefusedVolumeUploadKeepsTheRecordedLightAndTheRetryDraws(later: {later})" for later in ("False", "True")
            ),
            *(
                "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests."
                f"ARefusedCausticGrowthKeepsTheRecordedAtlasesAndTheRetryDraws(later: {later}, fault: {fault}, creations: {creations})"
                for later, faults in (("False", ((110, 2), (114, 3), (111, 4), (112, 3))), ("True", ((110, 2), (114, 3), (111, 4))))
                for fault, creations in faults
            ),
            "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.AReplacedCausticAtlasLeavesWithAViewThatDrawsNone(extent: 48)",
            *(
                "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests."
                f"ASubmittedRefusalLeavesNoCausticAtlasThatNoRecordDrew(bodies: {bodies})" for bodies in (1, 6)
            ),
            *(
                "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests."
                f"ARefusedOceanShapeKeepsTheRecordedSeaAndTheRetryMatchesManaged(later: {later}, fault: {fault}, creations: {creations})"
                for later in ("False", "True")
                for fault, creations in ((110, 2), (114, 3), (111, 4), (112, 2))
            ),
            "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests."
            "ARefusedSpectrumKeepsTheRecordedSeaAndAReplacedOneOutlivesItsFrames(extent: 48)",
            *(
                "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests."
                f"ARecordRefusedAfterTheKernelsCostsTheFoamOneStepOnlyWhenItIsSubmitted(submitted: {submitted})"
                for submitted in ("True", "False")
            ),
            *(
                "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests."
                f"OnlyManagedDrainsTheDeviceForAnOcean(renderer: {renderer})" for renderer in ("Managed", "Native")
            ),
            "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.ARefusedWaterDomainLeavesItsMeshWithoutOneAndTheRetryLoads(extent: 48)",
            *(
                "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests."
                f"ARefusedSurfaceResourceKeepsTheRecordedFrameAndTheRetryMatchesManaged(later: {later}, fault: {fault}, "
                f"creations: {creations})" for later, faults in (("False", ((114, 2), (111, 3), (112, 1))), ("True", ((114, 2), (111, 3))))
                for fault, creations in faults
            ),
            "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.ADomainSetLeavesWithTheFirstFrameThatDoesNotReadTheDomain(extent: 48)",
            "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.AReplacedSlotBufferLeavesWithTheSetOfTheProgramThatSitsOut(extent: 48)",
            'KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.AReplacedFrameBufferLeavesWithTheSetOfTheArmThatSitsOut(grown: "lights")',
            'KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.AReplacedFrameBufferLeavesWithTheSetOfTheArmThatSitsOut(grown: "keyed draws")',
            "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests."
            "RefusedQueueWithdrawalKeepsTheRecordedBindings(withdrawalFault: 109)",
            "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.FailedFirstCaptureReleasesItsSnapshot(extent: 32)",
            "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.ARefusedResolveKeepsTheRecordedHistory(preset: Native)",
            "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.ARefusedResolveKeepsTheRecordedHistory(preset: Performance)",
            "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.AFourAttachmentDeviceResolvesLikeManaged(preset: Native)",
            "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.AFourAttachmentDeviceResolvesLikeManaged(preset: Performance)",
            *(
                "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests."
                f'ResolveSetsLeaveWithTheImagesTheyName(change: "{change}")'
                for change in ("outline", "fine scene format", "outlined resolve", "scene format", "distortion", "distortion quality", "later view", "fine later view")
            ),
            *(
                "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests."
                f"RefusedResizeFallsBackOnBothRenderers(resized: 40, retried: {retried}, fault: {fault})"
                for retried in (40, 32)
                for fault in (75, 106)
            ),
            *(
                "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests."
                f'RefusedOcclusionDrawsTheOrdinaryFrameUntilAResize(fault: {fault}, creation: {creation}, refused: "first view")'
                for fault, creations in ((76, 1), (110, 2), (111, 2), (112, 8))
                for creation in range(1, creations + 1)
            ),
            *(
                "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests."
                f'RefusedOcclusionDrawsTheOrdinaryFrameUntilAResize(fault: 76, creation: 1, refused: "{refused}")'
                for refused in ("later view", "two sizes")
            ),
            *(
                "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests."
                f'RefusedOcclusionDrawsTheOrdinaryFrameUntilAResize(fault: 112, creation: {creation}, refused: "still view")'
                for creation in (4, 5, 6)
            ),
            *(
                "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.ARefusedSkinnedCasterLeavesTheMapsForTheRetry"
                f'(frame: "{frame}", cpuSkinning: {cpu}, buffers: {buffers}, sets: {sets}, pipelines: {pipelines})'
                for frame, cpu, buffers, sets, pipelines in (
                    ("cascades", "False", 1, 2, 3), ("cascades", "True", 0, 3, 2), ("grown cascades", "False", 1, 1, 0),
                    ("grown unseen cascades", "False", 3, 2, 0),
                    ("lamp", "False", 0, 1, 0), ("grown lamp", "False", 1, 1, 0))
            ),
            *(
                "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests."
                f"ARefusedTransientAtlasIsHeldUntilTheSkinsAskForOtherRows(cpuSkinning: {cpu})"
                for cpu in ("False", "True")
            ),
            *(
                "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.ARefusedSkinMotionLeavesTheLastPosesForTheRetry"
                f'(frame: "{frame}", cpuSkinning: {cpu}, buffers: {buffers}, sets: {sets}, pipelines: {pipelines})'
                for frame, cpu, buffers, sets, pipelines in (
                    ("first", "False", 1, 3, 2), ("first", "True", 1, 1, 2), ("grown", "False", 1, 1, 0), ("grown", "True", 2, 0, 0))
            ),
            *(
                "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.ARefusedHighlightLeavesNothingBehindAndTheRetryDraws"
                f'(frame: "{frame}", buffers: {buffers}, images: {images}, sets: {sets}, pipelines: {pipelines})'
                for frame, buffers, images, sets, pipelines in (
                    ("first", 3, 7, 7, 4), ("grown", 2, 0, 3, 0), ("another group", 1, 0, 2, 0))
            ),
            *(
                "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.RefusedVertexEffectPreservesTheLastFrameAndRetries"
                f'(effect: "{effect}", route: "{route}", fault: {fault}, creation: {creation})'
                for effect, route, fault, creations in (
                ("billboard", "first", 114, (1, 2, 3)), ("billboard", "first", 112, (1, 2)),
                ("billboard", "first", 111, (1, 2)), ("billboard", "growth", 114, (1,)),
                ("beam", "first", 114, (1, 2)), ("beam", "first", 112, (1,)),
                ("beam", "first", 111, (1,)), ("beam", "motion", 112, (1,)), ("beam", "growth", 114, (1,)),
                ("trail", "first", 114, (1, 2, 3)), ("trail", "first", 112, (1, 2)),
                ("trail", "first", 111, (1, 2)), ("trail", "motion", 112, (1, 2)), ("trail", "growth", 114, (1,)),
                ("overlay mesh", "first", 114, (1,)), ("overlay mesh", "first", 112, (1,)),
                ("overlay mesh", "first", 111, (1,)), ("overlay mesh", "motion", 112, (1,)),
                ("overlay mesh", "growth", 114, (1,)), ("overlay mesh", "growth", 111, (1,)),
                ("textured billboard", "first", 114, (1, 2)), ("textured billboard", "first", 112, (1, 2)),
                ("textured billboard", "first", 111, (1, 2)), ("textured billboard", "motion", 112, (1, 2)),
                ("textured billboard", "growth", 114, (1,)),
                )
                for creation in creations
            ),
            "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.RefusedTextureUploadLeavesItsSlotAvailableForRetry(fault: 122)",
            *(
                f'KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.UnpublishedBillboardTextureLeavesItsSets(path: "{path}")'
                for path in ("idle", "prepared", "between frames")
            ),
            *(
                "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.RefusedDebugEffectKeepsTheRecordedFrameAndRetries"
                f'(stage: "{stage}", fault: {fault}, creation: {creation})'
                for stage, fault, creation in (
                    ("depth vertex", 114, 1), ("depth uniform", 114, 2),
                    ("fill vertex", 114, 1), ("fill uniform", 114, 2),
                    ("depth pipeline", 112, 1), ("fill pipeline", 112, 1),
                    ("depth grown", 114, 1), ("fill grown", 114, 1))
            ),
            *(
                "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests."
                f'ARefusedInteriorFieldKeepsTheRecordedCutAndTheRetryDraws(field: "{field}")' for field in ("first", "replaced")
            ),
            *(
                "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests."
                f'ARefusedInteriorSetKeepsTheRecordedCutAndTheRetryDraws(next: "{following}", sets: {sets})'
                for following, sets in (("first", 7), ("another", 6), ("none", 6))
            ),
            "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.AnInteriorFieldLivesAsLongAsManagedKeepsIt(extent: 48)",
            *(
                "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests."
                f"ARefusedGroundDrawLeavesNothingBehindAndTheRetryDraws(motion: {motion}, sets: {sets})"
                for motion, sets in (("False", 1), ("True", 2))
            ),
            "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests."
            "ARefusedGroundSetKeepsTheShadowMapsOfTheOthers(held: 256, wanted: 512)",
            *(
                "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.ARefusedFoliageFrameLeavesTheRecordedOneForTheRetry"
                f"(motion: {motion}, held: {held}, wanted: {wanted}, buffers: {buffers}, sets: {sets}, pipelines: {pipelines}, "
                f"anchored: {anchored})"
                for motion, held, wanted, buffers, sets, pipelines, anchored in (
                    ("False", 0, 2, 1, 3, 2, "False"), ("True", 0, 2, 1, 5, 2, "False"), ("False", 0, 513, 2, 3, 2, "False"),
                    ("False", 4, 5, 1, 2, 0, "False"), ("True", 4, 5, 1, 2, 0, "False"), ("True", 0, 2, 1, 5, 2, "True"),
                    ("False", 0, 513, 2, 3, 2, "True"))
            ),
            *(
                "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests."
                f"ABatchTheDeviceHasNoRoomForStaysOutUntilTheNextFrame(creation: {creation})" for creation in (1, 2)
            ),
            "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.ARefusedCastingBatchIsTriedOnceInAFrame(extent: 48)",
            *(
                "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.ARefusedCastingPlantLeavesTheMapsForTheRetry"
                f"(lamp: {lamp}, buffers: {buffers}, sets: {sets}, pipelines: {pipelines}, anchored: {anchored})"
                for lamp, buffers, sets, pipelines, anchored in (
                    ("False", 1, 5, 2, "False"), ("True", 1, 0, 0, "False"), ("False", 1, 5, 2, "True"), ("True", 0, 0, 1, "True"))
            ),
            *(
                "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.ARefusedOutlinePoseLeavesTheRecordedOnesAndDrawsOnARetry"
                f'(frame: "{frame}", cpuSkinning: {cpu}, buffers: 2, sets: {sets}, pipelines: {pipelines})'
                for frame, cpu, sets, pipelines in (
                    ("first", "False", 2, 2), ("first", "True", 1, 0), ("grown", "False", 2, 0), ("grown", "True", 1, 0))
            ),
            *(
                "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests."
                f"AFourAttachmentDeviceWritesSkinMotionLikeManaged(cpuSkinning: {cpu})"
                for cpu in ("False", "True")
            ),
            *(
                "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.ARefusedSkinnedFrameLeavesTheRecordedOneAndDrawsOnARetry"
                f'(frame: "{frame}", cpuSkinning: {cpu}, buffers: {buffers}, sets: {sets}, pipelines: {pipelines})'
                for frame, cpu, buffers, sets, pipelines in (
                    ("first", "False", 2, 2, 2), ("occluded", "False", 2, 2, 0), ("grown", "False", 2, 2, 0),
                    ("grown lights", "False", 1, 3, 0),
                    ("first", "True", 2, 0, 1), ("occluded", "True", 2, 0, 0), ("grown", "True", 3, 0, 0))
            ),
            *(
                "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests."
                f'RefusedOcclusionOutlivesALaterViewThatDoesNotRecord(release: "{release}")'
                for release in ("request", "attachments")
            ),
            *(
                "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests."
                f"RefusedOcclusionResolvesTheHistoryOfAFrameWithoutIt(survives: {survives})"
                for survives in ("True", "False")
            ),
            *(
                "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests."
                f"ARefusedFineCreationKeepsDisplayUntilItsHoldEnds(preset: {preset}, fault: {fault}, beforeLast: {before}, "
                f'release: "{release}")'
                for preset, fault, refusals in (
                    ("Native", 110, ((6, "resize"), (5, "display"), (4, "stop"), (3, "resize"), (2, "display"), (1, "stop"), (0, "resize"))),
                    ("Native", 112, ((2, "display"), (1, "stop"), (0, "resize"))),
                    ("Native", 111, ((1, "resize"), (0, "stop"))),
                    ("Performance", 110, ((0, "display"),)),
                    ("Performance", 112, ((3, "stop"), (0, "display"))),
                    ("Performance", 111, ((7, "resize"), (6, "display"), (5, "stop"), (4, "resize"), (1, "display"), (0, "stop"))),
                )
                for before, release in refusals
            ),
            *(
                "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests."
                f"OnlyCreationsOfADisplayFrameRefuseAFineRecord(preset: {preset}, fault: {fault})"
                for preset in ("Native", "Performance")
                for fault in (110, 111, 112)
            ),
            *(
                f'KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.AViewPublishesTheDetailItWasPreparedWith(outcome: "{outcome}")'
                for outcome in ("recorded", "refused", "unresolved")
            ),
            *(
                "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests."
                f"ARefusedStoreTakesTheHistoryItsFrameWasPreparedWith(refused: {view})"
                for view in ("None", "MotionVectors")
            ),
            *(
                "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests."
                f"AFrameThatLosesOcclusionRecordsWhatIsLeft(history: {history}, keepsFine: {kept})"
                for history, kept in (("False", "False"), ("True", "False"), ("True", "True"))
            ),
            "KhaozEngine.Tests.Gpu.NativeShadowAtlasFaultTests."
            "FailedAtlasReplacementKeepsTheLiveProfileAndReceiverImage(resolution: 512, cascades: 2)",
            "KhaozEngine.Tests.Gpu.NativeShadowAtlasFaultTests."
            "FailedPointAtlasReplacementKeepsTheLiveRowsAndPixels(resolution: 96)",
            *(
                "KhaozEngine.Tests.Gpu.NativeShadowAtlasFaultTests."
                f"FaceGrowthRefusalLogsOnceAfterAnotherPassRefuses(resolution: 64, clockFails: {fails})"
                for fails in ("False", "True")
            ),
            "KhaozEngine.Tests.Gpu.NativeShadowAtlasFaultTests."
            "PointAtlasReadbackReportsDeviceLossAndPreservesMetadata(resolution: 64)",
            *(
                "KhaozEngine.Tests.Gpu.NativeShadowAtlasFaultTests.RefusedPointShadowBoundariesMatchManaged"
                f'(scenario: "{scenario}")'
                for scenario in ("resize_buffer", "first_buffer", "first_descriptor", "layout_reason", "default_pair",
                                 "transient_faces", "base_frame_faces", "resize_dynamic", "resize_warm",
                                 "resize_static", "skipped_disable", "shrink_transient", "resize_reserve",
                                 "transient_mixed", "shrink_base", "reshape_transient", "skipped_reshape")
            ),
            *(
                "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.RefusedParticleResourceKeepsTheRecordedFrame"
                f"(growth: {growth}, fault: {fault}, creation: {creation})"
                for growth, fault, creation in (("False", 114, 1), ("False", 114, 2), ("False", 112, 1),
                                                ("False", 111, 1), ("False", 110, 1), ("False", 110, 2),
                                                ("True", 114, 1))
            ),
            *(
                "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests."
                f'IdleParticlePassDropsSetsForRetiredInputs(change: "{change}")'
                for change in ("atlas", "motion", "resize")
            ),
            *(
                "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests."
                f"ParticlesOfUnloadedTexturesShareOneSet(motionSheet: {motion})"
                for motion in ("False", "True")
            ),
            *(
                "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests."
                f"LiveBillboardAfterAStaleRunKeepsItsVertexOffset(blend: {blend})"
                for blend in ("Alpha", "Additive")
            ),
            *(
                "KhaozEngine.Tests.Gpu.NativeResidencyFaultTests."
                f"BillboardSetLeavesWithTheSharedAlbedoReservation(cancelFirst: {cancel})"
                for cancel in ("False", "True")
            ),
            *(
                "KhaozEngine.Tests.Gpu.NativeResidencyFaultTests.RefusedUploadCallLeavesItsOwnerToRepeatIt"
                f'(call: "{call}", closeScene: {close})'
                for call, close in (("advance", "False"), ("dispose", "False"), ("dispose", "True"),
                                    ("prepare", "False"), ("prepare", "True"), ("describe", "False"),
                                    ("release", "False"), ("release", "True"))
            ),
            *(
                "KhaozEngine.Tests.Gpu.NativeResidencyFaultTests.SurfaceMapsRefusedOffTheOwnerThreadTakeNoReference"
                f"(oneMapIsNew: {new})" for new in ("False", "True")
            ),
            *(
                "KhaozEngine.Tests.Gpu.NativeResidencyFaultTests."
                f'RefusedUnloadLeavesItsHolderToRepeatIt(holder: "{holder}")'
                for holder in ("shared", "limb", "lease", "skinned lease", "cache")
            ),
            *(
                "KhaozEngine.Tests.Gpu.NativeResidencyFaultTests.ALostDeviceRefusesATextureAndAGroundLoadAlike"
                f'(load: "{load}")' for load in ("texture", "ground")
            ),
            *(
                f'KhaozEngine.Tests.Gpu.NativeDeviceLossFaultTests.ALostDeviceSkipsTheNativeFrame(moment: "{moment}")'
                for moment in ("before the frame", "before preparation", "before recording", "during recording",
                               "before a later view", "released instead",
                               "released after the loss")
            ),
            "KhaozEngine.Tests.Gpu.NativeAtmosphereFaultTests."
            "LutCopiesKeepDeviceRefusalsAndLeaveMetadataAvailable(loseDevice: False)",
            "KhaozEngine.Tests.Gpu.NativeAtmosphereFaultTests."
            "LutCopiesKeepDeviceRefusalsAndLeaveMetadataAvailable(loseDevice: True)",
        ]
        self.assertIn(suite, REQUIRED_TEST_GATE["REQUIRED"].keys())
        self.assertEqual(CHECK_RESULTS(results(suite, cases), suite), len(cases))
        for case in cases:
            with self.subTest(case=case):
                with self.assertRaises(ValueError):
                    CHECK_RESULTS(results(suite, [name for name in cases if name != case] + ["UnrelatedFact"]), suite)
                with self.assertRaises(ValueError):
                    CHECK_RESULTS(results(suite, cases, skipped=case), suite)

    def test_managed_renderer_candidate_requires_the_bundle_program_case(self):
        suite = "managed-gpu-render-programs"
        case = "KhaozEngine.Tests.Render3D.NativeBundleProgramTests.RealBundleWarmsRigidAndPrecisePrograms"
        self.assertEqual(CHECK_RESULTS(results(suite, [case]), suite), 1)
        with self.assertRaises(ValueError):
            CHECK_RESULTS(results(suite, ["unrelated passing case"]), suite)
        with self.assertRaises(ValueError):
            CHECK_RESULTS(results(suite, [case], skipped=case), suite)

    @patch("sys.stdout", new_callable=StringIO)
    def test_worlddata_requires_math_and_terrain_cases_in_the_managed_run(self, _output):
        run_managed = runpy.run_path(str(SCRIPTS / "run-managed-tests.py"))["run_managed_tests"]
        project = WORLD_PROJECT
        abi = [
            "KhaozEngine.Tests.WorldData.WorldstoreAbiTests.DocumentLeaseAndReleaseRoundTrip",
            "KhaozEngine.Tests.WorldData.WorldstoreAbiTests.ChangesBetweenLeasesOfAnEmptyDocumentAreEmpty",
        ]
        worlddata_cases = [
            "KhaozEngine.Tests.WorldData.TileTraceTests.TileTraceMatchesGolden",
            "KhaozEngine.Tests.WorldData.MathTraceTests.MathTraceMatchesGolden",
            "KhaozEngine.Tests.WorldData.PortableMathTests.PortableMathMatchesNativeExports",
            "KhaozEngine.Tests.WorldData.TerrainTraceTests.TerrainTraceMatchesGolden",
        ]

        def write_report(args, **kwargs):
            directory = Path(args[args.index("--results-directory") + 1])
            directory.mkdir()
            ET.ElementTree(trace_report("managed", names)).write(directory / "native.trx")

        with tempfile.TemporaryDirectory() as temp, patch("subprocess.run", side_effect=write_report):
            root = Path(temp)
            (root / "CMakeCache.txt").write_text("KHAOZ_NATIVE_DOMAINS:STRING=worlddata\n")
            companions = sorted(set(trace_cases("managed")) - set(worlddata_cases))
            names = abi + worlddata_cases + companions
            run_managed([project], root, root)
            for missing in worlddata_cases:
                names = abi + companions + [case for case in worlddata_cases if case != missing]
                with self.subTest(missing=missing), self.assertRaises(ValueError):
                    run_managed([project], root, root)

    def test_worlddata_registers_both_trace_runners_once(self):
        driver = runpy.run_path(str(SCRIPTS / "run-managed-tests.py"))
        project = WORLD_PROJECT
        self.assertEqual(driver["managed_projects"](SCRIPTS.parents[1]).count(project), 1)
        self.assertEqual(driver["managed_projects"](SCRIPTS.parents[1], "build").count(project), 1)
        self.assertEqual(driver["REQUIRED_SUITES"][project], "managed-worlddata")
        self.assertIn(MANAGED_TRACE, REQUIRED_TEST_GATE["REQUIRED"]["managed-worlddata"])
        cases = (SCRIPTS.parent / "ci/required-ctest/worlddata.txt").read_text().splitlines()
        self.assertEqual([line.strip() for line in cases].count("worlddata.TilesTrace"), 1)

    @patch("sys.stdout", new_callable=StringIO)
    def test_worlddata_cannot_drop_a_registration_behind_other_passing_cases(self, _output):
        driver = runpy.run_path(str(SCRIPTS / "run-managed-tests.py"))
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            native = root / "native"
            roster = native / "ci/required-ctest/worlddata.txt"
            roster.parent.mkdir(parents=True)
            cases = trace_cases("native")
            for copies in (0, 2):
                declarations = [name for name in cases if name != NATIVE_TRACE] + [NATIVE_TRACE] * copies
                roster.write_text("\n".join(declarations))
                with self.subTest(copies=copies), self.assertRaises(ValueError):
                    CHECK_RESULTS(trace_report("native", cases), "ctest", "worlddata", native)
            (root / "CMakeCache.txt").write_text("KHAOZ_NATIVE_DOMAINS:STRING=physics;worlddata\n")
            registry = native / "ci/managed-tests.txt"
            registry.write_text("Other.Tests/Other.Tests.csproj\n")
            projects = driver["managed_projects"](root, "build")

            def write_report(args, **kwargs):
                directory = Path(args[args.index("--results-directory") + 1])
                directory.mkdir()
                ET.ElementTree(results("managed", ["UnrelatedPassingFact"])).write(directory / "native.trx")

            with patch("subprocess.run", side_effect=write_report):
                with self.assertRaises(ValueError):
                    driver["run_managed_tests"](projects, root, root)
                (root / "CMakeCache.txt").write_text("KHAOZ_NATIVE_DOMAINS:STRING=physics\n")
                driver["run_managed_tests"](projects, root, root)

    @patch("sys.stdout", new_callable=StringIO)
    def test_worlddata_requires_the_exact_result_and_its_own_complete_receipt(self, _output):
        for side, case, suite, domains in (("native", NATIVE_TRACE, "ctest", "worlddata"),
                                          ("managed", MANAGED_TRACE, "managed-worlddata", "")):
            names = trace_cases(side) + ["UnrelatedPassingFact"]
            valid = trace_report(side, names)
            self.assertEqual(CHECK_RESULTS(valid, suite, domains), len(names))
            companions = json.loads((TILES / "inventory.json").read_bytes())["companions"][side]
            prefix = WORLD_CLASS if side == "managed" else "worlddata."
            required = {case, *(prefix + name for name in companions.values())}
            if side == "managed":
                required.update(name for name in names if ".W0cWitnessMatchesFrozenRows(" in name)
            for missing in required:
                with self.subTest(missing=missing), self.assertRaises(ValueError):
                    CHECK_RESULTS(trace_report(side, [x for x in names if x != missing]), suite, domains)
            duplicate = trace_report(side, names)
            output = duplicate.find(".//StdOut" if side == "managed" else ".//system-out")
            output.text += "\n" + output.text
            faults = {
                "empty": results(suite, names),
                "unrelated": trace_report(side, names, target="UnrelatedPassingFact"),
                "duplicate": duplicate,
                "extra case": trace_report(side, names + [case]),
                "theory": trace_report(side, names + [case + "(step: 1)"]),
                "bad schema": trace_report(side, names, change=lambda r: r.update(schema=2)),
                "other side": trace_report(side, names, change=lambda r: r.update(side="other")),
                "no family": trace_report(side, names, change=lambda r: r["families"].pop("1")),
                "skipped": trace_report(side, names, skipped=case),
                "no side": trace_report(side, names, change=lambda r: r.pop("side")),
                "wrong case": trace_report(side, names, change=lambda r: r.update(case=case + "(step: 1)")),
                "wrong inventory": trace_report(side, names, change=lambda r: r.update(inventory="0" * 64)),
                "empty family": trace_report(side, names, change=lambda r: r["families"]["1"].update(count=0)),
                "wrong count": trace_report(side, names, change=lambda r: r["families"]["1"].update(count=3)),
                "wrong family": trace_report(side, names, change=lambda r: r["families"]["1"].update(digest="0" * 64)),
                "wrong digest": trace_report(side, names, change=lambda r: r.update(all="0" * 64)),
                "wrong companions": trace_report(side, names, change=lambda r: r.update(
                    companions={} if side == "managed" else {"callbacks": "passed"})),
            }
            for fault, report in faults.items():
                with self.subTest(side=side, fault=fault), self.assertRaises(ValueError):
                    CHECK_RESULTS(report, suite, domains)

    @contextmanager
    def tile_gate(self):
        """Copy the fixtures and yield their folder with a check that runs the real gate over them."""
        with tempfile.TemporaryDirectory() as temp:
            native = Path(temp)
            tiles = native / "tests/fixtures/tiles"
            shutil.copytree(TILES, tiles)
            shutil.copytree(SCRIPTS.parent / "ci/required-ctest", native / "ci/required-ctest")

            def check(side, cases):
                suite, domains = ("ctest", "worlddata") if side == "native" else ("managed-worlddata", "")
                return CHECK_RESULTS(trace_report(side, cases, tiles=tiles), suite, domains, native)

            yield tiles, check

    @patch("sys.stdout", new_callable=StringIO)
    def test_worlddata_refuses_a_corrupted_declaration_behind_a_matching_receipt(self, _output):
        with self.tile_gate() as (tiles, check):
            original = (tiles / "inventory.json").read_bytes()
            for side in ("native", "managed"):
                cases = trace_cases(side)
                for fault, corrupt in tile_faults().items():
                    inventory = json.loads(original)
                    (tiles / "inventory.json").write_text(json.dumps(inventory))
                    self.assertEqual(check(side, cases), len(cases))
                    corrupt(inventory)
                    (tiles / "inventory.json").write_text(json.dumps(inventory))
                    recorded = [case for case in cases
                                if fault != "dropped companion" or case != WORLD_CLASS + DROPPED_COMPANION]
                    with self.subTest(side=side, fault=fault), self.assertRaises(ValueError):
                        check(side, recorded)
                (tiles / "inventory.json").write_bytes(original)
                (tiles / "required-product-steps.tsv").write_text("\n".join(PRODUCT_STEPS))
                with self.subTest(side=side, fault="unlanded product steps"), self.assertRaises(ValueError):
                    check(side, cases)
                shutil.copy(TILES / "required-product-steps.tsv", tiles)
                self.assertEqual(check(side, cases), len(cases))

    @patch("sys.stdout", new_callable=StringIO)
    def test_worlddata_refuses_a_stream_that_differs_from_an_intact_inventory(self, _output):
        trace, golden = ((TILES / name).read_bytes() for name in ("tiles.trace", "tiles.expected"))
        _, _, frame_end = REQUIRED_TEST_GATE["tile_frame"](golden, TILE_HEADER_SIZE)
        faults = {
            "command payload": ("tiles.trace", trace, TILE_HEADER_SIZE + 12, 1),
            "command step": ("tiles.trace", trace, TILE_HEADER_SIZE, 2),
            "expected frame byte": ("tiles.expected", golden, frame_end - 1, 1),
        }
        with self.tile_gate() as (tiles, check):
            rebuild_tile_digests(tiles)
            self.assertEqual((tiles / "tiles.sha256").read_bytes(), (TILES / "tiles.sha256").read_bytes())
            for side in ("native", "managed"):
                cases = trace_cases(side)
                for fault, (name, stream, offset, bit) in faults.items():
                    changed = bytearray(stream)
                    changed[offset] ^= bit
                    (tiles / name).write_bytes(changed)
                    rebuild_tile_digests(tiles)
                    with self.subTest(side=side, fault=fault), self.assertRaises(ValueError):
                        check(side, cases)
                    (tiles / name).write_bytes(stream)
                    rebuild_tile_digests(tiles)
                    self.assertEqual(check(side, cases), len(cases))

    @patch("sys.stdout", new_callable=StringIO)
    def test_worlddata_refuses_a_reviewed_row_missing_from_every_rebuilt_fixture(self, _output):
        reviewed = REQUIRED_TEST_GATE["tile_products"]((TILES / "required-product-steps.tsv").read_text())
        after = next(row for row in reviewed if row[-1] == "after")
        shortened = [row for row in reviewed if row != after]
        with self.tile_gate() as (tiles, check):
            drop_tile_step(tiles, after[0])
            for side in ("native", "managed"):
                cases = trace_cases(side)
                with patch.dict(CHECK_RESULTS.__globals__, tile_products=lambda _text: shortened):
                    self.assertEqual(check(side, cases), len(cases))
                with self.subTest(side=side), self.assertRaises(ValueError):
                    check(side, cases)

    def test_reviewed_product_steps_hold_exactly_the_landed_segments(self):
        def read(landed, *lines):
            return [step for step, *_ in REQUIRED_TEST_GATE["tile_products"]("\n".join([*lines, ""]), landed)]

        def at(step, line):
            fields = line.split("\t")
            return "\t".join([*fields[:2], str(step), *fields[3:]])

        header, control, before, after, corner, _ = PRODUCT_STEPS
        seam, corners = PRODUCT_SEGMENTS
        one, two, three = ((14001, 14001),), ((14001, 14002),), (seam,)
        filled = [at(step, control) for step in range(14001, 14101)]
        whole = [header, control, before, after, corner]
        accepted = {
            "both segments": (PRODUCT_SEGMENTS, whole, [14001, 14002, 14003, 14100]),
            "landed lines in merge order": ((corners, seam), whole, [14001, 14002, 14003, 14100]),
            "later segment landed first": ((corners,), [header, corner], [14100]),
            "full hundred": (((14001, 14099),), [header, *filled[:-1]], list(range(14001, 14100))),
            "nothing landed": ((), [header], []),
        }
        for name, (landed, lines, steps) in accepted.items():
            with self.subTest(accepted=name):
                self.assertEqual(read(landed, *lines), steps)
        shipped = REQUIRED_TEST_GATE["tile_products"]((TILES / "required-product-steps.tsv").read_text())
        declared = json.loads((TILES / "inventory.json").read_bytes())["common"]
        first = REQUIRED_TEST_GATE["TILE_SEGMENTS"][0]
        self.assertEqual([step for step, *_ in shipped], [row["step"] for row in declared if row["step"] >= first])

        faults = {
            "missing landed segment": (PRODUCT_SEGMENTS, [header, control, before, after]),
            "unlanded segment": (three, [header, control, before, after, corner]),
            "truncated tail": (PRODUCT_SEGMENTS, [header, control, corner]),
            "extra step": (PRODUCT_SEGMENTS, [header, control, before, after, at(14004, control), corner]),
            "segments out of order": (PRODUCT_SEGMENTS, [header, corner, control, before, after]),
            "unregistered landed segment": (((14050, 14050),), [header, control.replace("14001", "14050")]),
            "landed segment past its hundred": (((14001, 14100),), [header, *filled]),
            "segment landed twice": ((seam, seam), [header, control, before, after]),
            "no header": (one, [control]),
            "renamed column": (one, [header.replace("case", "name"), control]),
            "carriage return": (one, [header, control + "\r"]),
            "blank record": (two, [header, control, ""]),
            "missing column": (one, [header, control.removesuffix("\tcontrol")]),
            "unknown opcode": (one, [header, control.replace("15\t", "16\t")]),
            "wrong segment": (one, [header, control.replace("\t14001\t14001", "\t14100\t14001")]),
            "padded step": (one, [header, at("014001", control)]),
            "missing step": (two, [header, control, at(14003, control)]),
            "repeated step": (two, [header, control, control]),
            "unknown phase": (one, [header, control.replace("control", "during")]),
            "paired control": (one, [header, control.replace("\t-\t", "\tarea-edge\t")]),
            "unnamed pair": (three, [header, control, *(row.replace("area-edge", "-") for row in (before, after))]),
            "reordered pair": (three, [header, control, at(14002, after), at(14003, before)]),
            "open pair": (two, [header, control, before]),
            "split pair": (three, [header, control, before, at(14003, control)]),
            "changed operation": (three, [header, control, before, after.replace("\tarea\t", "\tfloor-mod\t")]),
            "reused pair": (((14001, 14005),), [header, control, before, after, at(14004, before), at(14005, after)]),
        }
        for fault, (landed, lines) in faults.items():
            with self.subTest(fault=fault), self.assertRaises(ValueError):
                read(landed, *lines)
        with self.assertRaises(ValueError):
            REQUIRED_TEST_GATE["tile_products"](header, ())

    def test_named_witnesses_must_appear_in_the_registered_project_results(self):
        runner = runpy.run_path(str(SCRIPTS / "run-managed-tests.py"))
        cases_by_project = {
            "KhaozEngine.TileWorld.Tests/KhaozEngine.TileWorld.Tests.csproj": TILEWORLD_TRIG_NAMES + TILEWORLD_JUDGE_NAMES,
            "KhaozEngine.Render.Tests/KhaozEngine.Render.Tests.csproj": RENDER_STEEP_NAMES,
        }

        def write_report(args, **kwargs):
            directory = Path(args[args.index("--results-directory") + 1])
            directory.mkdir()
            ET.ElementTree(results("managed", names)).write(directory / "native.trx")

        with tempfile.TemporaryDirectory() as temp, patch("subprocess.run", side_effect=write_report):
            root = Path(temp)
            (root / "CMakeCache.txt").write_text("KHAOZ_NATIVE_DOMAINS:STRING=render\n")
            registered = runner["managed_projects"](SCRIPTS.parents[1])
            for project, cases in cases_by_project.items():
                self.assertIn(project, registered)
                for missing in cases:
                    names = ["unrelated passing case", *(case for case in cases if case != missing)]
                    with self.subTest(project=project, missing=missing), self.assertRaises(ValueError):
                        runner["run_managed_tests"]([project], root, root)
                names = cases
                runner["run_managed_tests"]([project], root, root)

    def test_a_windows_host_must_pass_the_vulkan_window_life_replay(self):
        runner = runpy.run_path(str(SCRIPTS / "run-managed-tests.py"))
        project = runner["RENDER_PROJECT"]
        adapter = "Vulkan adapter: llvmpipe"

        def write_report(args, **_):
            filter_expression = args[args.index("--filter") + 1]
            self.assertEqual(windows, "WindowsVulkan=Required" in filter_expression)
            names = [*RENDER_STEEP_NAMES, *([WINDOWS_WINDOW_CASE] if windows and not absent else [])]
            report = results("managed", names, skipped=WINDOWS_WINDOW_CASE if skipped else None)
            row = report.find(f"UnitTestResult[@testName='{WINDOWS_WINDOW_CASE}']")
            if row is not None:
                pin = json.loads((SCRIPTS.parents[1] / "scripts/windows-vulkan-leg-driver.json").read_text())
                proof = {"Backend": "vulkan-native", "Adapter": f"llvmpipe ({pin['compiler']}, 256 bits)",
                         "DriverVersion": str(pin["driver_version"] + (evidence == "driver")),
                         "Steps": [{"Name": name, "Presents": 0 if name == "minimize" else 1}
                                   for name in REQUIRED_TEST_GATE["WINDOW_LIFE_STEPS"]]}
                receipt = "" if evidence == "absent" else "KE_WINDOW_LIFE " + json.dumps(proof)
                ET.SubElement(ET.SubElement(row, "Output"), "StdOut").text = f"unrelated output\n{adapter}\n{receipt}\n"
            directory = Path(args[args.index("--results-directory") + 1])
            directory.mkdir()
            ET.ElementTree(report).write(directory / "native.trx")

        with tempfile.TemporaryDirectory() as temp, patch("subprocess.run", side_effect=write_report):
            root = Path(temp)
            (root / "CMakeCache.txt").write_text("KHAOZ_NATIVE_DOMAINS:STRING=render\n")
            cases = [(False, False, False, "valid"), (True, False, False, "valid"),
                     (True, True, False, "valid"), (True, False, True, "valid"),
                     (True, False, False, "absent"), (True, False, False, "driver")]
            for windows, absent, skipped, evidence in cases:
                with self.subTest(windows=windows, absent=absent, skipped=skipped, evidence=evidence):
                    if absent or skipped or evidence != "valid":
                        expected = WINDOWS_WINDOW_CASE if absent or skipped else (
                            "completion record" if evidence == "absent" else "active Vulkan driver")
                        with self.assertRaisesRegex(ValueError, re.escape(expected)):
                            runner["run_managed_tests"]([project], root, root, windows=windows)
                    else:
                        with redirect_stdout(StringIO()) as log:
                            runner["run_managed_tests"]([project], root, root, windows=windows)
                        self.assertEqual([adapter] if windows else [], log.getvalue().splitlines()[1:])

    @patch("sys.stdout", new_callable=StringIO)
    def test_physics_job_requires_its_named_cases_behind_other_passing_cases(self, _output):
        runner = runpy.run_path(str(SCRIPTS / "run-managed-tests.py"))
        suites = runner["REQUIRED_SUITES"]
        project = "KhaozEngine.TileWorld.Physics.Tests/KhaozEngine.TileWorld.Physics.Tests.csproj"
        suite = "managed-tileworld-physics"
        prefix = "KhaozEngine.Tests.TileWorld.Physics."
        cases = [prefix + "TileAuthoredProjectionTests.AuthoredRowsMatchPinnedPosesAndShapes",
                 prefix + "WaterKernelFloatingPointTests.ConfiguredHostedArchitecturesHaveANativeControlToken"]
        registered = runner["managed_projects"](SCRIPTS.parents[1], "physics")
        self.assertEqual(registered.count(project), 1)
        self.assertEqual(suites[project], suite)
        others = [name for name in registered if name != project]
        self.assertTrue(others)

        def write_report(args, **kwargs):
            directory = Path(args[args.index("--results-directory") + 1])
            directory.mkdir()
            ET.ElementTree(report).write(directory / "native.trx")

        with tempfile.TemporaryDirectory() as temp, patch("subprocess.run", side_effect=write_report):
            def run(projects):
                runner["run_managed_tests"](projects, Path(temp), job="physics")

            report = results("managed", [*cases, "unrelated passing case"])
            run(registered)
            for projects in ([], others, [*registered, project]):
                with self.subTest(projects=projects), self.assertRaises(ValueError):
                    run(projects)
            for mapped in (None, "managed"):
                with self.subTest(mapped=mapped), patch.dict(suites), self.assertRaises(ValueError):
                    suites.pop(project)
                    if mapped:
                        suites[project] = mapped
                    run(registered)
            for case in cases:
                left = [name for name in cases if name != case]
                for report in (results("managed", [*left, "unrelated passing case"]),
                               results("managed", [*cases, "unrelated passing case"], skipped=case)):
                    with self.subTest(report=ET.tostring(report)), self.assertRaises(ValueError):
                        run(registered)

    @patch("sys.stdout", new_callable=StringIO)
    def test_the_jolt_project_requires_the_staging_canary(self, _output):
        runner = runpy.run_path(str(SCRIPTS / "run-managed-tests.py"))
        project = "KhaozEngine.Physics.Jolt.Tests/KhaozEngine.Physics.Jolt.Tests.csproj"
        self.assertIn(project, runner["managed_projects"](SCRIPTS.parents[1], "build"))
        canary = "KhaozEngine.Tests.Physics.Jolt.RigidMotionTuningTests.InitialVelocitySurvivesTheFirstStepWithoutForces"
        for names, passes in (([canary, "unrelated passing case"], True), (["unrelated passing case"], False)):
            def write_report(args, **kwargs):
                directory = Path(args[args.index("--results-directory") + 1])
                directory.mkdir()
                ET.ElementTree(results("managed", names)).write(directory / "native.trx")

            with self.subTest(passes=passes), tempfile.TemporaryDirectory() as temp, \
                    patch("subprocess.run", side_effect=write_report):
                if passes:
                    runner["run_managed_tests"]([project], Path(temp))
                else:
                    with self.assertRaises(ValueError):
                        runner["run_managed_tests"]([project], Path(temp))

    def test_every_registered_managed_project_runs_in_one_product_job(self):
        managed = runpy.run_path(str(SCRIPTS / "run-managed-tests.py"))["managed_projects"]
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            registry = root / "native/ci/managed-tests.txt"
            registry.parent.mkdir(parents=True)
            registry.write_text("Quick.Tests/Quick.Tests.csproj\nLong.Tests/Long.Tests.csproj physics\n")
            self.assertEqual(managed(root, "build"), ["Quick.Tests/Quick.Tests.csproj"])
            self.assertEqual(managed(root, "physics"), ["Long.Tests/Long.Tests.csproj"])
            self.assertEqual(len(managed(root)), 2)
            registry.write_text("Long.Tests/Long.Tests.csproj phsyics\n")
            with self.assertRaises(ValueError):
                managed(root)
        workflow = WORKFLOW.read_text(encoding="utf-8")
        for job, expected in (("native-build-linux-x64", []), ("native-worlddata", []),
                              ("native-managed-linux-x64", ["build", "physics"]),
                              ("native-physics", ["physics"])):
            commands = re.findall(r"run-managed-tests\.py (.+)", self.workflow_job(workflow, job))
            self.assertEqual([command.partition(" --job ")[2] or "build" for command in commands], expected)

    def test_managed_fixture_archive_transfers_all_and_only_the_inputs(self):
        from native_stage import LIBRARIES

        tool = runpy.run_path(str(SCRIPTS / "managed-test-fixtures.py"))
        managed = runpy.run_path(str(SCRIPTS / "run-managed-tests.py"))["managed_projects"]
        root = SCRIPTS.parents[1]
        paths = [root / project for project in managed(root, "build")]
        paths.append(root / "KhaozEngine.TestSupport.Native/StageNativeTestAssets.targets")
        assets = set()
        for path in paths:
            text = path.read_text(encoding="utf-8")
            for reference in re.findall(r'\$\(KhaozNativeFixturePath\)/([^"]+)"', text):
                if reference == "$(_ImageCodecAbiFixture)":
                    reference = ET.fromstring(text).findtext(".//_ImageCodecAbiFixture")
                assets.add(reference)

        for rid in LIBRARIES:
            prefix, suffix, executable = {
                "osx-arm64": ("lib", ".dylib", ""), "win-x64": ("", ".dll", ".exe"),
                "linux-x64": ("lib", ".so", ""), "linux-arm64": ("lib", ".so", ""),
            }[rid]
            expected = {"CMakeCache.txt", *(reference.replace("$(_KhaozNativePrefix)", prefix)
                                           .replace("$(_KhaozNativeExtension)", suffix)
                                           .replace("$(_TileOrdinalExtension)", executable) for reference in assets)}
            with self.subTest(rid=rid), tempfile.TemporaryDirectory() as temp:
                folder = Path(temp)
                source = folder / "build"
                source.mkdir()
                archive, extracted = folder / "fixtures.tar", folder / "fixtures"
                for name in expected | {LIBRARIES[rid], "ctest.xml"}:
                    (source / name).write_text(name, encoding="utf-8")
                program = f"khaoz_native_tiles_ordinal_fixture{executable}"
                (source / program).chmod(0o755)
                tool["pack"](rid, source, archive)
                with tarfile.open(archive) as bundle:
                    self.assertCountEqual(bundle.getnames(), expected)
                    self.assertTrue(bundle.getmember(program).mode & 0o100)
                tool["unpack"](rid, extracted, archive)
                self.assertEqual({path.name: path.read_text(encoding="utf-8") for path in extracted.iterdir()},
                                 {name: name for name in expected})
                (source / program).unlink()
                with self.assertRaises(ValueError):
                    tool["pack"](rid, source, archive)

    def test_showcase_registration_requires_a_named_passing_case(self):
        managed = runpy.run_path(str(SCRIPTS / "run-managed-tests.py"))["managed_projects"]
        project = "KhaozEngine.Showcase.Tests/KhaozEngine.Showcase.Tests.csproj"
        self.assertIn(project, managed(SCRIPTS.parents[1]))
        case = "KhaozEngine.Tests.Showcase.ShowcaseBackendSelectionTests.DefaultSelectionConstructsAJoltWorld"
        suite = "showcase-physics"
        self.assertEqual(CHECK_RESULTS(results(suite, [case]), suite), 1)
        with self.assertRaises(ValueError):
            CHECK_RESULTS(results(suite, ["unrelated passing case"]), suite)

    def test_registered_project_leaves_candidate_only_cases_to_the_candidate_gates(self):
        run_managed = runpy.run_path(str(SCRIPTS / "run-managed-tests.py"))["run_managed_tests"]

        def vstest(args, **_):
            clauses = set(args[args.index("--filter") + 1].split("&"))
            report = results("managed", ["shipping library case", *RENDER_STEEP_NAMES])
            for required in ("VulkanFixture", "GpuCandidate"):
                if f"{required}!=Required" not in clauses:
                    count = report.find("Counters")
                    count.set("total", str(int(count.attrib["total"]) + 1))
                    ET.SubElement(report, "UnitTestResult", testName=f"{required} case", outcome="Failed")
            directory = Path(args[args.index("--results-directory") + 1])
            directory.mkdir()
            ET.ElementTree(report).write(directory / "native.trx")

        with tempfile.TemporaryDirectory() as temp, patch("subprocess.run", side_effect=vstest):
            root = Path(temp)
            (root / "CMakeCache.txt").write_text("KHAOZ_NATIVE_DOMAINS:STRING=render\n")
            run_managed(["KhaozEngine.Render.Tests/KhaozEngine.Render.Tests.csproj"], root, root)

    def test_added_area_drives_lint_prerequisites_and_sanitizer_configuration(self):
        workflow = WORKFLOW.read_text(encoding="utf-8")
        lint, tidy, sanitized = (self.workflow_job(workflow, job) for job in ("native-lint", "native-tidy", "native-sanitized"))
        for job in (lint, tidy, sanitized):
            self.assertIn("DOMAINS: ${{ needs.scope.outputs.native-domains }}", job)
            provision = next(step for step in job.split("\n      - ") if "uses: ./.github/actions/native-sanitizer-image" in step)
            self.assertIn("domains: ${{ env.DOMAINS }}", provision)
        action = (WORKFLOW.parents[1] / "actions/native-sanitizer-image/action.yml").read_text(encoding="utf-8")
        self.assertIn("DOMAINS=${{ inputs.domains }}", action)
        image = SANITIZER_IMAGE.read_text(encoding="utf-8")
        self.assertIn("ARG DOMAINS", image.splitlines())
        install = next(line.strip().removeprefix("&& ").removesuffix("\\").strip()
                       for line in image.splitlines() if 'install-linux-build-packages.sh "$DOMAINS" ubuntu' in line)
        install = install.replace("/tmp/khaoz-native/scripts/", "native/scripts/", 1)
        configure = next(line.strip() for line in lint.splitlines() if line.strip().startswith("cmake --preset "))
        self.assertIn(configure, tidy)
        # These jobs parse checkpoint.cpp without a build, which writes the header with its identity.
        generate = 'cmake --build --preset "$SANITIZER_PRESET" --target khaoz_checkpoint_identity'
        for job in (lint, tidy):
            lines = [line.strip() for line in job.splitlines()]
            self.assertEqual(lines[lines.index(configure) + 1], generate)
        self.assertIn("bash native/scripts/build-sanitized.sh", sanitized)
        build = (SCRIPTS / "build-sanitized.sh").read_text(encoding="utf-8").replace("\\\n", " ")
        cached = next(line for line in build.splitlines() if line.startswith("cmake --preset "))

        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            scripts = root / "native/scripts"
            packages = root / "native/ci/linux-lint-packages"
            scripts.mkdir(parents=True)
            packages.mkdir(parents=True)
            shutil.copy(SCRIPTS / "install-linux-build-packages.sh", scripts)
            (root / "native/areas.txt").write_text("core core\ndraw gpu\n", encoding="ascii")
            (packages / "gpu.txt").write_text("libgraphics-dev\n", encoding="ascii")
            domain = subprocess.check_output([sys.executable, "-B", str(SCRIPTS / "check-native-abi.py"),
                                              "--root", str(root), "--list-domains"], text=True).strip()
            tools = root / "bin"
            tools.mkdir()
            apt = tools / "apt-get"
            apt.write_text('#!/bin/sh\nprintf "%s\\n" "$@"\n')
            apt.chmod(0o700)
            preset = "fixture-sanitizer"
            environment = {**os.environ, "DOMAINS": domain, "SANITIZER_PRESET": preset,
                           "PATH": f"{tools}{os.pathsep}{os.environ['PATH']}"}
            output = subprocess.check_output(
                ["bash", "-ec", 'sudo() { "$@"; }; cmake() { printf "%s\\n" "$@"; }; ' + install + "\n" + configure],
                cwd=root, env=environment, text=True)
            self.assertEqual(output.splitlines(),
                             ["install", "-y", "libgraphics-dev", "--preset", preset,
                              "-DKHAOZ_NATIVE_DOMAINS=gpu"])
            # Lint audits the compile commands of its own folder, so the tested build may differ by the launcher alone.
            output = subprocess.check_output(["bash", "-ec", 'cmake() { printf "%s\\n" "$@"; }; ' + cached],
                                             cwd=root, env=environment, text=True)
            self.assertEqual(output.splitlines(), ["--preset", preset, "-DKHAOZ_NATIVE_DOMAINS=gpu",
                                                   "-DCMAKE_C_COMPILER_LAUNCHER=ccache", "-DCMAKE_CXX_COMPILER_LAUNCHER=ccache"])

    @staticmethod
    def workflow_jobs(workflow):
        return re.findall(r"^  ([a-z0-9-]+):$", workflow.split("\njobs:\n", 1)[1], re.M)

    def workflow_job(self, workflow, name):
        self.assertIn(name, self.workflow_jobs(workflow))
        body = workflow.split(f"\n  {name}:\n", 1)[1]
        return re.split(r"\n  [a-z0-9-]+:\n", body, maxsplit=1)[0]

    def test_every_product_job_rolls_up_into_ci_passed(self):
        workflow = WORKFLOW.read_text(encoding="utf-8")
        jobs = self.workflow_jobs(workflow)
        verdict = self.workflow_job(workflow, "ci-passed")
        needs = re.search(r"^    needs: \[([^\]]*)\]$", verdict, re.M)[1].split(", ")
        self.assertEqual(sorted(needs), sorted(job for job in jobs if job != "ci-passed"))
        released = re.search(r"'ci/gpu-by-dispatch'\) &&\s+(\S+) \|\|", verdict)
        self.assertEqual(released[1], "steps.carried-skips.outputs.jobs")

    def test_default_windows_gpu_selection_runs_the_managed_bloom_guard(self):
        selector = WORKFLOW.parents[2] / "scripts/gpu-test-shards.py"
        leg = {"leg": "windows-vulkan-native", "os": "windows-latest", "backend": "vulkan-native", "fullSuite": "scheduled"}
        environment = {**os.environ, "EVENT": "push", "BAKE": "false", "RENDER_FILTER": ""}
        result = subprocess.check_output([sys.executable, "-B", str(selector), "expand"], text=True,
                                         input=json.dumps([leg]), env=environment)
        outputs = dict(line.split("=", 1) for line in result.splitlines())
        entry, = json.loads(outputs["matrix"])["include"]
        self.assertIn(
            "FullyQualifiedName=KhaozEngine.Tests.Gpu.BloomGpuTests.Bloom_reads_the_current_frame_before_mip_filtered_downscale",
            entry["testFilter"])

    def test_linux_renderer_faults_use_the_staged_render_assembly_and_wait_fixture(self):
        workflow = WORKFLOW.read_text(encoding="utf-8")
        linux = self.workflow_job(workflow, "native-gpu-linux-x64")
        faults = self.workflow_job(workflow, "native-gpu-faults-linux-x64")
        name = "- name: 'Test: native GPU renderer faults'"
        self.assertNotIn(name, linux)
        self.assertEqual(workflow.count(name), 1)
        self.assertIn("fail-fast: false", faults)
        self.assertIn("name: khaoz-native-stage-linux-x64", faults)
        self.assertIn("name: native-gpu-fixtures-linux-x64", faults)
        self.assertIn("name: native-gpu-managed", faults)
        self.assertIn("-target:StageNativeAssets", faults)
        step = faults.split(name, 1)[1].split("\n      - ", 1)[0]
        self.assertIn("KE_NATIVE_RENDER_FAULT_TESTS: '1'", step)
        self.assertIn("KE_GRAPHICS_BACKEND: vulkan-native", step)
        self.assertIn("KE_VULKAN_TEST_PROVIDER: candidate", step)
        self.assertIn("KE_VULKAN_VALIDATION: sync", step)
        self.assertIn('KHAOZ_NATIVE_VULKAN_LOADER="$RUNNER_TEMP/gpu-native/libkhaoz_gpu_wait_fixture.so"', step)
        self.assertIn('dotnet vstest "$render/KhaozEngine.Render.Tests.dll" "/TestCaseFilter:$filter"', step)
        self.assertIn('gpu-test-shards.py fault-filter "$FAULT_PART"', step)
        self.assertIn("'/Logger:trx;LogFileName=render-faults.trx'", step)
        self.assertIn('--suite managed-gpu-render-faults --fault-part "$FAULT_PART"', step)
        self.assertIn("name: vulkan-render-faults-${{ matrix.part }}", faults)

    def test_renderer_fault_filters_cover_each_required_row_once(self):
        rows = renderer_fault_rows()
        self.assertEqual(Counter(REQUIRED_TEST_GATE["REQUIRED"][RENDER_FAULT_SUITE]),
                         Counter(row for part in rows.values() for row in part))
        for part, names in rows.items():
            with self.subTest(part=part):
                self.assertEqual(len(names), CHECK_RESULTS(
                    results(RENDER_FAULT_SUITE, names), RENDER_FAULT_SUITE, fault_part=part))

    def test_renderer_fault_part_rejects_missing_repeated_foreign_and_skipped_rows(self):
        rows = renderer_fault_rows()
        part = "1"
        selected = rows[part]
        foreign = rows["2"][0]
        for label, names, skipped in (
            ("missing row", selected[1:], None),
            ("repeated row", [*selected, selected[0]], None),
            ("row also run by another part", [*selected, foreign], None),
            ("skipped row", selected, selected[0]),
        ):
            with self.subTest(label=label):
                with self.assertRaises(ValueError):
                    CHECK_RESULTS(results(RENDER_FAULT_SUITE, names, skipped), RENDER_FAULT_SUITE, fault_part=part)

    def test_native_renderer_suites_refuse_a_lost_row_and_a_row_without_an_entry(self):
        prefix = "KhaozEngine.Tests.Gpu.NativeRenderer"
        contracts = (prefix + "ConstructionTests.NativeConstructionCreatesOnlyHostResources(preview: True)",
                     prefix + "CoverageTests.CoverageRefusesBeforeTheUncoveredHostDraws(tileWorld: True)",
                     prefix + 'SettingsTests.SettingsProduceDistinctManagedSignals(signal: "detail", view: None)')
        part_of = REQUIRED_TEST_GATE["native_renderer_planner"]()["native_renderer_part"]
        for suite in ("metal-native-renderer", "vulkan-native-renderer", "windows-vulkan-native-renderer"):
            for case in contracts:
                parts = {None} if suite.startswith("metal") else {None, part_of(case)}
                for part in parts:
                    cases = sorted(row for row in REQUIRED_TEST_GATE["REQUIRED"][suite] if part in (None, part_of(row)))
                    with self.subTest(suite=suite, case=case, part=part):
                        self.assertEqual(len(cases), CHECK_RESULTS(results(suite, cases), suite, native_part=part))
                        for changed in ([row for row in cases if row != case], [*cases, case.replace(")", ", added: True)")]):
                            with self.assertRaises(ValueError):
                                CHECK_RESULTS(results(suite, changed), suite, native_part=part)

    def test_native_renderer_parts_take_each_required_case_once(self):
        for suite in ("vulkan-native-renderer", "windows-vulkan-native-renderer"):
            with self.subTest(suite=suite):
                rows = renderer_part_rows(suite)
                self.assertEqual(Counter(REQUIRED_TEST_GATE["REQUIRED"][suite]),
                                 Counter(row for part in rows.values() for row in part))

    def test_native_renderer_receipt_job_fails_a_wrong_part_an_unlisted_case_and_a_missing_receipt(self):
        root = SCRIPTS.parents[1]
        workflow = (root / ".github/workflows/cross-platform-gpu.yml").read_text(encoding="utf-8")
        upload = workflow.split("- name: 'Keep test results: native-renderer-tests-${{ matrix.leg }}${{ env.SHARD_SUFFIX }}'\n", 1)[1].split("\n      - ", 1)[0]
        artifact = upload.split("          name: ", 1)[1].split("\n", 1)[0]
        verdict = self.workflow_job(workflow, "gpu-native-renderer-receipt")
        self.assertIn("pattern: native-renderer-tests-${{ matrix.leg }}-*", verdict)
        command = textwrap.dedent(verdict.split("        run: |\n", 1)[1])
        suite = "windows-vulkan-native-renderer"
        rows = renderer_part_rows(suite)
        first, second = list(rows)[:2]
        for label, changed, status in (
            ("complete", {}, 0),
            ("a case in no part", {first: rows[first][1:]}, 1),
            ("a case in two parts", {second: [*rows[second], rows[first][0]]}, 1),
            ("a case without an entry", {first: [*rows[first], rows[first][0].split("(")[0] + "(added: True)"]}, 1),
            ("a missing receipt", {first: None}, 1),
        ):
            with self.subTest(label=label), tempfile.TemporaryDirectory() as directory:
                (Path(directory) / "native").symlink_to(root / "native")
                for part, names in {**rows, **changed}.items():
                    if names is None:
                        continue
                    name = artifact.replace("${{ matrix.leg }}", "windows-vulkan-native")
                    folder = Path(directory) / "native-renderer" / name.replace("${{ env.SHARD_SUFFIX }}", f"-{part}")
                    folder.mkdir(parents=True)
                    ET.ElementTree(results(suite, names)).write(folder / "native-renderer-vulkan-native.trx")
                run = subprocess.run(["bash", "-e", "-c", command], cwd=directory, capture_output=True, text=True,
                                     env={**os.environ, "LEG": "windows-vulkan-native"})
                self.assertEqual(status, run.returncode, run.stderr)

    def test_ci_passed_requires_three_nonempty_successful_renderer_fault_parts(self):
        workflow = WORKFLOW.read_text(encoding="utf-8")
        verdict = self.workflow_job(workflow, "ci-passed")
        self.assertIn("pattern: vulkan-render-faults-*", verdict)
        verify = verdict.split("      - name: Verify renderer fault parts\n", 1)[1].split("\n      - ", 1)[0]
        self.assertIn("FAULT_JOB_RESULT: ${{ needs.native-gpu-faults-linux-x64.result }}", verify)
        command = textwrap.dedent(verify.split("        run: |\n", 1)[1])
        rows = renderer_fault_rows()
        for label, job_result, missing, empty, status in (
            ("complete", "success", None, None, 0),
            ("missing part", "success", "2", None, 1),
            ("cancelled matrix with complete prior artifacts", "cancelled", None, None, 1),
            ("empty part", "success", None, "2", 1),
        ):
            with self.subTest(label=label), tempfile.TemporaryDirectory() as directory:
                for part, names in rows.items():
                    if part == missing:
                        continue
                    folder = Path(directory) / "render-faults" / f"vulkan-render-faults-{part}"
                    folder.mkdir(parents=True)
                    trx = results(RENDER_FAULT_SUITE, [] if part == empty else names)
                    ET.ElementTree(trx).write(folder / "render-faults.trx")
                env = {**os.environ, "RUNNER_TEMP": directory, "FAULT_JOB_RESULT": job_result}
                run = subprocess.run(["bash", "-e", "-c", command], cwd=WORKFLOW.parents[2],
                                     env=env, capture_output=True, text=True)
                self.assertEqual(status, run.returncode, run.stderr)

    def test_metal_renderer_programs_run_in_the_managed_mac_job_on_native_runs(self):
        workflow = WORKFLOW.read_text(encoding="utf-8")
        build = self.workflow_job(workflow, "native-build-linux-x64")
        # The managed jobs of all platforms share these steps, and the first of them holds the text.
        metal = self.workflow_job(workflow, "native-managed-linux-x64")
        check = "--suite managed-gpu-render-programs"
        self.assertNotIn(check, build)
        self.assertIn(check, metal)
        step = metal.split("- name: 'Test: native Metal renderer programs'", 1)[1].split("\n      - ", 1)[0]
        self.assertIn("if: runner.os == 'macOS' && env.METAL_PACKET == 'true' && needs.scope.outputs.native == 'true'", step)
        self.assertIn(check, step)
        self.assertIn("steps: *native_managed_steps", self.workflow_job(workflow, "native-managed-osx-arm64"))
        self.assertIn("KE_METAL_TEST_PROVIDER: candidate", metal)


if __name__ == "__main__":
    unittest.main()
