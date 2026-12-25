"""Systems, stages, test selections and admission rules of the C++ Vulkan run on a real NVIDIA driver."""

from dataclasses import dataclass, replace
import re
import subprocess

RENDER = "KhaozEngine.Render.Tests"
CANDIDATE = "KhaozEngine.Gpu.Vulkan.Tests"
HARDWARE, REHEARSAL = "hardware", "rehearsal"
NOT_A_CPP_TEST = "Metal", "D3D11", "NativeRenderer"


@dataclass(frozen=True)
class System:
    rid: str
    runner: str
    shell: str
    root: str
    python: str
    # Minutes after which GitHub cancels the paid job, and after which no test goes on. Both count from its start.
    cap: int
    clock: int


# The root is the same absolute path on the free and the paid machine, because the tests find their goldens
# through the source path that the compiler recorded.
SYSTEMS = {
    "linux": System("linux-x64", "machine/gpu=t4/cpu=4/tenancy=on_demand/regions=us-east-1/id={job}", "bash",
                    "/home/runner/ke-hardware", "/usr/bin/python3", cap=60, clock=50),
    "windows": System("win-x64", "gpu-t4-windows", "powershell", "C:/ke-hardware",
                      "C:/ke-hardware/tools/python/python.exe", cap=55, clock=48),
}


@dataclass(frozen=True)
class Adapter:
    vendor: int
    driver_id: int
    name: str
    device: str


# Vulkan's registered vendor and driver IDs: NVIDIA proprietary, and Mesa with llvmpipe.
ADAPTERS = {
    HARDWARE: Adapter(0x10DE, 4, "", "discrete"),
    REHEARSAL: Adapter(0x10005, 13, "llvmpipe", "llvmpipe"),
}


# Microsoft's NVIDIA driver for Azure T4 machines, the file the other modes install.
GRID_URL = ("https://download.microsoft.com/download/0f21fd13-2390-4c79-876a-87ae3dc724c6/"
            "596.86_grid_win10_win11_server2022_server2025_dch_64bit_international_azure_swl.exe")
GRID_SHA256 = "242780736af5af2a3329e287b496645d5feaabe0cc249820b8037e60f10d7ae3"


@dataclass(frozen=True)
class Run:
    stage: str
    name: str
    minutes: int
    kind: str = "tests"
    assembly: str = RENDER
    selection: str = ""
    provider: str = "candidate"
    validation: str = ""
    loader: str = "audit"
    golden: str = ""
    systems: tuple = tuple(SYSTEMS)
    # A long run is split by test class into this many processes, so none of them grows for long. They share the minutes.
    parts: int = 1
    group: str = ""
    # A run of what no other stage selects takes the facts that match this pattern.
    rest: str = ""
    # The classes that the first process of a split run takes. Without it the classes are dealt out evenly.
    first: str = ""
    # The workflow step that starts it, if that is not the one of its stage.
    step: str = ""
    # Whether the loader unloads the driver with the last instance, as it does for a game.
    unloads: bool = False
    # Whether each crash has to show, also one after the last result, so it leaves the native stack of the process.
    dumps: bool = False
    # Whether a pass is worth nothing without it.
    required: bool = False
    # Whether its devices start with the pipelines that earlier ones of its provider saved, as a game's next start does.
    cached: bool = False

    @property
    def started_by(self):
        return self.step or self.stage


def any_of(*names):
    return "(" + "|".join(f"FullyQualifiedName~{name}" for name in names) + ")"


def none_of(*names):
    return "&".join(f"FullyQualifiedName!~{name}" for name in names)


ORDINARY = ("Category!=Diagnostic&Category!=LiveSocket&VulkanFixture!=Required&VulkanFixture!=Window"
            "&NativeRendererGpu!=Required")
FACTS = "FullyQualifiedName~GpuTests.&" + none_of(*NOT_A_CPP_TEST)

RINGS = any_of(
    "UniformsGpuTests.", "UniformCopyGpuTests.", "UniformRewriteGpuTests.", "UniformRewriteGuardGpuTests.",
    "RingGpuTests.", "GpuUniformRingSharedTests.", "FrameBoundaryGpuTests.", "UploadShapeGpuTests.",
    "UploadAttributionGpuTests.", "ResourceUploadGpuTests.", "CopyBufferOffsetGpuTests.", "ScaledCopyGpuTests.",
    "ReadbackGpuTests.", "FenceGpuTests.", "FenceSubmissionGpuTests.", "StagingTextureAdmissionGpuTests.",
    "FrameAllocationGpuTests.", "SharedEntryPointGpuTests.", "ScissorGpuTests.", "ScissorClipGpuTests.",
    "ThreadingGpuTests.", "ContentionGpuTests.", "BindBudgetGpuTests.")
COMPUTE = any_of(
    ".Compute", "ComputeGpuTests.", "ComputeArithmeticGpuTests.", "TimestampGpuTests.", "VertexStageBufferSeamGpuTests.",
    "StorageBufferGpuTests.", "OceanFftGpuTests.")
# Long picture-quality sweeps over many frames. They need 236 minutes on lavapipe and 70 on hosted Metal.
SWEEPS = (
    ".TemporalFollow", ".TemporalPerspectiveFollow", ".TemporalLongHoldFollow", ".TemporalMoving",
    ".TemporalMotionClarity", ".TemporalDaylightShadow", ".TemporalShadowEdgeLag", ".TemporalGameShadowGrain",
    ".TemporalStaticOrbit", ".TemporalTextureLight", ".TemporalFastEdge", ".TemporalGhosting",
    ".TemporalStabilityGpuTests.", ".TemporalVisibilityFullyLit", ".TemporalLitVisibility", ".TemporalPassingBox",
    ".TemporalNarrowCrossing", ".TemporalDiagonalDetail", ".TemporalStablePeak", ".TemporalStableDetail",
    ".TemporalConvergedStability", ".TemporalDetailStore", ".TemporalDetailExactCost", ".TemporalAcceptanceRig",
    "PathShareGpuTests.", "CostPerfGpuTests.")
TEMPORAL = f"FullyQualifiedName~.Temporal&{FACTS}&{ORDINARY}"
# Prints the device memory that temporal targets hold while they are replaced and after they are released.
MEMORY = ".TemporalEntryFlipMemoryGpuTests."
CONTRACTS = ("Category=Native&VulkanFixture!=Required&VulkanFixture!=Window"
             "&FullyQualifiedName!~CandidateNativeAssetRefusals"
             "&FullyQualifiedName!~PinnedStartupReportsLibraryAndDriverRefusals")

STAGES = "adapter", "rings", "compute", "passes", "goldens", "window", "temporal", "recheck"
# Contract tests that the verdict names by themselves.
NAMED = "PipelineCacheStartsTheNextDeviceWarm", "PipelineCacheReplacesAFileFromElsewhere"
# Results that the verdict names by themselves, with the issue a failure belongs to while the commit still has it.
WATCHED = {"ShadowParity_FlagOnVsOff": "#2270"}
# The reason to stop a Windows machine on which the install of the graphics driver failed or took too long.
DRIVER_MISSING = "GRAPHICS_DRIVER_MISSING"
# The reason to stop a machine on which the validation layer does not load. Most of what a pass has to finish needs it.
LAYER_MISSING = "VALIDATION_LAYER_MISSING"
# How a run ends that got through its whole selection.
COMPLETE = "finished", "passed"
# How a window learns that a present is over: from a fence, or by waiting until the present queue is idle.
FENCE, IDLE = "present fence", "queue idle"
# What each Vulkan loader of the window stage has to lead the C++ backend to. The loader of Ubuntu 22.04 hides the
# extensions behind the fences from every driver, and the lavapipe of that system has none to hide.
ROUTES = {
    (HARDWARE, "linux"): {"archive": FENCE, "machine": IDLE},
    (HARDWARE, "windows"): {"machine": FENCE},
    (REHEARSAL, "linux"): {"archive": IDLE, "machine": IDLE},
    (REHEARSAL, "windows"): {"machine": FENCE},
}
# The render passes that players see most, each at the settings its test sets: models with shadows and lights, then
# terrain, water, tiles and sky, then sprites, text, widgets, particles and trails.
SCENE_PASSES = (r"\.(Render3D(Skinned\w*|GpuSkinning|Preview)|GpuSkinningRepro|SkinnedLimb|SkinnedFrustumCulling|ShadowContact|"
                r"LowSunShadow|ShadowCascadeCull|CascadeHandoffBlend|CascadeStoreIntent|BlobShadowReceiver|MsaaScene|MsaaPostFxaa|"
                r"MsaaResolveTarget|Bloom|Fxaa|AmbientOcclusion|PointLight|RenderScale)(Gpu|Golden)Tests$")
WORLD_PASSES = (r"\.(TexturedTerrainRender|SplatTerrain|SplatTerrainDistance|TerrainFarTier|TerrainShadowCasting|SplatRender|"
                r"PropBlobShadow|Foliage|PropLodCrossfade|PropHlodCluster|TileGroundMaterial|TileOverlayFeather|"
                r"TileWorldSnapshotDrawFrame|TileWorldPropHlod|WaterFlatPlane|WaterShore|WaterQueue|AtmosphereHorizon|"
                r"AtmosphereFogHorizon|WorldLook|Starfield)(Gpu|Golden)?Tests$")
SCREEN_PASSES = (r"\.(SpriteBatch\w*|ButtonLabelScale|ButtonStateTint|HudTextBaseline|PopupPanelBorder|TabBar\w*|TextFieldClip|"
                 r"TooltipOpacity|RadialMenu|SlotGridContent|DrawStringScale|WidgetTextScaleForward|BootScreenVisual|"
                 r"FlipbookParticle|TexturedBillboard|ParticleSceneExtensions|Vfx|GroundDecalBatch)(Gpu|Golden)?Tests$")
ORDINARY_GOLDENS = (r"\.(GoldenSnapshot(ShaderTrace)?|GoldenTileWorld|AtmosphereSky|CascadeShadow|SplatTerrainGrid)"
                    r"(Gpu|Golden)?Tests$")
# Draws a golden scene again to list its shaders, and compares it with the picture of that scene.
TRACE = "GoldenSnapshotShaderTraceTests.Golden3D_TexturedMeshUsesOnlyBundledShaders"
TRACED = "GoldenSnapshotTests.Golden3D_TexturedMesh"
# A shadowed skinned model, so a graphics pipeline for each of its passes.
CACHED = ".Render3DSkinnedGpuTests."
CACHE_STARTS = "cold", "warm"
# A fault here moves every later picture.
MOTION_PASSES = "MotionTarget|FarFromOrigin"
# The passes that store, discard and reload depth run before the other ones.
DEPTH_PASSES = "Shadow|Skin|Cull|Lod|Crossfade|Cascade|Caster|Attachment|Msaa|Depth"


PIPELINE_READ = "vkGetPipelineExecutablePropertiesKHR/count-before"
OWNER_TEST, SUBMIT_LOSS = "CompilerOwnerPrecedesCallerChecks", "ASubmitLossIsQuietAndEveryLaterReadReportsItLikeTheControl"
# Loses the device of one backend while no other one is in the process, so a crash names its backend.
LOST_ALONE = "ALostDeviceClosesWithItsPipelineAndNoOtherBackend"
# The fixture cases that close a managed device without a window after a simulated loss. Its instance goes before the
# device then, which can end the process, so each one gets a process of its own.
LOSSES = {
    "faulted": ("faulted", False, None), "faulted-disposed": ("faulted-disposed", False, None),
    "faulted-read-start": ("faulted", True, "read-start"), "faulted-count": ("faulted", True, PIPELINE_READ),
    "fault-at-start": ("fault-at-start", True, PIPELINE_READ),
}


def owner_case(state, supported, throw_at):
    thrown = f'"{throw_at}"' if throw_at else "null"
    return f'FullyQualifiedName~.{OWNER_TEST}&DisplayName~state: "{state}", supported: {supported}, throwAt: {thrown}'


def loss_runs():
    selections = {name: owner_case(*case) for name, case in LOSSES.items()}
    selections["submit"] = f"FullyQualifiedName~.{SUBMIT_LOSS}"
    for backend in ("cpp", "managed"):
        selections[f"alone-{backend}"] = f'FullyQualifiedName~.{LOST_ALONE}&DisplayName~backend: "{backend}"'
    shared = Run("rings", "", 3, assembly=CANDIDATE, validation="1", loader="fixture", systems=("linux",), group="loss",
                 step="passes", unloads=True, dumps=True, required=True)
    yield from (replace(shared, name=f"loss-{name}", selection=selection) for name, selection in selections.items())
    # The same case with the driver kept, because the crash can come from the unload.
    yield replace(shared, name="loss-faulted-count-kept", selection=selections["faulted-count"], unloads=False)


def runs(golden_filter):
    """Every run in the order it spends paid minutes. The golden selection is read from the checkout."""
    linux = ("linux",)
    return (
        Run("adapter", "report", 3, selection="FullyQualifiedName~GpuCapabilitiesDiagTests.LiveDeviceReportsName",
            validation="strict"),
        # What a pass has to finish, with the time it takes when each device has to start the GPU, and a margin. A run that
        # needs less leaves the rest to the next one. The steps and their limits are the workflow's, so a run can sit in a
        # step that carries the name of another stage.
        Run("rings", "contracts", 9, assembly=CANDIDATE, selection=CONTRACTS, validation="strict", required=True),
        Run("window", "smoke", 3, kind="window", validation="sync", step="rings", required=True),
        Run("cache", "pipelines", 2, kind="cache", selection=f"{any_of(CACHED)}&{ORDINARY}", step="rings",
            required=True),
        # The native renderer's own fault tests stay with the renderer. These few need seconds and leave
        # their minute to the memory runs, which print nothing if they are cut off.
        Run("rings", "render-fixture", 1, selection="VulkanFixture=Required&FullyQualifiedName!~.Native",
            validation="1", loader="fixture", systems=linux, step="compute", required=True),
        # Alone in a process, so nothing else moves its count of bytes.
        Run("passes", "memory", 2, selection=f"{any_of(MEMORY)}&{ORDINARY}", step="compute", required=True),
        Run("passes", "memory-managed", 2, selection=f"{any_of(MEMORY)}&{ORDINARY}", provider="control", step="compute",
            required=True),
        Run("compute", "render", 3, selection=f"{COMPUTE}&{FACTS}&{ORDINARY}", validation="strict", step="passes",
            required=True),
        Run("rings", "render", 5, selection=f"({RINGS}|FullyQualifiedName~.Candidate)&FullyQualifiedName!~.Compute"
            f"&{none_of(*NOT_A_CPP_TEST)}&{ORDINARY}", validation="strict", step="passes", required=True),
        Run("rings", "native", 6, kind="native", step="passes", required=True),
        # The fixture that holds submits and waits is built for POSIX only.
        Run("rings", "fixture", 6, assembly=CANDIDATE, selection="Category=Native&VulkanFixture=Required"
            f'&{none_of(f".{SUBMIT_LOSS}", f".{LOST_ALONE}")}&(FullyQualifiedName!~.{OWNER_TEST}|DisplayName!~state: "fault)',
            validation="1", loader="fixture", systems=linux, step="passes", required=True),
        *loss_runs(),
        # The sample starts with what players see most.
        Run("passes", "scene", 2, validation="sync", rest=SCENE_PASSES, cached=True),
        Run("passes", "world", 2, validation="sync", rest=WORLD_PASSES, cached=True),
        Run("passes", "screen", 1, validation="sync", rest=SCREEN_PASSES, cached=True),
        # The managed backend draws the reference on this very GPU, so a driver difference cancels out.
        Run("goldens", "reference", 6, selection=f"{golden_filter}&{ORDINARY}", provider="control", golden="record", parts=2,
            first=ORDINARY_GOLDENS, cached=True),
        Run("goldens", "compare", 6, selection=f"({golden_filter}|{any_of(f'.{TRACE}')})&{ORDINARY}", golden="compare",
            parts=2, first=ORDINARY_GOLDENS, cached=True),
        Run("passes", "motion", 4, validation="sync", rest=MOTION_PASSES, step="window", cached=True),
        Run("passes", "depth", 5, validation="sync", parts=2, rest=DEPTH_PASSES, step="temporal", cached=True),
        # A Windows T4 costs about six times as much a minute, so what follows runs in the Linux pass only.
        Run("passes", "others", 6, validation="sync", parts=3, rest=".", systems=linux, step="temporal", cached=True),
        # Last of the tests, so it is what gives way when the minutes run out.
        Run("temporal", "core", 5, selection=f"{TEMPORAL}&{none_of(MEMORY, *SWEEPS)}", parts=4, systems=linux,
            cached=True),
        Run("recheck", "managed", 5, kind="recheck", provider="control"),
    )


# GPU facts that no stage runs, by the attribute and name they carry. The first match names them.
LEFT_OUT = {
    "tests of other backends": "Metal|D3D11",
    "native renderer": "NativeRenderer",
    "cost and bench": r"(Perf|Bench|Cost)GpuTests\.",
    # Reads the committed goldens of every backend and opens no device.
    "comparison of committed goldens": r"\.CrossBackendGoldenTests\.",
    "temporal sweeps": rf"(?=.*\.Temporal)({'|'.join(map(re.escape, SWEEPS))})",
}
BY_CATEGORY = "diagnostic and fixture"


def open_issues(checkout):
    """The watched issues that this commit still has. An unknown shape counts as fixed, so a failure stays a finding."""
    path = checkout / "KhaozEngine.Render3D/Scene3D.CascadeGeometry.cs"
    source = path.read_text(encoding="utf-8-sig") if path.is_file() else ""
    # The skin upload inside the cascade pass ends it on the C++ providers, and the discarded depth is gone.
    shadow_pass = re.search(r"\n    void RenderShadowDepthPass\(.*?\n    }\n", source, re.S)
    return ["#2270"] if shadow_pass and "UploadSkinnedShadowSlots(" in shadow_pass[0] else []


def elsewhere(system, golden_filter=""):
    """The render tests that a pass on this system leaves to the other one."""
    return [run for run in runs(golden_filter) if system not in run.systems
            and (run.kind, run.assembly, run.loader) == ("tests", RENDER, "audit")]


def required(system):
    """What a pass on this system has to finish, read from the tested commit and not from what the archive holds."""
    return [f"{run.stage}/{run.name}" for run in runs("") if run.required and system in run.systems]


def windows(system):
    """The windows of the C++ backend: both hosts, once for each Vulkan loader."""
    return tuple(f"cpp-{host}-{loader}" for loader in ROUTES[HARDWARE, system] for host in ("silk", "sdl"))


def step_minutes(step, golden_filter=""):
    # The processes of a group share its minutes.
    return sum({(run.stage, run.group or run.name): run.minutes for run in runs(golden_filter)
                if run.started_by == step}.values())


class AdmissionRefusal(ValueError):
    def __init__(self, reason, detail):
        super().__init__(detail)
        self.reason = reason


# Every input of the other modes with the value that leaves its mode off.
OTHER_MODES = {
    "FILTER": "FullyQualifiedName~GpuCapabilitiesDiagTests", "LEGS": "all", "COVERAGE_COST_UNIT": "",
    "COVERAGE_PERF_UNIT": "", "COVERAGE_PERF_MANIFEST_SHA256": "", "COVERAGE_PERF_WORKLOAD_SHA": "",
    "RENDERER_PERF_UNIT": "", "RENDERER_PERF_MANIFEST_SHA256": "", "RENDERER_PERF_WORKLOAD_SHA": "",
}


def on_a_branch(commit, checkout):
    """Whether a branch of this repository contains the commit. GitHub serves the commits of forks from here as well."""
    found = subprocess.run(["git", "-C", str(checkout), "for-each-ref", "--count=1", "--contains", commit,
                            "refs/remotes/origin"], capture_output=True, text=True, check=False)
    return found.returncode == 0 and bool(found.stdout.strip())


def admit(inputs, branched):
    """Return the chosen systems, or refuse before any paid runner is asked for."""
    if inputs["WORKFLOW_RUN_ATTEMPT"] != "1":
        raise AdmissionRefusal("RERUN", "A re-run would spend paid minutes again. Dispatch a new run")
    if inputs["WORKFLOW_EVENT"] != "workflow_dispatch":
        raise AdmissionRefusal("EVENT", "Only a person may start paid machines, by a dispatch")
    if inputs["WORKFLOW_REF"] != "refs/heads/main":
        raise AdmissionRefusal("WORKFLOW_REF", "Only main's workflow may start paid machines. Dispatch it from main")
    changed = [name for name, off in OTHER_MODES.items() if inputs[name] != off]
    if changed:
        raise AdmissionRefusal("MIXED_MODES", f"The C++ Vulkan run cannot be mixed with {', '.join(changed)}")
    if not re.fullmatch(r"[0-9a-f]{40}", inputs["TESTED_REF"]):
        raise AdmissionRefusal("COMMIT", "ref must be the full commit SHA")
    if not branched(inputs["TESTED_REF"]):
        raise AdmissionRefusal("NO_BRANCH", "No branch of this repository contains ref, so it can be a stranger's commit")
    if not re.fullmatch(r"[1-9][0-9]{0,19}", inputs["CPP_VULKAN_PRODUCT_RUN"]):
        raise AdmissionRefusal("PRODUCT_RUN", "cpp-vulkan-product-run must be a Product CI run ID")
    chosen = {"linux": ["linux"], "windows": ["windows"], "both": ["linux", "windows"]}.get(inputs["CPP_VULKAN_SYSTEMS"])
    if chosen is None:
        raise AdmissionRefusal("SYSTEMS", "cpp-vulkan-systems must be linux, windows or both")
    return chosen


def matrix_row(name, run_id="", attempt=""):
    """The machine for one system. machine.dev gives a machine to the job that asks for its exact label."""
    system = SYSTEMS[name]
    runner = system.runner.format(job=f"{run_id}-{attempt}-cpp-vulkan-{name}")
    row = {"system": name, "runner": runner, "shell": system.shell, "root": system.root, "cap": system.cap,
           "clock": system.clock, "tool": f"{system.python} -B {system.root}/source/scripts/vulkan-hardware.py"}
    return row if name == "linux" else {**row, "driver": GRID_URL, "driver-sha256": GRID_SHA256}
