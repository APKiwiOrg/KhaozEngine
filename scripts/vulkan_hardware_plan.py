"""Systems, stages, test selections and admission rules of the C++ Vulkan run on a real NVIDIA driver."""

from dataclasses import dataclass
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
# Results that the verdict names by themselves, with the issue a failure belongs to while the commit still has it.
WATCHED = {"ShadowParity_FlagOnVsOff": "#2270"}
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
# Short, and a fault here moves every later picture. So a clock that runs out never reaches them.
MOTION_PASSES = "MotionTarget|FarFromOrigin"
# The passes that store, discard and reload depth run before the other ones.
DEPTH_PASSES = "Shadow|Skin|Cull|Lod|Crossfade|Cascade|Caster|Attachment|Msaa|Depth"


def runs(golden_filter):
    """Every run in the order it spends paid minutes. The golden selection is read from the checkout."""
    linux = ("linux",)
    return (
        Run("adapter", "report", 3, selection="FullyQualifiedName~GpuCapabilitiesDiagTests.LiveDeviceReportsName",
            validation="strict"),
        Run("rings", "render", 3, selection=f"({RINGS}|FullyQualifiedName~.Candidate)&FullyQualifiedName!~.Compute"
            f"&{none_of(*NOT_A_CPP_TEST)}&{ORDINARY}", validation="strict"),
        Run("rings", "contracts", 3, assembly=CANDIDATE, selection=CONTRACTS, validation="strict"),
        # The fixture that holds submits and waits is built for POSIX only.
        Run("rings", "fixture", 2, assembly=CANDIDATE, selection="Category=Native&VulkanFixture=Required",
            validation="1", loader="fixture", systems=linux),
        # The native renderer's own fault tests stay with the renderer.
        Run("rings", "render-fixture", 1, selection="VulkanFixture=Required&FullyQualifiedName!~.Native",
            validation="1", loader="fixture", systems=linux),
        Run("rings", "native", 3, kind="native"),
        Run("compute", "render", 4, selection=f"{COMPUTE}&{FACTS}&{ORDINARY}", validation="strict"),
        Run("passes", "watched", 1, selection=f"{any_of(*(f'.{name}' for name in WATCHED))}&{ORDINARY}", validation="sync"),
        # Alone in a process, so nothing else moves its count of bytes.
        Run("passes", "memory", 2, selection=f"{any_of(MEMORY)}&{ORDINARY}"),
        Run("passes", "memory-managed", 2, selection=f"{any_of(MEMORY)}&{ORDINARY}", provider="control"),
        Run("passes", "motion", 2, validation="sync", rest=MOTION_PASSES),
        Run("passes", "depth", 8, validation="sync", parts=2, rest=DEPTH_PASSES),
        Run("passes", "others", 9, validation="sync", parts=3, rest="."),
        # The managed backend draws the reference on this very GPU, so a driver difference cancels out.
        Run("goldens", "reference", 5, selection=f"{golden_filter}&{ORDINARY}", provider="control", golden="record", parts=2),
        Run("goldens", "compare", 5, selection=f"{golden_filter}&{ORDINARY}", golden="compare", parts=2),
        Run("window", "smoke", 4, kind="window", validation="sync"),
        # Last of the tests, so it is what gives way when the minutes run out.
        Run("temporal", "core", 15, selection=f"{TEMPORAL}&{none_of(MEMORY, *SWEEPS)}", parts=4),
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


def windows(system):
    """The windows of the C++ backend: both hosts, once for each Vulkan loader."""
    return tuple(f"cpp-{host}-{loader}" for loader in ROUTES[HARDWARE, system] for host in ("silk", "sdl"))


def stage_minutes(stage, golden_filter=""):
    return sum(run.minutes for run in runs(golden_filter) if run.stage == stage)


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
