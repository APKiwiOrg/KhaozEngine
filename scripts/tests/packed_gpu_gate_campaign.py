"""An independent hosted workflow inventory with locally generated artifacts."""

from pathlib import Path
import json
import runpy
import shutil
import subprocess
import sys
import tempfile
from unittest.mock import patch
import xml.etree.ElementTree as ET

from packed_gpu_assets import DIRECT_PACKAGES, LIBRARIES, NATIVE, NOTICE_FILE, read_json, sha256
from packed_gpu_gate import Hosted, collect
from packed_gpu_gate_host import REPO, RESOLVER, Run
from packed_gpu_gate_physical import Physical
from packed_gpu_sizes import collect as sizes
from packed_gpu_gate_cells import cells, player, probes, write
from packed_gpu_gate_cocoa import observation
import packed_gpu_gate_samples as samples
import packed_gpu_window
from native_source import source_identity
from native_stage import read_inventory
from gpu_suite_stage import qualification

TESTS = Path(__file__).parent
ROOT = TESTS.parents[1]
KIT = runpy.run_path(str(TESTS / "desktop-feed.test.py"))
PACKED = "desktop-packed"
WSI = "vulkan-window-system-probe"
MINIMUM = "metal-packed-macos-15"
WINDOWS = "vulkan-headless-windows"
ARM = "vulkan-headless-linux-arm64"
STOCK_METAL = "metal-native"
WINDOWS_RUNNER = "windows-latest"
RUNNERS = {"linux-x64":"ubuntu-24.04", "win-x64":WINDOWS_RUNNER, "linux-arm64":"ubuntu-26.04-arm", "osx-arm64":"macos-15"}
WINDOWS_JOBS = {"win-x64": ("windows-2025", "win32-lavapipe win32-swiftshader"),
                "linux-x64": ("ubuntu-26.04", "linux-x64-x11 linux-x64-wayland"),
                "linux-arm64": ("ubuntu-26.04-arm", "linux-arm64-x11 linux-arm64-wayland"),
                "osx-arm64": ("macos-26", "cocoa")}
VULKAN_SCOPES = ["rest", "projects-1", "render-1", *(f"render-{n}" for n in range(3, 13)), "sync"]
WINDOWS_VULKAN_SCOPES = ["rest", *(f"render-{n}" for n in range(1, 10))]
HEADLESS_SCOPES = {"linux-arm64": VULKAN_SCOPES,
                   "win-x64": ["rest", "projects-1", *(f"render-{n}" for n in range(1, 14)), "sync"]}


class Campaign:
    def __init__(self, test):
        work = tempfile.TemporaryDirectory()
        test.addCleanup(work.cleanup)
        self.root = Path(work.name).resolve()
        self.source = source_identity()
        self.branch = "feature/offline"
        self.runs = {}
        self.downloads = {}
        self.jobs = 0
        for number, route in enumerate(("product", "all", PACKED, ARM, WINDOWS, MINIMUM, WSI, STOCK_METAL), 1):
            workflow = "product-ci" if route == "product" else "cross-platform-gpu"
            info = dict(id=number, path=f".github/workflows/{workflow}.yml", repository=dict(full_name=REPO),
                        event="workflow_dispatch", head_sha=self.source["commit"], head_branch=self.branch,
                        run_attempt=1, status="completed", conclusion="success")
            self.runs[route] = Run(info, [], [])
        self.product()
        self.distribution(test)
        self.matrix()
        self.stock_metal()
        for route, rid in ((ARM, "linux-arm64"), (WINDOWS, "win-x64"), (PACKED, "win-x64")):
            self.headless(route, rid)
        self.physical()

    def job(self, route, name, steps=(), uploads=(), runner="ubuntu-26.04"):
        run = self.runs[route]
        self.jobs += 1
        job = dict(name=name, id=1000+self.jobs, status="completed", conclusion="success", run_id=run.info["id"],
                   run_attempt=1, head_sha=self.source["commit"], runner_group_name="GitHub Actions", labels=[runner],
                   started_at="2026-01-01T01:00:00Z", completed_at="2026-01-01T02:00:00Z",
                   steps=[dict(name=step, status="completed", conclusion="success") for step in steps])
        run.jobs.append(job)
        for upload in uploads:
            folder = self.root / route / upload
            folder.mkdir(parents=True, exist_ok=True)
            index = len(self.downloads) + 10000
            archive = self.root / f"{index}.zip"
            KIT["directory_archive"](folder, archive)
            self.downloads[index] = archive
            item = dict(name=upload, id=index, expired=False, digest="sha256:"+sha256(archive),
                        created_at="2026-01-01T01:30:00Z", workflow_run=dict(id=run.info["id"],
                        head_sha=job["head_sha"], head_branch=self.branch))
            run.artifacts.append(item)
        if len(uploads) == 1:
            return dict(id=index, sha256=sha256(archive), job=job["id"], bytes=archive.stat().st_size)

    def product(self):
        self.job("product", "Linux x64 product", ["Build"])
        self.job("product", "Build: product test output", ["Build"])
        for part in KIT["PRODUCT_TEST_PARTS"]:
            self.job("product", f"Test: product ({part})", ["Build", "Test: product"],
                     [f"product-ci-linux-x64-{part}"])
        self.job("product", "Build: Windows product test output", ["Build"], ["windows-test-output"], "windows-2025")
        for part in KIT["WINDOWS_TEST_PARTS"]:
            self.job("product", f"Test: product Windows ({part})", ["Test: product Windows"],
                     [f"product-ci-win-x64-{part}"], "windows-2025")
        self.job("product", "Test: tooling", ["Test: tooling"])
        self.job("product", "Linux x64 water", ["Build", "Test: water-kernel", "Test: water-census"])
        self.job("product", "Test: native-lint", ["Check native sources offline", "Check generated bindings",
                                                 "Test: native pack contract"])
        for part in (1, 2, 3):
            self.job("product", f"Test: native-tidy ({part})", ["Run clang-tidy offline"])
        self.job("product", "Test: native-sanitized-linux-x64", ["Build and test with ASan and UBSan offline"])
        stage = self.root / "stage"
        KIT["STAGE_FIXTURE"]["write_stage"](ROOT, stage)
        self.inventory = read_inventory(stage)
        uploads = {}
        for rid in RUNNERS:
            name = "khaoz-native-stage-" + rid
            shutil.copytree(stage / "lib" / rid, self.root / "product" / name)
            uploads[rid] = self.job("product", f"Build: native-{rid}", ["Test: native GPU ABI"], [name])
            if rid != "osx-arm64":
                system = "Windows" if rid == "win-x64" else "Linux offline"
                self.job("product", f"Test: native-worlddata-{rid}", [f"Test: native world data on {system}"])
            managed = ["Test: managed native"]
            if rid == "osx-arm64":
                managed.append("Test: native physics")
            self.job("product", f"Test: native-managed-{rid}", managed)
            steps = ["Verify native package receipt", "Test: native package JIT and NativeAOT on hosted runtime"]
            if rid.startswith("linux-"):
                steps.append("Test: native package JIT on headless Linux SDK")
            self.job("product", "Test: native-smoke-"+rid, steps)
        self.job("product", "Test: native-smoke-unsupported", ["Verify native package receipt", "Test: UnsupportedRid on Linux musl"])
        package = self.job("product", "Package: native", ["Pack and inspect the native runtime and physics adapters"],
                           ["khaoz-native-package"])
        self.producer = dict(repository=REPO, workflow="product-ci.yml", branch=self.branch, run=1, attempt=1,
                             rid_artifacts=uploads, package_archive=package, pack_sdk="10.0.405")
        samples.product(self.root / "product")
        self.job("product", "Test: native-gpu-linux-x64", ["Test: native GPU CTest", "Test: managed GPU candidate",
                 "Test: native GPU scene preflight", "Test: managed native render packet",
                 "Test: native Vulkan renderer programs", "Test: textured Vulkan golden"],
                 ["vulkan-textured-results"])
        for part in (1, 2, 3):
            self.job("product", f"Test: native-gpu-faults-linux-x64 ({part})",
                     ["Test: native GPU renderer faults"], [f"vulkan-render-faults-{part}"])
        self.job("product", "Test: native-gpu-sanitized-linux-x64", ["Build native GPU sanitizer binaries",
                 "Test: sanitized native GPU resource lifetimes", "Test: textured Vulkan golden with ASan and UBSan",
                 "Test: paired Vulkan renderer with ASan and UBSan"], ["vulkan-sanitized-results"])
        self.job("product", "Test: native-gpu-osx-arm64", ["Test: managed native render packet on Metal",
                                                        "Test: native Metal renderer programs"])
        self.job("product", "CI passed")

    def stage(self, rid):
        return qualification(rid, self.inventory[rid], self.source, self.producer)

    def feed(self, folder):
        self.feed_dir = feed = folder / "qualified-desktop-feed"
        feed.mkdir(parents=True)
        stage = self.root / "stage"
        shutil.copyfile(stage / "inventory.json", feed / "inventory.json")
        version = ET.parse(ROOT / "Directory.Build.props").findtext("./PropertyGroup/KhaozEngineVersion")
        packages = []
        for name in DIRECT_PACKAGES:
            archive = feed / f"{name}.{version}.nupkg"
            contents = KIT["package_files"](name, self.source, stage, [])
            contents[name + ".nuspec"] = contents[name + ".nuspec"].replace(KIT["VERSION"].encode(), version.encode())
            KIT["write_archive"](archive, contents)
            packages.append(dict(id=name, version=version, archive=archive.name, sha256=sha256(archive),
                                 run=1, attempt=1, origin="product-ci" if name == NATIVE else "cumulative-pack",
                                 artifact_ids=[self.producer["package_archive"]["id"]] if name == NATIVE else []))
        native = next(row for row in packages if row["id"] == NATIVE)
        first = self.inventory["osx-arm64"]
        manifest = dict(schema=2, source=self.source, abi=first["abi"], domains=first["domains"], version=version,
                        producer=self.producer, inventory_sha256=sha256(feed/"inventory.json"), packages=packages,
                        package_comparisons={NATIVE:dict(product_ci_sha256=native["sha256"])})
        digest = sha256(write(feed / "manifest.json", manifest))
        self.job(PACKED, "desktop-packed / Package: desktop-feed", uploads=["qualified-desktop-feed"])
        self.identity = dict(source=self.source, manifest_sha256=digest, abi=first["abi"],
                             package={k:native[k] for k in ("id","version","sha256")},
                             libraries={rid:dict(sha256=i["library"]["sha256"], abi=first["abi"], rid=rid)
                                        for rid, i in self.inventory.items()})
        kit = runpy.run_path(str(TESTS / "packed-gpu-sizes.test.py"))
        publisher = kit["DesktopSizeTests"]()
        publisher.root, publisher.feed, publisher.package = self.root, feed, feed / native["archive"]
        publisher.manifest, publisher.rows = feed / "manifest.json", self.root / "publish-rows"
        publisher.rows.mkdir()
        for rid in RUNNERS:
            pair = publisher.publish(rid)
            write(folder / ("desktop-publish-sizes-"+rid) / (rid+".json"), pair)
        size_dir = folder / "desktop-sizes"
        write(size_dir / "desktop-sizes.json", sizes(feed, digest, publisher.rows))
        for name in ("manifest.json", "inventory.json"):
            shutil.copyfile(feed / name, size_dir / name)
        self.job(PACKED, "desktop-packed / Package: desktop-sizes", uploads=["desktop-sizes"])
        return manifest, native

    def distribution(self, test):
        folder = self.root / PACKED
        manifest, native = self.feed(folder)
        for rid, runner in RUNNERS.items():
            cells(test, folder, manifest, self.identity, rid)
            self.job(PACKED, f"desktop-packed / gpu-packed-{rid} / Test: {rid} packed JIT and NativeAOT",
                     ["Package: measure the JIT and NativeAOT publishes"], ["gpu-packed-"+rid,"desktop-publish-sizes-"+rid], runner)
            platform, profiles = WINDOWS_JOBS[rid]
            self.job(PACKED, f"desktop-packed / gpu-packed-window ({rid}, {platform}, {profiles}) / Test: {rid} packed window profiles",
                     uploads=["gpu-packed-window-"+rid], runner=platform)
            if rid != "osx-arm64":
                self.windows(rid, platform, profiles)
        for rid in ("win-x64", "linux-x64"):
            name = "gpu-packed-refusals-" + rid
            write(folder / name / "feed.json", manifest)
            probes(folder / name, rid, self.identity)
            self.job(PACKED, "desktop-packed / Test: packed refusals " + rid, ["Test: isolated packed startup refusals"],
                     [name], RUNNERS[rid])
        player(test, folder, self.feed_dir, self.root / "stage/lib/win-x64/khaoz_native.dll", native["archive"],
               manifest["version"], manifest["abi"], self.source)
        self.job(PACKED, "desktop-packed / showcase-packed-win-x64 / Test: Windows packed Showcase",
                 ["Test: collectible loads and packaged JPEG decoder"],
                 uploads=["showcase-packed-win-x64", "showcase-packed-win-x64-evidence"], runner=WINDOWS_RUNNER)
        self.job(PACKED, "desktop-packed / CI passed")
        directory = self.root / MINIMUM / MINIMUM
        stage = self.stage("osx-arm64")
        write(directory / "qualification.json", dict(stage, producer=dict(stage["producer"],
              package=dict(name=native["archive"], sha256=native["sha256"]), rid_artifacts={
              "khaoz-native-stage-osx-arm64": self.producer["rid_artifacts"]["osx-arm64"]})))
        write(directory / "packages.json", {native["archive"]: native["sha256"]})
        shutil.copyfile(self.root / "stage" / NOTICE_FILE, directory / NOTICE_FILE)
        write(directory / "draw.json", dict(os="Unix 15.0", rid="osx-arm64", disposed=True,
              readback=dict(pixels=16,rgba8=[0,255,0,255]), image=dict(Sha256=stage["sha256"], Abi=stage["abi"]),
              device=dict(Device="CppMetalDevice", Adapter="Apple GPU", AppleFamily=8, DeviceClass="MTLDebugDevice",
                          ApiValidationRequested=True, Fault=None)))
        self.job(MINIMUM, MINIMUM+" / Test: packed Metal on macOS 15", uploads=[MINIMUM], runner="macos-15")
        self.job(MINIMUM, MINIMUM+" / CI passed")

    def windows(self, rid, runner, profiles):
        directory = self.root / WSI / ("vulkan-wsi-"+rid)
        sys.path.insert(0, str(ROOT / "native/probes/window-system"))
        from test_compare_receipts import on_profile, receipt
        stage = self.stage(rid)
        stage["producer"] = dict(self.producer, rid_artifacts={"khaoz-native-stage-"+rid:self.producer["rid_artifacts"][rid]})
        write(directory / "profile-stage.json", stage)
        for profile in profiles.split():
            kind = "Win32" if rid == "win-x64" else "X11" if profile.endswith("-x11") else "Wayland"
            for provider in ("managed", "cpp"):
                data = on_profile(receipt(provider, packed_gpu_window.STOCK_HOST), profile, kind)
                data.update(commit=self.source["commit"], nativeInputs=self.source["native_inputs"], abi=stage["abi"],
                            loadedNative=self.identity["libraries"][rid])
                data["artifacts"]["native"] = stage["sha256"]
                write(directory / f"profile-{profile}-{provider}.json", data)
            write(directory / f"profile-{profile}-expected.json", dict(data, stage=stage))
        self.job(WSI, f"{WSI} / Probe Vulkan / {rid}", uploads=["vulkan-wsi-"+rid], runner=runner)

    def staged_image(self, folder, rid, name):
        directory = folder / name
        write(directory / "qualification.json", self.stage(rid))
        shutil.copyfile(self.root / "stage/lib" / rid / LIBRARIES[rid], directory / LIBRARIES[rid])

    def matrix(self):
        folder = self.root / "all"
        self.job("all", "select legs", ["Record full desktop qualification"])
        self.staged_image(folder, "linux-x64", "vulkan-suite-native-linux-x64")
        self.staged_image(folder, "osx-arm64", "metal-suite-native-osx-arm64")
        self.job("all", "Build: Linux x64 native stage", uploads=["vulkan-suite-native-linux-x64"])
        self.job("all", "Verify native stage for the Metal candidate", uploads=["metal-suite-native-osx-arm64"])
        for backend, os, runner, scopes in (
                ("vulkan-native", "ubuntu-latest", "ubuntu-24.04", VULKAN_SCOPES),
                ("metal-native", "macos-26", "macos-26", ["rest", "projects-1", "render-1", "render-2"])):
            for provider in ["control", "candidate"]:
                leg = backend + "-" + provider
                for scope in scopes:
                    steps = ["Run test suite","Record the shard report"]
                    job = f"{os} / {leg} / {scope}"
                    uploads = []
                    if backend == "vulkan-native":
                        tier = "sync" if scope == "sync" else "strict"
                        if scope == "sync":
                            job = f"Vulkan sync workflow / {os} / {leg} (sync validation)"
                            steps = ["Run the golden and compute suite under synchronisation validation"]
                        steps.append("Validate the Vulkan suite receipt")
                        name = f"vulkan-suite-{tier}-{provider}" + ("" if scope == "sync" else "-"+scope)
                        stage = self.stage("linux-x64")
                        samples.vulkan(folder/name, scope, provider, stage, ordinary=True, filename="vulkan-suite.json")
                        samples.vulkan(folder/name/"vulkan-probe", "probe", provider, stage, tier=tier, filename="probe.json")
                        if scope == "rest" and provider == "candidate":
                            steps.append("Run native candidate contracts without driver fixtures")
                            samples.vulkan(folder/name/"vulkan-native-contracts", "contracts", provider, stage, filename="receipt.json")
                    else:
                        name = f"metal-suite-{provider}-{scope}"
                        steps.append("Validate the Metal suite receipt")
                        if scope == "render-2":
                            steps.append("Test: Metal Cocoa window contracts")
                        stage = self.stage("osx-arm64") if provider == "candidate" else None
                        samples.metal_suite(folder/name, scope, provider, stage)
                        if provider == "control" and scope.startswith("render-"):
                            deltas = f"golden-deltas-{leg}-{scope}"
                            samples.golden_deltas(folder/deltas, scope)
                            uploads.append(deltas)
                    if scope != "sync":
                        report = f"shard-report-{leg}-{scope}"
                        samples.shard(folder/name, folder/report/f"{backend}-{scope}.json", backend, scope)
                        uploads.append(report)
                    self.job("all", job, steps, [name, *uploads], runner)
                self.job("all", f"{os} / {leg} / full suite")
            self.native_renderer(folder, backend, f"{os} / {backend}", runner)
        leg = "windows-vulkan-native"
        for scope in WINDOWS_VULKAN_SCOPES:
            name, report = f"vulkan-suite-{leg}-{scope}", f"shard-report-{leg}-{scope}"
            samples.vulkan(folder/name, scope, "candidate", self.stage("win-x64"), ordinary=True,
                           filename="vulkan-suite.json", tier="off", leg=leg)
            samples.shard(folder/name, folder/report/f"{leg}-{scope}.json", leg, scope)
            self.job("all", f"{WINDOWS_RUNNER} / vulkan-native / {scope}",
                     ["Run test suite", "Validate the Vulkan suite receipt", "Record the shard report"],
                     [report, name], WINDOWS_RUNNER)
        self.job("all", f"{WINDOWS_RUNNER} / vulkan-native / full suite")
        self.native_renderer(folder, leg, f"{WINDOWS_RUNNER} / vulkan-native", WINDOWS_RUNNER)

    def native_renderer(self, folder, leg, base, runner):
        parts = [""] if leg == STOCK_METAL else [part for part, _ in samples.SHARDS["NATIVE_RENDERER_PARTS"]]
        for part in parts:
            name = f"native-renderer-tests-{leg}" + (part and f"-{part}")
            receipt = f"native-renderer-{leg.removeprefix('windows-')}.trx"
            samples.native_trx(folder / name / receipt, f"{leg}-renderer", part)
            self.job("all", f"{base}-native-renderer" + (part and f" / {part}"), ["Run test suite"], [name], runner)
        if parts != [""]:
            self.job("all", f"{base}-native-renderer / receipt")

    def stock_metal(self):
        folder = self.root / STOCK_METAL
        self.job(STOCK_METAL, "select legs", ["Record the stock Metal suite"])
        for scope in ("rest", "projects-1", "render-1", "render-2"):
            name, report = f"shard-trx-metal-native-{scope}", f"shard-report-metal-native-{scope}"
            samples.plain(folder / name)
            samples.shard(folder / name, folder / report / f"metal-native-{scope}.json", "metal-native", scope)
            steps = ["Run test suite", "Record the shard report"]
            if scope == "render-2":
                samples.window_contracts(folder / name / "metal-window-contracts")
                steps.append("Test: Metal Cocoa window contracts")
            self.job(STOCK_METAL, "macos-26 / metal-native / " + scope, steps, [report, name], "macos-26")
        self.job(STOCK_METAL, "macos-26 / metal-native / full suite")

    def headless(self, route, rid):
        folder = self.root / route
        prefix = "desktop-packed / windows-goldens" if route == PACKED else route
        self.staged_image(folder, rid, "vulkan-headless-native-" + rid)
        self.job(route, prefix+" / Build", uploads=["vulkan-headless-native-"+rid])
        frozen = samples.reference(folder, "windows" if rid == "win-x64" else rid, self.stage(rid))
        uploads = [frozen[0].name, frozen[0].name+"-evidence"]
        if route == PACKED:
            samples.golden(folder, self.stage(rid), self.feed_dir, frozen)
            uploads.append("windows-packed-vulkan-inputs")
            self.job(route, prefix+" / windows-packed-vulkan-goldens / Test: Windows packed Vulkan goldens",
                     ["Test: packed golden host refuses substituted assemblies"],
                     uploads=["windows-packed-vulkan-goldens"], runner=WINDOWS_RUNNER)
        else:
            for scope in HEADLESS_SCOPES[rid]:
                samples.pair(folder, scope, self.stage(rid), frozen)
                self.job(route, prefix+f" / Test: Vulkan headless {rid} / {scope}", ["Run both Vulkan providers"],
                         [f"vulkan-headless-{rid}-{scope}", f"vulkan-headless-summary-{rid}-{scope}"], RUNNERS[rid])
        self.job(route, prefix+" / Test: freeze the managed Vulkan reference",
                 ["Bake into the scratch reference directory"], uploads, RUNNERS[rid])
        self.job(route, prefix+" / CI passed")

    def physical(self):
        observations = {}
        for provider in ("managed", "cpp"):
            for scenario in ("retina-resize", "in-flight-close"):
                name = provider + "-" + scenario
                raw = observation(scenario, self.identity["libraries"]["osx-arm64"], provider, commit=self.source["commit"])
                path = write(self.root / (name+".json"), raw)
                observations[name] = dict(file=path.name, sha256=sha256(path))
        self.index = write(self.root / "index.json", dict(observations=observations, source=self.source,
                                                         package=self.identity["package"]))

    def finish(self, runs=None):
        def fetch(command, endpoint, *, stdout, **unused):
            index = int(endpoint.split("/")[-2])
            stdout.write(self.downloads[index].read_bytes())
            stdout.seek(0)
            return subprocess.CompletedProcess(command, 0)

        with tempfile.TemporaryDirectory(dir=self.root) as scratch, patch.object(RESOLVER["GITHUB"], "run", fetch):
            report = collect(self.source, self.branch, runs or self.runs, Hosted(Path(scratch), self.source, self.branch), Physical(self.index))
            return json.loads(json.dumps(report, allow_nan=False))
