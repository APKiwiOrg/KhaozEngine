"""Required desktop jobs and provider scopes, independent of the runs being audited."""

from dataclasses import dataclass
from pathlib import Path
import runpy

from ci_product_pr_routes import DESKTOP_PACKED_WINDOW_JOBS
from packed_gpu_assets import LIBRARIES, read_json
from packed_gpu_window import PROFILES
from packed_gpu_refusals import CASES

SCRIPTS = Path(__file__).resolve().parent
SHARDS = runpy.run_path(str(SCRIPTS / "gpu-test-shards.py"))
PRODUCT_PLANNER = runpy.run_path(str(SCRIPTS / "ci-product-build.py"))
PRODUCT_TEST_PARTS = PRODUCT_PLANNER["full_test_parts"]()
VULKAN = read_json(SCRIPTS / "vulkan-suite-roster.json")
METAL = read_json(SCRIPTS / "metal-suite-roster.json")
PACKED = "desktop-packed"
WSI = "vulkan-window-system-probe"
MINIMUM = "metal-packed-macos-15"
STOCK_METAL = "metal-native"
HEADLESS = {"vulkan-headless-linux-arm64": "linux-arm64", "vulkan-headless-windows": "win-x64"}
PROVIDERS = ("control", "candidate")
RUNNERS = {"win-x64": "windows-latest", "osx-arm64": "macos-15",
           "linux-x64": "ubuntu-24.04", "linux-arm64": "ubuntu-26.04-arm"}


@dataclass(frozen=True)
class Row:
    route: str
    name: str
    job: str
    platform: str = "cross-platform"
    provider: str = "infrastructure"
    tier: str = "build"
    artifacts: tuple = ()
    steps: tuple = ()
    runner: str = ""

    @property
    def key(self):
        return self.route + "/" + self.name


def product():
    yield Row("product", "build", "Linux x64 product", "linux-x64", tier="Release", steps=("Build",))
    yield Row("product", "test-output", "Build: product test output", "linux-x64", tier="Release", steps=("Build",))
    for part in PRODUCT_TEST_PARTS:
        yield Row("product", f"tests/{part}", f"Test: product ({part})", "linux-x64", tier="Release",
                  artifacts=(f"product-ci-linux-x64-{part}",), steps=("Build", "Test: product"))
    yield Row("product", "windows-test-output", "Build: Windows product test output", "win-x64",
              tier="Release", steps=("Build",), runner="windows-2025")
    for part in PRODUCT_PLANNER["full_windows_test_parts"]():
        yield Row("product", f"windows-tests/{part}", f"Test: product Windows ({part})", "win-x64", tier="Release",
                  artifacts=(f"product-ci-win-x64-{part}",), steps=("Test: product Windows",), runner="windows-2025")
    yield Row("product", "tooling", "Test: tooling", "linux-x64", tier="scripts", steps=("Test: tooling",))
    yield Row("product", "water", "Linux x64 water", "linux-x64", tier="Release",
              steps=("Build", "Test: water-kernel", "Test: water-census"))
    yield Row("product", "lint", "Test: native-lint", "linux-x64", tier="lint",
              steps=("Check native sources offline", "Test: native pack contract", "Check generated bindings"))
    for part in (1, 2, 3):
        yield Row("product", f"native-tidy/{part}", f"Test: native-tidy ({part})", "linux-x64", tier="lint",
                  steps=("Run clang-tidy offline",))
    yield Row("product", "native-sanitized", "Test: native-sanitized-linux-x64", "linux-x64", tier="sanitizers",
              steps=("Build and test with ASan and UBSan offline",))
    for rid in LIBRARIES:
        yield Row("product", rid, f"Build: native-{rid}", rid, tier="ABI",
                  artifacts=(f"khaoz-native-stage-{rid}",), steps=("Test: native GPU ABI",))
        if rid != "osx-arm64":
            system = "Windows" if rid == "win-x64" else "Linux offline"
            yield Row("product", f"worlddata/{rid}", f"Test: native-worlddata-{rid}", rid, tier="native world data",
                      steps=(f"Test: native world data on {system}",))
        managed = ("Test: managed native",)
        if rid == "osx-arm64":
            managed += ("Test: native physics",)
        yield Row("product", f"managed/{rid}", f"Test: native-managed-{rid}", rid, tier="managed native",
                  steps=managed)
        smoke = ("Verify native package receipt", "Test: native package JIT and NativeAOT on hosted runtime")
        if rid.startswith("linux-"):
            smoke += ("Test: native package JIT on headless Linux SDK",)
        yield Row("product", f"smoke/{rid}", f"Test: native-smoke-{rid}", rid, tier="JIT and NativeAOT", steps=smoke)
    yield Row("product", "package", "Package: native", artifacts=("khaoz-native-package",),
              steps=("Pack and inspect the native runtime and physics adapters",))
    yield Row("product", "unsupported", "Test: native-smoke-unsupported", "linux-musl-x64", tier="refusal",
              steps=("Verify native package receipt", "Test: UnsupportedRid on Linux musl"))
    yield Row("product", "metal", "Test: native-managed-osx-arm64", "osx-arm64", "candidate", "Metal",
              steps=("Test: managed native render packet on Metal", "Test: native Metal renderer programs"))
    yield Row("product", "startup-refusals", "Test: native-gpu-linux-x64", "linux-x64", "candidate", "native fixtures",
              ("vulkan-textured-results",), ("Test: managed GPU candidate",))
    yield Row("product", "vulkan", "Test: native-gpu-linux-x64", "linux-x64", "candidate", "sync",
              ("vulkan-textured-results",), ("Test: native GPU CTest", "Test: managed GPU candidate",
              "Test: native GPU scene preflight",
              "Test: managed native render packet", "Test: native Vulkan renderer programs",
              "Test: textured Vulkan golden"))
    for part in (1, 2, 3):
        yield Row("product", f"vulkan-faults/{part}", f"Test: native-gpu-faults-linux-x64 ({part})",
                  "linux-x64", "candidate", "sync", (f"vulkan-render-faults-{part}",),
                  ("Test: native GPU renderer faults",))
    yield Row("product", "sanitized", "Test: native-gpu-sanitized-linux-x64", "linux-x64", "candidate", "ASan and UBSan",
              ("vulkan-sanitized-results",), ("Build native GPU sanitizer binaries", "Test: sanitized native GPU resource lifetimes",
                     "Test: textured Vulkan golden with ASan and UBSan", "Test: paired Vulkan renderer with ASan and UBSan"))
    yield Row("product", "verdict", "CI passed")


def matrix():
    yield Row("all", "dispatch", "select legs", steps=("Record full desktop qualification",))
    yield Row("all", "vulkan-stage", "Build: Linux x64 native stage", "linux-x64",
              artifacts=("vulkan-suite-native-linux-x64",))
    yield Row("all", "metal-stage", "Verify native stage for the Metal candidate", "osx-arm64",
              artifacts=("metal-suite-native-osx-arm64",))
    for api, rid, label, runner, tier in (
            ("vulkan", "linux-x64", "ubuntu-latest", "ubuntu-24.04", "strict"),
            ("metal", "osx-arm64", "macos-26", "macos-26", "push")):
        backend = api + "-native"
        for provider in PROVIDERS:
            suffix = "-" + provider
            base = f"{label} / {backend}{suffix}"
            key = f"{api}/{provider}"
            for scope in SHARDS["shards"](backend):
                steps = ["Run test suite", "Record the shard report"]
                artifacts = [f"shard-report-{backend}{suffix}-{scope}"]
                if api == "vulkan":
                    steps.append("Validate the Vulkan suite receipt")
                    artifacts.append(f"vulkan-suite-strict-{provider}-{scope}")
                    if scope == "rest" and provider == "candidate":
                        steps.append("Run native candidate contracts without driver fixtures")
                else:
                    steps.append("Validate the Metal suite receipt")
                    # The portability comparison reads the golden deltas of the provider that runs every golden.
                    if provider == "control" and scope.startswith("render-"):
                        artifacts.append(f"golden-deltas-{backend}{suffix}-{scope}")
                    artifacts.append(f"metal-suite-{provider}-{scope}")
                    if scope == "render-2":
                        steps.append("Test: Metal Cocoa window contracts")
                yield Row("all", f"{key}/{scope}", f"{base} / {scope}", rid, provider, tier,
                          tuple(artifacts), tuple(steps), runner)
            if api == "vulkan":
                yield Row("all", f"{key}/sync", f"Vulkan sync workflow / {base} (sync validation)",
                          rid, provider, "sync", (f"vulkan-suite-sync-{provider}",),
                          ("Validate the Vulkan suite receipt", "Run the golden and compute suite under synchronisation validation"), runner)
            yield Row("all", f"{key}/summary", f"{base} / full suite", rid, provider, "census")
        yield from native_renderer(backend, f"{label} / {backend}", rid, tier, runner)
    leg, runner = SHARDS["WINDOWS_VULKAN"], RUNNERS["win-x64"]
    base = f"{runner} / vulkan-native"
    for scope in SHARDS["shards"](leg):
        yield Row("all", f"windows-vulkan/candidate/{scope}", f"{base} / {scope}", "win-x64", "candidate", "off",
                  (f"shard-report-{leg}-{scope}", f"vulkan-suite-{leg}-{scope}"),
                  ("Run test suite", "Validate the Vulkan suite receipt", "Record the shard report"), runner)
    yield Row("all", "windows-vulkan/candidate/summary", f"{base} / full suite", "win-x64", "candidate", "census")
    yield from native_renderer(leg, base, "win-x64", "strict", runner)


def native_renderer(leg, base, rid, tier, runner):
    key, base = f"{leg.removesuffix('-native')}/native-renderer", f"{base}-native-renderer"
    if leg == STOCK_METAL:
        yield Row("all", f"{key}/suite", base, rid, "candidate", tier,
                  (f"native-renderer-tests-{leg}",), ("Run test suite",), runner)
        return
    for part, _ in SHARDS["NATIVE_RENDERER_PARTS"]:
        yield Row("all", f"{key}/{part}", f"{base} / {part}", rid, "candidate", tier,
                  (f"native-renderer-tests-{leg}-{part}",), ("Run test suite",), runner)
    yield Row("all", f"{key}/summary", f"{base} / receipt", rid, "candidate", "census")


def stock_metal():
    base = f"macos-26 / {STOCK_METAL}"
    yield Row(STOCK_METAL, "dispatch", "select legs", steps=("Record the stock Metal suite",))
    for scope in SHARDS["shards"](STOCK_METAL):
        contracts = ("Test: Metal Cocoa window contracts",) if scope == "render-2" else ()
        yield Row(STOCK_METAL, scope, f"{base} / {scope}", "osx-arm64", "candidate", "push",
                  (f"shard-report-{STOCK_METAL}-{scope}", f"shard-trx-{STOCK_METAL}-{scope}"),
                  ("Run test suite", "Record the shard report", *contracts), "macos-26")
    yield Row(STOCK_METAL, "summary", f"{base} / full suite", "osx-arm64", "candidate", "census")


def references(route, rid):
    prefix = "desktop-packed / windows-goldens" if route == PACKED else route
    target = "windows" if rid == "win-x64" else rid
    name = f"vulkan-headless-{target}-reference"
    yield Row(route, "stage", f"{prefix} / Build", rid, artifacts=(f"vulkan-headless-native-{rid}",))
    yield Row(route, "reference", f"{prefix} / Test: freeze the managed Vulkan reference", rid,
              "control", "strict", (name, name + "-evidence") + (("windows-packed-vulkan-inputs",) if route == PACKED else ()),
              ("Bake into the scratch reference directory",), RUNNERS[rid])
    yield Row(route, "reference-verdict", f"{prefix} / CI passed", rid, tier="census")


def distribution():
    yield Row(PACKED, "feed", "desktop-packed / Package: desktop-feed", artifacts=("qualified-desktop-feed",))
    yield Row(PACKED, "sizes", "desktop-packed / Package: desktop-sizes", artifacts=("desktop-sizes",))
    for rid, (runner, profiles) in DESKTOP_PACKED_WINDOW_JOBS.items():
        for mode in ("jit", "aot"):
            yield Row(PACKED, f"{rid}/{mode}", f"desktop-packed / gpu-packed-{rid} / Test: {rid} packed JIT and NativeAOT",
                      rid, "candidate", "API debug" if rid == "osx-arm64" else "On",
                      (f"gpu-packed-{rid}", f"desktop-publish-sizes-{rid}"),
                      ("Package: measure the JIT and NativeAOT publishes",), RUNNERS[rid])
        for profile in profiles:
            job = f"desktop-packed / gpu-packed-window ({rid}, {runner}, {' '.join(profiles)}) / Test: {rid} packed window profiles"
            yield Row(PACKED, "window/" + profile, job, rid, "candidate", "API debug" if profile == "cocoa" else "sync",
                      (f"gpu-packed-window-{rid}",), runner=runner)
    for rid, cases in CASES.items():
        for scenario in cases:
            yield Row(PACKED, "refusals/" + scenario, f"desktop-packed / Test: packed refusals {rid}",
                      "linux-musl-x64" if scenario == "unsupported-rid" else rid,
                      "WARP and candidate" if rid == "win-x64" else "candidate", "startup refusal",
                      (f"gpu-packed-refusals-{rid}",), ("Test: isolated packed startup refusals",), RUNNERS[rid])
    yield from references(PACKED, "win-x64")
    yield Row(PACKED, "goldens", "desktop-packed / windows-goldens / windows-packed-vulkan-goldens / Test: Windows packed Vulkan goldens",
              "win-x64", "paired", "strict", ("windows-packed-vulkan-goldens",),
              ("Test: packed golden host refuses substituted assemblies",), "windows-latest")
    yield Row(PACKED, "showcase", "desktop-packed / showcase-packed-win-x64 / Test: Windows packed Showcase",
              "win-x64", "candidate", "sync", ("showcase-packed-win-x64", "showcase-packed-win-x64-evidence"),
              ("Test: collectible loads and packaged JPEG decoder",), "windows-latest")
    yield Row(PACKED, "verdict", "desktop-packed / CI passed")


def required_rows():
    rows = [*product(), *matrix(), *stock_metal(), *distribution()]
    for route, rid in HEADLESS.items():
        rows.extend(references(route, rid))
        for scope in [*SHARDS["shards"](SHARDS["HEADLESS_LEGS"][rid]), "sync"]:
            rows.append(Row(route, scope, f"{route} / Test: Vulkan headless {rid} / {scope}", rid, "paired",
                            "sync" if scope == "sync" else "strict",
                            (f"vulkan-headless-{rid}-{scope}", f"vulkan-headless-summary-{rid}-{scope}"),
                            ("Run both Vulkan providers",), RUNNERS[rid]))
    rows.append(Row(MINIMUM, "draw", f"{MINIMUM} / Test: packed Metal on macOS 15", "osx-arm64",
                    "candidate", "API debug", (MINIMUM,), runner="macos-15"))
    rows.append(Row(MINIMUM, "verdict", f"{MINIMUM} / CI passed"))
    for name, profile in PROFILES.items():
        if name != "cocoa":
            rid = profile.rid
            rows.append(Row(WSI, name, f"{WSI} / Probe Vulkan / {rid}", rid, "paired", "sync",
                            (f"vulkan-wsi-{rid}",), runner=DESKTOP_PACKED_WINDOW_JOBS[rid][0]))
    return rows
