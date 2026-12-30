#!/usr/bin/env python3
"""Shard plan and coverage guard for the GPU matrix's full suites (#1438).

Every leg shards its full suite on schedule and workflow_dispatch unless the run bakes or sets
renderTestFilter. Metal (`fullSuite: landing`) also runs in shards on merge_group, and its full suite as one
job on push. Pull requests run the golden subset on every leg but the weekly one, to leave macOS
capacity for the landing gate. A dispatch with PLAN_FOR plans the jobs of a pull request or a merge group.

THE SPLIT. Shard `rest` runs every test project in KhaozEngine.slnx except KhaozEngine.Render.Tests and the
named projects in PROJECT_SLICES, through a solution derived from the current one at run time, so a new test
project lands in it with no edit. Metal's `projects-1` runs MapEditor.Tests before every other test host
(#1897), then its other named projects, then the Render.Tests slice of the same name. A provider comparison's
candidate runs only the slice there. Vulkan's `projects-1` takes MapEditor.Tests, Game.Tests and
Movement.Tests. Only `rest` is primary and runs the once-per-leg steps. Single-job Metal runs MapEditor.Tests
first, then everything else. A dispatch with the native renderer adds one job for Metal and one per native
renderer part on each Vulkan leg. The required-results checker verifies the combined per-leg roster. Every
`render-N` shard runs one slice of KhaozEngine.Render.Tests, and the packed gate reads Metal's golden deltas
from those shards alone. In a merge group Metal has the plan `metal-landing`. It has no `rest`, and its `projects-1`
runs the ordinary tests that need a Mac, in the projects whose source has one (LANDING_FILTER). Each leg has its own slice table, because the rasterizers disagree about what is
expensive (below). Within a table the slices are an ORDERED FIRST-MATCH partition: a test belongs to the first
slice whose rules match it, and the last slice has no rules and takes everything the earlier ones did not.
Each slice's vstest filter is its own rules ANDed with the negation of every earlier slice's rules, so no test
can match two slices and no test can match none. A new Render.Tests class or method falls into the first slice
that names it, or into the last. The separately approved coverage cost method is excluded from every slice,
even without a Category filter.

THE BUILD. A sharded job restores and builds a derived solution containing only its test projects and lets
ProjectReference edges build their dependencies. Render shards build Render.Tests alone. Project shards build
their named test projects, and Render.Tests too when they have a slice. Rest builds its non-Render test
projects, plus Render.Tests on Linux Vulkan for shader-cache verification. Unsharded jobs still build the
original solution. scripts/gpu-shard-build.sh keeps Configuration=Release on references absent from the
derived solution, instead of MSBuild's Debug fallback, and rejects Debug output on the fresh CI checkout. The
test solutions and exactly-once guards are independent of this build selection.

THE GUARD. `check-render` reads every Render.Tests method listed on the shard's own build output, parses the
filter text each of the backend's slices hands to vstest, and evaluates it with the operators vstest applies
(case-insensitive equality and containment on FullyQualifiedName). It fails when any method matches no slice
or more than one, except the coverage cost method, which must match none. `report` reads the shard's TRX files, one per test assembly the shard ran, which name their
assembly and count every result whatever the console verbosity or parallelism. `summarize` then reads one
report per shard and fails the backend when a shard is missing, a shard's suite did not succeed, a test
assembly ran on two shards or twice on one, Render.Tests ran outside its slices, or a test project of the
plan ran nowhere. `check-landing` refuses shipped macOS code that no test of a landing covers.

THE BALANCE comes from the per-test durations in the TRX files of dispatch runs 39039926687 and
39072468288, with the Windows project split also reading assembly durations from 39074411898.
A job's runner factor is the geometric mean of its repeated methods' duration ratios to their
across-run geometric means. Divide durations by that factor, then take each method's geometric mean over
the runs. Hosted speed varies uniformly across a job, so balancing raw times would move work toward the
last run's fast hosts. Those measurement runs spent about 4 minutes per job on setup and the original
full-solution build.
The shapes differ by backend:
  * vulkan-native runs serialised, so a slice costs the sum of its tests, about 123.7 minutes for
    Render.Tests. TemporalFollowPhaseGpuTests' orthographic Native and Quality
    sweep took 12.5 minutes in 39039926687, so Native and Quality now run separately. Their initial estimates
    use the 8 Native and 36 Quality rendered phases, whose individual walks cost about the same. Twelve
    slices replaced nine to leave room for hosted speed variation, at 10.2 to 10.5 normalized minutes each.
    The cascade-cull method is now bounded, so its dedicated render-2 slice is removed and it joins
    the S-prefix slice. The remaining eleven slice names stay unchanged. The non-Render assemblies
    totalled 15.25 and 14.99 minutes and the rest jobs reached 20m03s and 20m00s. Its three named projects move 8.55 and 8.03 minutes to projects-1,
    leaving 6.70 and 6.96 on rest plus its once-per-leg steps. The default history mode's rows (#1840) took
    render-12 to 52 and render-6 to 48 test-minutes in run 46163068231, so the moving shade classes, the Native
    orthographic sweep and perspective follow move to render-5, the fully lit visibility class to render-8,
    follow stop to render-9 and the phase stop sweep to render-11. By that run's durations every slice then sums
    25 to 31 minutes, the longest being the unchanged render-1, render-3, render-4 and render-7.
  * metal-native runs on a real (paravirtual) GPU at about a third of the cost. Its runner has 3 cores, so
    xUnit runs three classes at once, starting each as a worker frees in its collection order, and runs every
    class in a named collection (each disables parallelization) one at a time after them. A solution runs three
    test hosts at once in the order of their paths, and they share the cores. The basis is the merge groups
    52645638432, 52654213453 and 52672753526. A replay of these rules in the measured class order gives the suite
    time of each of their twelve jobs within 0.1 minutes. Render.Tests sums 98 to 108 minutes, about 29 of them the
    serial chain of TemporalFollowPhaseGpuTests, which is split 7, 11.5 and 11 minutes over projects-1, render-1
    and render-2. Game.Tests stays on rest, where the other hosts use the cores its own long chain leaves idle.
    A job adds 1.4 to 5.7 minutes of setup and build, and render-2 another 2.5 for the window contracts. With
    2.2 minutes assumed for the larger build of projects-1, the longest job of the three landings is estimated at
    25, 25 and 29 minutes at the median over random class orders and at 27, 25 and 31 at the 90th percentile.
  * metal-landing uses the same replay on seven merge groups with two different splits, 52645638432, 52654213453,
    52672753526, 52709983437, 52752826603, 52763819474 and 52795305417, which is what tells a slow machine from a
    slow slice. The replay met the suite time of their 17 render jobs with a median error of 7 percent and at most 23.
    The slices take 738, 975 and 804 seconds at the median landing. projects-1 adds about 100 seconds of ordinary
    tests and a larger build, render-2 the window contracts of about 155 seconds. With 90 seconds of setup the longest
    job of the seven is estimated at 17 to 20 minutes with the shared build and at 20 to 23 when the Mac compiles.
  * windows-vulkan-native runs serialised without validation. The table balances the geometric mean of the strict
    times of run 51286986030 and the unvalidated ones of run 51462038270, about 875 minutes for Render.Tests.
    Two TemporalFollowPhaseGpuTests sweeps of 102 and 113 minutes have a slice each. Each has one method per history
    detail, which stay together here. The other seven slices take 86 to 98 minutes. Hosted runners differ, the
    follow lines sweep took 43 minutes in one run and 60 in the other, so a slice can pass two hours. The
    non-Render projects take 39 minutes together and stay on rest.
  * managed-vulkan-native runs the same tests the same way as vulkan-native and uses that table. The times
    above were measured while the managed 3D renderer was the default, so they are its own.
  * vulkan-headless-windows runs both providers of a shard one after the other under strict validation. Its table
    uses the times of runs 51286986030, 50893124345, 50680516594 and 51495694469, each divided by the speed of its
    host as above, which lay between 0.62 and 1.52. Render.Tests takes about 1690 minutes for both providers. The
    three longest sweeps have one method per history detail, so the longest method takes 120 minutes and a slice
    128 to 133. With the Linux table the longest slice took 206.
Every run uploads each shard's TRX files as `shard-trx-<backend>-<shard>`, which carry the per-test durations
to re-balance from. Re-balance by moving rules between slices. Coverage cannot drift whatever the rules say.
"""
import json
import os
import re
import runpy
import subprocess
import sys
import xml.etree.ElementTree as ET
from pathlib import Path, PurePosixPath

RENDER_ASSEMBLY = "KhaozEngine.Render.Tests"
GPU = "KhaozEngine.Tests.Gpu."
PHASE = GPU + "TemporalFollowPhaseGpuTests."

ORTHO_N = PHASE + "The_orthographic_follow_holds_its_bounds_from_every_start_phase_at_Native"
PERSPECTIVE_NQ = PHASE + "The_perspective_follow_holds_its_bounds_from_every_start_phase_at_Native_and_Quality"
LINES = PHASE + "The_follow_lines_hold_their_share_from_every_start_phase"
STOP = PHASE + "The_follow_stop_holds_its_bounds_from_every_start_phase"
# The three longest sweeps have one method per history detail, as rules for the headless Windows table.
ORTHO_Q_FINE = ("=", PHASE + "The_fine_orthographic_follow_holds_its_bounds_from_every_start_phase_at_Quality")
ORTHO_Q_DISPLAY = ("=", PHASE + "The_display_orthographic_follow_holds_its_bounds_from_every_start_phase_at_Quality")
ORTHO_PU_FINE = ("=", PHASE + "The_fine_orthographic_follow_holds_its_bounds_from_every_start_phase_at_Performance_and_Ultra")
ORTHO_PU_DISPLAY = ("=", PHASE + "The_display_orthographic_follow_holds_its_bounds_from_every_start_phase_at_Performance_and_Ultra")
PERSPECTIVE_PU_FINE = ("=", PHASE + "The_fine_perspective_follow_holds_its_bounds_from_every_start_phase_at_Performance_and_Ultra")
PERSPECTIVE_PU_DISPLAY = ("=", PHASE + "The_display_perspective_follow_holds_its_bounds_from_every_start_phase_at_Performance_and_Ultra")
ORTHO_Q = [ORTHO_Q_FINE, ORTHO_Q_DISPLAY]
ORTHO_PU = [ORTHO_PU_FINE, ORTHO_PU_DISPLAY]
PERSPECTIVE_PU = [PERSPECTIVE_PU_FINE, PERSPECTIVE_PU_DISPLAY]

# Retained arithmetic, poison and precise-policy facts remain ordinary correctness units.
# The body-size cost fact is Diagnostic and is excluded by the default suite's category filter.
COVERAGE_CORRECTNESS_CLASSES = (
    "CoverageRecessionComputeGpuTests", "CoverageRecessionPublicationGpuTests",
    "CoverageCarryFailureGpuTests", "CoverageComputeArithmeticGpuTests", "ComputePreciseMathGpuTests",
)
COVERAGE_COST_METHOD = (GPU + "CoverageRecessionCostGpuTests."
                        "Real_body_size_carry_and_scene_overhead_for_1_and_32_actors")


def gpu(*prefixes):
    """Containment rules on Gpu class-name prefixes, for example gpu("TemporalA", "TemporalC")."""
    return [("~", GPU + prefix) for prefix in prefixes]


# (operator, value). "=" is vstest's FullyQualifiedName equality and pins one method, theory rows
# included. "~" is containment. A class rule ends in "." so it cannot reach a longer class name, and a
# prefix rule such as gpu("S") takes every Gpu class whose name starts with that letter that no earlier
# rule took.
# R8a Tasks 8, 12 and 13. Every required native fact, including theory rows and the GPU
# allocation fact, stays beside the prepared upload producer on exactly one slice per backend.
NATIVE_RESOURCE_UPLOAD = [("~", "KhaozEngine.Tests.MapDoc.NativeResourceUploadGpuTests."),
                          ("~", "KhaozEngine.Tests.MapDoc.NativeMapReadinessTests."),
                          ("~", "KhaozEngine.Tests.MapDoc.NativeMapGoldenGpuTests."),
                          ("~", "KhaozEngine.Tests.MapDoc.NativeMapSnapshotGpuTests."),
                          ("=", "KhaozEngine.Tests.MapDoc.NativeMapAllocationTests.WarmGpuQueueUpdateDraw_AllocateZero")]

LINUX_VULKAN = "vulkan-native"
WINDOWS_VULKAN = "windows-vulkan-native"
# The managed 3D renderer's weekly full suite. It runs what the Linux leg runs, so it shares that leg's tables.
MANAGED_VULKAN = "managed-vulkan-native"
# Not a leg of the matrix. The headless Windows route runs both providers per shard, so it has a plan of its own.
HEADLESS_WINDOWS = "vulkan-headless-windows"
# Not a leg of the matrix either. A merge group plans the Metal leg with it, every other run with the leg's own tables.
METAL_LANDING = "metal-landing"

# The native renderer suite on Vulkan is too long for one Windows job, so both systems run it in these parts, an
# ordered first-match partition like the render slices. The names are the ones the local lane scripts use.
NATIVE_RENDERER_PARTS = [
    ("vulkan-1", gpu("NativeRendererSkinTests", "NativeRendererSkinMotionTests", "NativeRendererDissolve", "NativeRendererWave5")),
    ("vulkan-2", gpu("NativeRendererSkinned", "NativeSkinned", "NativeRendererSettings", "NativeRendererCombinedScene",
                     "NativeRendererDecal")),
    ("vulkan-3", gpu("NativeRendererWater", "NativeWaterVolumeImageTests", "NativeRendererBoundedWater",
                     "NativeRendererTemporalFinish")),
    ("vulkan-4", gpu("NativeRendererOcean", "NativeRendererGround", "NativeRendererParticle")),
    ("vulkan-5", gpu("NativeRendererResolve", "NativeRendererAtmosphere", "NativeRendererAmbientOcclusion",
                     "NativeRendererMotion", "NativeRendererVertexEffects", "NativeRendererWave6")),
    ("vulkan-6", gpu("NativeRendererInterior", "NativeRendererHighlight", "NativeRendererProp", "NativeRendererDrawCount")),
    ("vulkan-8", gpu("NativeRendererFoliage", "Foliage", "NativeRendererMapUpload", "NativeRendererUpload")),
    ("vulkan-7", []),
]

# Both tables are keyed by leg, because the Vulkan legs share a backend and need different plans.
RENDER_SLICES = {
    "metal-native": [
        ("projects-1", [("=", PERSPECTIVE_NQ), ("=", ORTHO_N)] + gpu("TemporalMotion", "TemporalMoving")),
        ("render-1", [*ORTHO_Q, *PERSPECTIVE_PU, ("=", STOP)]
         + gpu("TemporalFollowCameraGpuTests.", "TemporalFollowLinesGpuTests.", "TemporalFollowStopGpuTests.",
               "TemporalLongHoldFollowGpuTests.", "TemporalC", "TemporalD", "TemporalE", "TemporalG", "TemporalM",
               "TemporalP", "TemporalR", "TemporalS", "TemporalV")
         + NATIVE_RESOURCE_UPLOAD),
        ("render-2", []),
    ],
    METAL_LANDING: [
        ("projects-1", [ORTHO_Q_DISPLAY, ("=", LINES), ("=", STOP), ("=", ORTHO_N)]
         + gpu("TemporalFollowCameraGpuTests.", "TemporalG", "TemporalR", "TemporalS", "TemporalV")),
        ("render-1", [ORTHO_Q_FINE, ORTHO_PU_FINE, PERSPECTIVE_PU_FINE, ("=", PERSPECTIVE_NQ)]
         + gpu("TemporalFollowStopGpuTests.", "TemporalC", "TemporalDetail", "TemporalL", "TemporalMo", "TemporalP")),
        ("render-2", []),
    ],
    "vulkan-native": [
        ("render-1", ORTHO_Q + gpu("I")),
        ("render-3", PERSPECTIVE_PU + gpu("B")),
        ("render-4", ORTHO_PU + gpu("G", "D")),
        ("render-5", [("=", ORTHO_N)] + gpu("TemporalLongHoldFollowGpuTests.", "R", "TemporalC", "C",
                                            "TemporalMovingShade", "TemporalPerspectiveFollowGpuTests.")),
        ("render-6", [("=", LINES)] + gpu("A", "TemporalM")),
        ("render-7", [("=", PERSPECTIVE_NQ)] + gpu("TemporalFastEdge", "TemporalFollowedHistory", "P",
                                                   "TemporalE", "TemporalU")),
        ("render-8", gpu("TemporalS", "TemporalR", "M", "TemporalH", "TemporalVisibilityFullyLitGpuTests.")),
        ("render-9", gpu("TemporalFollowStopGpuTests.", "S", "Tab", "Target", "Telegraph", "Terrain", "Text",
                         "Tile", "Tool", "H", "L", "N")),
        ("render-10", gpu("TemporalFollowCameraGpuTests.", "TemporalP", "O", "W", "V")),
        ("render-11", [("=", STOP)] + gpu("TemporalG", "TemporalFollowLinesGpuTests.", "F", "TemporalN", "TemporalO")
         + NATIVE_RESOURCE_UPLOAD),
        ("render-12", []),
    ],
    "windows-vulkan-native": [
        ("render-1", ORTHO_Q),
        ("render-2", PERSPECTIVE_PU),
        ("render-3", ORTHO_PU + gpu("A", "B", "G", "I")),
        ("render-4", [("=", PERSPECTIVE_NQ)] + gpu("TemporalFollowCameraGpuTests.")),
        ("render-5", [("=", LINES), ("=", STOP)] + gpu("TemporalFollowStopGpuTests.")),
        ("render-6", [("=", ORTHO_N)] + gpu("D", "TemporalMovingShade", "TemporalPerspectiveFollowGpuTests.")),
        ("render-7", gpu("S", "TemporalC", "TemporalE", "TemporalF", "TemporalG", "TemporalN", "TemporalR")),
        ("render-8", gpu("TemporalA", "TemporalM", "TemporalS", "TemporalV", "W")),
        ("render-9", []),
    ],
    # Both providers of a shard run here one after the other under strict validation.
    HEADLESS_WINDOWS: [
        ("render-1", [ORTHO_Q_FINE] + gpu("F", "C")),
        ("render-2", [ORTHO_Q_DISPLAY] + gpu("D")),
        ("render-3", [PERSPECTIVE_PU_FINE] + gpu("TemporalG", "B", "V")),
        ("render-4", [PERSPECTIVE_PU_DISPLAY, ORTHO_PU_DISPLAY]),
        ("render-5", [ORTHO_PU_FINE] + gpu("TemporalMovingShade")),
        ("render-6", [("=", PERSPECTIVE_NQ)] + gpu("M")),
        ("render-7", [("=", LINES)] + gpu("P")),
        ("render-8", gpu("TemporalFollowCameraGpuTests.", "W", "U")),
        ("render-9", [("=", STOP)] + gpu("TemporalFollowStopGpuTests.", "TemporalFollowLinesGpuTests.")
         + NATIVE_RESOURCE_UPLOAD),
        ("render-10", gpu("TemporalPerspectiveFollowGpuTests.", "TemporalD", "S", "I")),
        ("render-11", [("=", ORTHO_N)] + gpu("TemporalM", "TemporalR", "G")),
        ("render-12", gpu("TemporalS", "TemporalV", "TemporalC", "TemporalN", "TemporalE", "TemporalT")),
        ("render-13", []),
    ],
}

REST = "rest"
RENDER_PROJECT = f"{RENDER_ASSEMBLY}/{RENDER_ASSEMBLY}.csproj"
# Only these named projects leave rest. Future test projects default to rest on every backend.
PROJECT_SLICES = {
    "metal-native": [
        ("projects-1", tuple(f"{name}/{name}.csproj" for name in (
            "KhaozEngine.MapEditor.Tests", "KhaozEngine.MapDoc.Physics.Tests", "KhaozEngine.Movement.Tests",
            "KhaozEngine.WorldData.Tests"))),
    ],
    "vulkan-native": [
        ("projects-1", tuple(f"{name}/{name}.csproj" for name in (
            "KhaozEngine.MapEditor.Tests", "KhaozEngine.Game.Tests", "KhaozEngine.Movement.Tests"))),
    ],
}
# The first native map capture of this project misses its deadline beside another test host (#1897).
RUNS_ALONE = dict.fromkeys(("metal-native", METAL_LANDING), "KhaozEngine.MapEditor.Tests/KhaozEngine.MapEditor.Tests.csproj")
# The projects of this part come from the sources, see landing_projects.
PROJECT_SLICES[METAL_LANDING] = [("projects-1", ())]
PROJECT_SLICES[HEADLESS_WINDOWS] = PROJECT_SLICES[LINUX_VULKAN]
RENDER_SLICES[MANAGED_VULKAN] = RENDER_SLICES[LINUX_VULKAN]
PROJECT_SLICES[MANAGED_VULKAN] = PROJECT_SLICES[LINUX_VULKAN]
HEADLESS_LEGS = {"linux-arm64": LINUX_VULKAN, "win-x64": HEADLESS_WINDOWS}
NEGATE = {"=": "!=", "~": "!~"}


def fail(message):
    # The workflows redirect stdout to their outputs.
    print(f"::error title=GPU full-suite shards::{message}", file=sys.stderr)
    sys.exit(1)


def render_slices(leg):
    if leg not in RENDER_SLICES:
        fail(f"'{leg}' has no shard plan. Known legs: {', '.join(RENDER_SLICES)}")
    return RENDER_SLICES[leg]


def project_shards(backend):
    rest = [] if backend == METAL_LANDING else [REST]
    return rest + [name for name, _ in PROJECT_SLICES.get(backend, [])]


def shards(backend):
    """Every shard once. One that runs projects can run a Render.Tests slice of the same name after them."""
    return list(dict.fromkeys(project_shards(backend) + [name for name, _ in render_slices(backend)]))


def project_shard(backend, path, landing=()):
    """The shard that runs a project. A landing gives its set and runs no other project."""
    if backend == METAL_LANDING:
        return project_shards(backend)[0] if path in landing else None
    return next((name for name, projects in PROJECT_SLICES.get(backend, []) if path in projects), REST)


# An ordinary test runs on the Mac of a landing for one of two reasons, and its source names the reason. It draws, or its
# class or assembly has the trait MacLanding with the shipped project whose code or results differ on macOS.
LANDING_FILTER = "(GpuDevice=Required|MacLanding~KhaozEngine.)"
GPU_TEST = ("GpuFact", "GpuTheory"), re.compile(
    r"^[ \t]*\[(?:[^\[\]\n]*,[ \t]*)?(?:\w+\.)*\w*Gpu(?:Fact|Theory)\b", re.M)
MAC_TEST = ("MacLanding",), re.compile(r'^[ \t]*\[(?:assembly: Assembly)?Trait\("MacLanding", "([\w.]+)"\)\]', re.M)
# Code that only macOS runs: a question for the system, or a library or a folder that only macOS has.
MAC_WORDS = ("OperatingSystem.IsMacOS", "OSPlatform.OSX", 'SupportedOSPlatform("macos', '.dylib"', '"/System/Library')
MAC_CODE = re.compile("^(?![ \\t]*//).*(?:" + "|".join(map(re.escape, MAC_WORDS)) + ")", re.M)
# A landing runs Render.Tests whole. It covers the macOS code of these projects.
RENDER_COVERS = ("KhaozEngine.Gpu", "KhaozEngine.Gpu.Metal", "KhaozEngine.Gpu.Vulkan", "KhaozEngine.Render2D",
                 "KhaozEngine.Render3D")


def sources_naming(base, *words):
    """The tracked C# files that hold one of the words, as their path and text. The index finds them, so few are opened."""
    def names(*command):
        found = subprocess.run(["git", "-C", str(base), *command, "--", "*.cs"], stdout=subprocess.PIPE)
        if found.returncode > 1 or found.returncode and command[0] != "grep":
            fail(f"git {command[0]} cannot list the sources of {base}")
        return {name for name in found.stdout.decode("utf-8").split("\0") if name}
    # git grep gives 1 when nothing matches.
    found = names("grep", "--cached", "-lzF", *(option for word in words for option in ("-e", word)))
    for name in sorted(found | names("ls-files", "-mz")):
        path = Path(base, name)
        if path.is_file():
            yield name, path.read_text(encoding="utf-8-sig")


def folder_of(source, folders):
    """The project folder that holds a source, or None."""
    return next((str(parent) for parent in PurePosixPath(source).parents if str(parent) in folders), None)


def projects_holding(solution, *rules):
    """The test projects with a source that one of the rules finds, given as (its words, its expression)."""
    solution = Path(solution).resolve()
    folders = {str(PurePosixPath(path).parent): path for path in solution_test_projects(solution).values()}
    words = [word for some, _ in rules for word in some]
    return {folders[folder] for name, text in sources_naming(solution.parent, *words)
            if (folder := folder_of(name, folders)) and any(rule.search(text) for _, rule in rules)}


def gpu_test_projects(solution):
    """The test projects with a test that draws, Render.Tests included."""
    return projects_holding(solution, GPU_TEST)


def landing_projects(solution):
    """The projects beside Render.Tests that have a test for the Mac of a landing."""
    return projects_holding(solution, GPU_TEST, MAC_TEST) - {RENDER_PROJECT}


def cmd_solution(args):
    """Derive the solution of a project shard, or of the whole suite for an empty shard name."""
    backend, shard, source, destination, *options = args
    if shard and shard not in project_shards(backend):
        fail(f"'{shard}' is not a {backend} project shard")
    landing = landing_projects(source) if backend == METAL_LANDING else ()
    alone = RUNS_ALONE.get(backend)
    holds_alone = alone is not None and shard in ("", project_shard(backend, alone, landing))
    if options not in ([["--alone"], ["--others"]] if holds_alone else [[]]):
        fail(f"solution for {backend} '{shard}' takes {'--alone or --others' if holds_alone else 'no option'}")
    solution = ET.parse(source)
    source_dir, destination_dir = Path(source).resolve().parent, Path(destination).resolve().parent
    paths = [p.attrib["Path"] for p in solution.iter("Project")]
    if paths.count(RENDER_PROJECT) != 1:
        fail("expected exactly one Render.Tests project")
    for name, projects in PROJECT_SLICES.get(backend, []):
        for path in projects:
            if paths.count(path) != 1:
                fail(f"{backend} {name} expects exactly one {path} project in {source}")
    for parent in solution.iter():
        for project in list(parent):
            if project.tag != "Project":
                continue
            path = project.attrib["Path"]
            keep = not shard or path != RENDER_PROJECT and project_shard(backend, path, landing) == shard
            if not keep or holds_alone and (path == alone) != (options == ["--alone"]):
                parent.remove(project)
            else:
                project.set("Path", os.path.relpath(source_dir / path, destination_dir).replace(os.sep, "/"))
    solution.write(destination, encoding="unicode")


def cmd_build_solution(args):
    """Build test roots for one shard, plus the Linux Vulkan leg's Render.Tests instrumentation."""
    backend, shard, source, destination = args
    if shard not in shards(backend):
        fail(f"'{shard}' is not a {backend} shard")
    tests = set(solution_test_projects(source).values())
    if RENDER_PROJECT not in tests:
        fail("expected a Render.Tests test project")
    landing = landing_projects(source) if backend == METAL_LANDING else ()
    selected = {path for path in tests if path != RENDER_PROJECT and project_shard(backend, path, landing) == shard}
    if shard in [name for name, _ in render_slices(backend)] or shard == REST and backend == LINUX_VULKAN:
        selected.add(RENDER_PROJECT)
    solution = ET.parse(source)
    source_dir, destination_dir = Path(source).resolve().parent, Path(destination).resolve().parent
    for parent in solution.iter():
        for project in list(parent):
            if project.tag != "Project":
                continue
            path = project.attrib["Path"]
            if path not in selected:
                parent.remove(project)
            else:
                project.set("Path", os.path.relpath(source_dir / path, destination_dir).replace(os.sep, "/"))
    solution.write(destination, encoding="unicode")


def slice_index(backend, name):
    slices = render_slices(backend)
    for index, (slice_name, _) in enumerate(slices):
        if slice_name == name:
            return index
    fail(f"'{name}' is not a {backend} Render.Tests slice. Known slices: {', '.join(n for n, _ in slices)}")


def rule_text(op, value):
    return f"FullyQualifiedName{op}{value}"


def partition_terms(slices, index):
    """The filter terms of one entry of an ordered first-match partition."""
    rules = slices[index][1]
    own = ["(" + "|".join(rule_text(op, value) for op, value in rules) + ")"] if rules else []
    return own + [rule_text(NEGATE[op], value) for _, earlier in slices[:index] for op, value in earlier]


def slice_filter(backend, name):
    slices = render_slices(backend)
    index = slice_index(backend, name)
    rules = slices[index][1]
    if index < len(slices) - 1 and not rules:
        fail(f"{backend} slice {name} has no rules and is not the last slice, so it would match nothing")
    if index == len(slices) - 1 and rules:
        fail(f"{backend} slice {name} is the last slice and has rules, so a test no slice names would run nowhere")
    parts = partition_terms(slices, index)
    # This separately approved unit never belongs to a default partition, even without Category filtering.
    parts.append(rule_text("!=", COVERAGE_COST_METHOD))
    return "&".join(parts)


def test_shard(leg, assembly, method):
    """The shard of this leg that runs one test method."""
    if assembly != RENDER_ASSEMBLY:
        return project_shard(leg, f"{assembly}/{assembly}.csproj")
    return next(name for name, _ in render_slices(leg) if parse_filter(slice_filter(leg, name))(method))


def rule_matches(op, value, name):
    # vstest compares FullyQualifiedName with OrdinalIgnoreCase for both operators.
    if op == "=":
        return name.casefold() == value.casefold()
    return value.casefold() in name.casefold()


CONDITION = re.compile(r"FullyQualifiedName(!=|!~|=|~)([^&|()]+)")


def parse_filter(text):
    """Parse the filter subset slice_filter emits into a predicate over a FullyQualifiedName.

    The guard evaluates the TEXT handed to vstest rather than the rule table, so a generator bug that
    wrote a wrong filter fails the guard instead of passing it. vstest binds & tighter than |.
    """
    tokens = re.findall(r"\(|\)|&|\||FullyQualifiedName(?:!=|!~|=|~)[^&|()]+", text)
    if "".join(tokens) != text:
        fail(f"filter has text outside the supported subset: {text}")
    position = 0

    def peek():
        return tokens[position] if position < len(tokens) else None

    def take():
        nonlocal position
        position += 1
        return tokens[position - 1]

    def term():
        token = take()
        if token == "(":
            inner = either()
            if take() != ")":
                fail(f"unbalanced parentheses in {text}")
            return inner
        op, value = CONDITION.fullmatch(token).groups()
        positive = op.lstrip("!")
        if op.startswith("!"):
            return lambda name: not rule_matches(positive, value, name)
        return lambda name: rule_matches(positive, value, name)

    def both():
        parts = [term()]
        while peek() == "&":
            take()
            parts.append(term())
        return lambda name: all(part(name) for part in parts)

    def either():
        parts = [both()]
        while peek() == "|":
            take()
            parts.append(both())
        return lambda name: any(part(name) for part in parts)

    predicate = either()
    if position != len(tokens):
        fail(f"trailing tokens in {text}")
    return predicate


SCHEDULED_EVENTS = ("schedule", "workflow_dispatch")
SHARD_EVENTS = (*SCHEDULED_EVENTS, "merge_group")
FULL_FILTER = "Category!=LiveSocket&Category!=Diagnostic"
GOLDEN_FILTER = "(FullyQualifiedName~Golden|FullyQualifiedName~FoliageGpuTests|FullyQualifiedName=KhaozEngine.Tests.Gpu.BloomGpuTests.Bloom_reads_the_current_frame_before_mip_filtered_downscale)&Category!=Diagnostic"


def runs_on(leg, event):
    """Whether this leg runs at all on this trigger. A `weekly` leg waits for the schedule or a dispatch."""
    return leg["fullSuite"] != "weekly" or event in SCHEDULED_EVENTS


def full_suite_trigger(leg, event):
    """Whether this leg defaults to the full test filter on this trigger."""
    if leg["fullSuite"] == "landing":
        return event in (*SHARD_EVENTS, "push")
    return leg["fullSuite"] in ("scheduled", "weekly") and event in SCHEDULED_EVENTS


def implementation(variable, event):
    """The provider a dispatch picks. Every other run takes `stock`, the one Register() seats."""
    selection = os.environ.get(variable, "stock") if event == "workflow_dispatch" else "stock"
    if selection not in ("stock", "control", "candidate", "both"):
        fail(f"unsupported {variable}: {selection}")
    return selection


def planned_event():
    """The trigger whose jobs this run plans. A dispatch can plan those of a pull request or a merge group."""
    event = os.environ.get("EVENT", "")
    plan_for = os.environ.get("PLAN_FOR") or event
    if plan_for == event:
        return event
    if event != "workflow_dispatch" or plan_for not in ("pull_request", "merge_group"):
        fail(f"a {event} run cannot plan the jobs of {plan_for}")
    defaults = {"BAKE": "false", "RENDERER": "ordinary", "RENDER_FILTER": "", "VULKAN_IMPLEMENTATION": "stock",
                "METAL_IMPLEMENTATION": "stock"}
    changed = [name for name, value in defaults.items() if os.environ.get(name, value) != value]
    if changed:
        fail(f"the jobs of {plan_for} have no {', '.join(changed)}")
    return plan_for


def brings_library(entry):
    """Whether an entry runs the candidate library its own setup fetches, rather than the verified host stage."""
    if entry.get("nativeRenderer"):
        return entry["vulkanEvidence"] or entry["metalEvidence"]
    return entry["metalEvidence"] and entry["provider"] == "candidate"


def cmd_expand(_args):
    """Turn the selected legs (JSON array on stdin) into matrix entries, one per shard where sharded."""
    legs = json.load(sys.stdin)
    event = planned_event()
    bake = os.environ.get("BAKE", "") == "true"
    # The ordinary suite draws with the engine default, so the schedule adds the paired rows and the native roster.
    renderer = (os.environ.get("RENDERER", "ordinary") if event == "workflow_dispatch"
                else "both" if event == "schedule" else "ordinary")
    if renderer not in ("ordinary", "native", "both"):
        fail(f"unsupported renderer: {renderer}")
    if bake and renderer != "ordinary":
        fail("A golden bake takes the ordinary suite, which it draws with the managed renderer")
    render_filter = os.environ.get("RENDER_FILTER", "")
    selection = implementation("VULKAN_IMPLEMENTATION", event)
    metal_selection = implementation("METAL_IMPLEMENTATION", event)
    # The goldens are the references of the provider a game gets.
    if bake and {selection, metal_selection} != {"stock"}:
        fail("Golden bakes come from the stock provider")
    entries, summaries, sync = [], [], []
    native_renderers, native_sharded = [], []
    rids = []
    for leg in legs:
        leg = dict(leg, leg=leg.get("leg", leg["backend"]))
        # Goldens come from the Linux leg, so a bake leaves out the legs that only verify them.
        if not runs_on(leg, event) or bake and leg["leg"] in (WINDOWS_VULKAN, MANAGED_VULKAN):
            continue
        vulkan = leg["leg"] == LINUX_VULKAN
        windows_vulkan = leg["leg"] == WINDOWS_VULKAN
        # The Linux and Metal native renderer entries bring their own library, the Windows ones load the host stage.
        if (renderer != "native" or windows_vulkan) and leg.get("rid") and leg["rid"] not in rids:
            rids.append(leg["rid"])
        metal = leg["backend"] == "metal-native" and leg.get("runner") == "macos-26"
        # A leg that pins the 3D renderer shares its backend with another leg, so its jobs carry the pin's name.
        pinned = f"-{leg['renderer']}-renderer" if leg.get("renderer") else ""
        # It runs the stock provider, so a dispatch that compares providers has nothing to compare there.
        if pinned and {selection, metal_selection} != {"stock"}:
            continue
        full = full_suite_trigger(leg, event)
        plan = METAL_LANDING if leg["leg"] == "metal-native" and event == "merge_group" else leg["leg"]
        leg = dict(leg, full=full, testFilter=render_filter or (FULL_FILTER if full else GOLDEN_FILTER), plan=plan,
                   projectFilter=LANDING_FILTER if plan == METAL_LANDING else "")
        if renderer != "ordinary" and (vulkan or windows_vulkan or metal):
            entry = dict(leg, provider="stock" if windows_vulkan else "candidate", vulkanEvidence=vulkan,
                         metalEvidence=metal, providerSuffix="-native-renderer", nativeRenderer=True,
                         primary="", nativeContracts=False)
            if not metal:
                # The roster asserts an armed layer on every C++ Vulkan device, whatever the leg's managed tier is.
                entry["vulkanValidation"] = "strict"
            parts = [""] if metal else [name for name, _ in NATIVE_RENDERER_PARTS]
            native_renderers.extend(dict(entry, shard=part) for part in parts)
            if not metal:
                native_sharded.append({key: leg[key] for key in ("leg", "os", "backend")})
        if renderer == "native":
            continue
        mode = selection if vulkan or windows_vulkan else metal_selection if metal else "stock" if pinned else ""
        # A full comparison pairs the providers on Linux. Windows runs its ten long shards once, on the candidate.
        if windows_vulkan and mode == "both" and os.environ.get("WANT") != WINDOWS_VULKAN:
            mode = "candidate"
        providers = ["control", "candidate"] if mode == "both" else [mode]
        window_contracts = metal and full and not bake and not render_filter
        for provider in providers:
            # The Windows leg keeps its receipt on the stock provider, because it proves the pinned driver.
            evidence = windows_vulkan and full or vulkan and provider != "stock"
            metal_evidence = metal and provider != "stock"
            metal_candidate = metal_evidence and provider == "candidate"
            named = provider in ("control", "candidate") and not (windows_vulkan and mode == "candidate")
            row = dict(leg, provider=provider, vulkanEvidence=evidence, metalEvidence=metal_evidence,
                       providerSuffix=f"-{provider}" if named else pinned)
            if vulkan and event in SCHEDULED_EVENTS and not bake:
                sync.append(row)
            sharded = (leg["leg"] in RENDER_SLICES and full
                       and event in SHARD_EVENTS and not bake and not render_filter)
            if not sharded:
                entries.append(window_contract_filter(dict(row, shard="", primary="1", nativeContracts=False,
                                                           metalWindowContracts=window_contracts)))
                continue
            summaries.append({key: row[key] for key in ("leg", "plan", "os", "backend", "providerSuffix")} |
                             {"metalCandidate": metal_candidate})
            for shard in shards(plan):
                entries.append(window_contract_filter(dict(
                    row, shard=shard, primary="1" if shard == shards(plan)[0] else "",
                    metalOutput=("render" if shard.startswith("render-") else shard) if metal and provider == "stock" else "",
                    nativeContracts=vulkan and provider == "candidate" and shard == REST,
                    metalWindowContracts=window_contracts and shard == "render-2")))
    if renderer != "ordinary" and not native_renderers:
        fail("Select a Vulkan or Metal leg to run native renderer tests")
    entries.extend(native_renderers)
    if not entries:
        fail(f"no selected leg runs on {'a golden bake' if bake else event}")
    systems = set()
    for entry in entries:
        entry["osPrimary"] = "1" if entry["primary"] and entry["os"] not in systems else ""
        if entry["primary"]:
            systems.add(entry["os"])
    print(f"matrix={json.dumps({'include': entries}, separators=(',', ':'))}")
    print(f"sharded={json.dumps(summaries, separators=(',', ':'))}")
    print(f"native-sharded={json.dumps(native_sharded, separators=(',', ':'))}")
    print(f"sync={json.dumps(sync, separators=(',', ':'))}")
    print(f"physics-rids={json.dumps(rids, separators=(',', ':'))}")
    # The C++ backends need the gpu domain, which only a verified Product CI library has. Paired Metal has its own.
    gpu_rids = [rid for rid in rids if any(
        entry.get("rid") == rid and not brings_library(entry)
        for entry in entries)]
    print(f"gpu-rids={json.dumps(gpu_rids, separators=(',', ':'))}")
    candidate = any(entry["provider"] == "candidate" and entry["leg"] == LINUX_VULKAN for entry in entries)
    print(f"candidate={'true' if candidate else 'false'}")
    metal_candidate = any(entry["provider"] == "candidate" and entry["metalEvidence"] for entry in entries)
    print(f"metal_candidate={'true' if metal_candidate else 'false'}")
    metal_window_contracts = any(entry.get("metalWindowContracts") for entry in entries)
    print(f"metal_window_contracts={'true' if metal_window_contracts else 'false'}")
    metal_test_output = any(entry.get("metalOutput") for entry in entries)
    print(f"metal_test_output={'true' if metal_test_output else 'false'}")
    print(f"metal_plan={METAL_LANDING if event == 'merge_group' else 'metal-native'}")
    for entry in entries:
        label = entry["leg"] + (f" / {entry['shard']}" if entry["shard"] else "")
        print(f"  job: {entry['os']} / {label}", file=sys.stderr)


def window_contract_filter(entry):
    # The window contract step runs MetalWindowQualification itself, so its shard's suite leaves it out.
    if entry["metalWindowContracts"]:
        entry["testFilter"] = f"({entry['testFilter']})&Category!=MetalWindowQualification"
    return entry


def cmd_filter(args):
    backend, shard = args
    print(slice_filter(backend, shard))


def listed_tests(path):
    """FullyQualifiedNames from `dotnet test --list-tests` output. Theory rows carry their arguments."""
    names, listing = set(), False
    for line in Path(path).read_text(encoding="utf-8", errors="replace").splitlines():
        if line.strip() == "The following Tests are available:":
            listing = True
            continue
        if listing and line.startswith("    ") and line.strip():
            names.add(line.strip().split("(", 1)[0])
    return sorted(names)


def cmd_check_render(args):
    backend, listing = args
    slices = render_slices(backend)
    names = listed_tests(listing)
    if not names:
        fail(f"no Render.Tests test was listed in {listing}, so the slice coverage cannot be checked")
    counts = [0] * len(slices)
    unassigned, doubled = [], []
    predicates = [parse_filter(slice_filter(backend, slice_name)) for slice_name, _ in slices]
    for name in names:
        hits = [index for index, predicate in enumerate(predicates) if predicate(name)]
        if name.casefold() == COVERAGE_COST_METHOD.casefold():
            if hits:
                fail("the separately approved coverage cost unit must not run in any default slice")
            print("Separately approved coverage cost unit excluded from every default slice")
            continue
        if not hits:
            unassigned.append(name)
        elif len(hits) > 1:
            doubled.append((name, [slices[i][0] for i in hits]))
        for index in hits:
            counts[index] += 1
    for (name, rules), count in zip(slices, counts):
        print(f"{backend} {name}: {count} listed test methods")
        for op, value in rules:
            if not any(rule_matches(op, value, test) for test in names):
                print(f"::warning title=GPU full-suite shards::rule {rule_text(op, value)} on {backend} {name} "
                      "matches no Render.Tests method. Coverage is unaffected, the tests it named now run in a "
                      "later slice. Update scripts/gpu-test-shards.py to restore the balance.")
    print(f"{len(names)} Render.Tests methods listed, {len(unassigned)} unassigned, {len(doubled)} assigned twice")
    for name in unassigned[:20]:
        print(f"  unassigned: {name}")
    for name, hit_slices in doubled[:20]:
        print(f"  assigned to {', '.join(hit_slices)}: {name}")
    for op, value in NATIVE_RESOURCE_UPLOAD:
        native = [name for name in names if rule_matches(op, value, name)]
        print(f"{backend} required native {value}: {len(native)} methods")
        if not native:
            fail(f"required native tests are missing from {listing}: {value}")
    if unassigned or doubled:
        fail(f"the {backend} Render.Tests slices do not partition the listed tests exactly once")


TRX = "{http://microsoft.com/schemas/VisualStudio/TeamTest/2010}"


def trx_totals(path):
    """(assembly, totals) from one TRX file, or None when it holds no test at all.

    One TRX is one test assembly's run. Its UnitTest definitions name the assembly through `storage`, the
    path of the test dll, which the Windows runner writes lower-cased, so the summary matches assembly names
    case-insensitively. Outcomes are counted per result: Passed, NotExecuted (an xUnit skip) and everything
    else as a failure, so an aborted or timed-out row can never read as a pass.
    """
    root = ET.parse(path).getroot()
    storages = {unit.get("storage", "") for unit in root.iter(TRX + "UnitTest")}
    if not storages:
        return None
    if len(storages) != 1:
        raise ValueError(f"{path} names {len(storages)} test assemblies, expected one")
    assembly = re.split(r"[\\/]", storages.pop())[-1]
    assembly = assembly[:-4] if assembly.lower().endswith(".dll") else assembly
    totals = {"total": 0, "passed": 0, "failed": 0, "skipped": 0, "runs": 1}
    for result in root.iter(TRX + "UnitTestResult"):
        outcome = result.get("outcome", "")
        totals["total"] += 1
        key = {"Passed": "passed", "NotExecuted": "skipped"}.get(outcome, "failed")
        totals[key] += 1
    return assembly, totals


# The dedicated macOS terrain and foliage rows Product CI omits when its Metal suite runs the same fixtures, each
# with the row count its dedicated row required (0 means at least one). The golden subset holds only the first.
PORTABILITY = {"ContactTerrainGoldenTests": 1, "FoliagePlatformPinsTests": 0, "GroundCoverTraceTests": 0}
GOLDEN_PORTABILITY = ("ContactTerrainGoldenTests",)


def portability_rows(paths):
    """[passed, not passed] result rows per PORTABILITY class across TRX files."""
    counts = {name: [0, 0] for name in PORTABILITY}
    for path in paths:
        root = ET.parse(path).getroot()
        classes = {}
        for unit in root.iter(TRX + "UnitTest"):
            method = unit.find(TRX + "TestMethod")
            classes[unit.get("id")] = method.get("className", "") if method is not None else ""
        for result in root.iter(TRX + "UnitTestResult"):
            name = classes.get(result.get("testId"), "").rsplit(".", 1)[-1]
            if name in counts:
                counts[name][0 if result.get("outcome") == "Passed" else 1] += 1
    return counts


def portability_errors(counts, tier):
    errors = []
    for name in GOLDEN_PORTABILITY if tier == "golden" else PORTABILITY:
        passed, other = counts.get(name, [0, 0])
        expected = PORTABILITY[name]
        if other:
            errors.append(f"{name} has {other} rows that did not pass on Metal")
        if (expected and passed != expected) or (not expected and passed == 0):
            errors.append(f"{name} passed {passed} rows on Metal, expected {expected or 'at least one'}")
    return errors


def cmd_portability(args):
    tier, results_dir = args
    if tier not in ("golden", "full"):
        fail(f"unknown portability tier {tier}")
    errors = portability_errors(portability_rows(sorted(Path(results_dir).glob("*.trx"))), tier)
    for error in errors:
        print(f"::error title=Metal portability fixtures::{error}")
    if errors:
        sys.exit(1)


def cmd_report(args):
    backend, shard, outcome, results_dir, out_path = args
    totals, portability = {}, {}
    try:
        paths = sorted(Path(results_dir).glob("*.trx"))
        for path in paths:
            read = trx_totals(path)
            if read is None:
                continue
            assembly, entry = read
            if assembly in totals:
                for key in entry:
                    totals[assembly][key] += entry[key]
            else:
                totals[assembly] = entry
        portability = portability_rows(paths)
    except (ET.ParseError, ValueError) as error:
        # Recorded as the outcome, so the summary job fails the backend instead of trusting partial totals.
        print(f"::error title=GPU full-suite shards::{error}")
        totals, outcome = {}, f"unreadable TRX ({outcome})"
    report = {"backend": backend, "shard": shard, "outcome": outcome, "assemblies": totals, "portability": portability}
    Path(out_path).write_text(json.dumps(report, indent=1, sort_keys=True))
    print(json.dumps(report, indent=1, sort_keys=True))


def solution_test_projects(solution):
    """Test projects in the solution: every project that references Microsoft.NET.Test.Sdk."""
    names = {}
    base = Path(solution).parent
    for project in ET.parse(solution).getroot().iter("Project"):
        path = base / project.attrib["Path"]
        text = path.read_text(encoding="utf-8") if path.exists() else ""
        if "Microsoft.NET.Test.Sdk" in text:
            override = re.search(r"<AssemblyName>([^<]+)</AssemblyName>", text)
            names[override.group(1).strip() if override else path.stem] = project.attrib["Path"]
    return names


def cmd_summarize(args):
    backend, reports_dir, solution, *options = args
    metal_candidate = "--metal-candidate" in options
    portability = "--portability" in options
    if (set(options) - {"--metal-candidate", "--portability"} or metal_candidate and backend != "metal-native"
            or portability and backend not in ("metal-native", METAL_LANDING)):
        fail("Only Metal can use the candidate census or the portability fixtures")
    expected_shards = shards(backend)
    reports = {}
    for path in sorted(Path(reports_dir).rglob("*.json")):
        report = json.loads(path.read_text())
        if report["backend"] == backend:
            if report["shard"] in reports:
                fail(f"two reports for {backend} shard {report['shard']}")
            reports[report["shard"]] = report
    errors = []
    for shard in expected_shards:
        if shard not in reports:
            errors.append(f"shard {shard} left no report, so it did not finish (cancelled, timed out or lost)")
        elif reports[shard]["outcome"] != "success":
            errors.append(f"shard {shard} test step outcome was '{reports[shard]['outcome']}'")
    for shard in reports:
        if shard not in expected_shards:
            errors.append(f"report for unknown shard {shard}")

    projects = solution_test_projects(solution)
    if metal_candidate:
        projects = {name: projects[name] for name in (RENDER_ASSEMBLY, "KhaozEngine.TileEdit.Tests")}
    landing = landing_projects(solution) if backend == METAL_LANDING else ()
    if backend == METAL_LANDING:
        projects = {name: path for name, path in projects.items() if path == RENDER_PROJECT or path in landing}
    expected = sorted(projects)
    # TRX names an assembly by its dll path, which arrives lower-cased from Windows.
    canonical = {name.casefold(): name for name in expected}
    where, combined = {}, {}
    for shard, report in reports.items():
        for raw_name, entry in report["assemblies"].items():
            name = canonical.get(raw_name.casefold(), raw_name)
            where.setdefault(name, []).append(shard)
            if entry["runs"] != 1:
                errors.append(f"{name} ran {entry['runs']} times on shard {shard}")
            total = combined.setdefault(name, {"total": 0, "passed": 0, "failed": 0, "skipped": 0})
            for key in total:
                total[key] += entry[key]
    for name in expected:
        ran_on = where.get(name, [])
        if name == RENDER_ASSEMBLY:
            slices = {slice_name for slice_name, _ in render_slices(backend)}
            if set(ran_on) != slices:
                errors.append(f"{name} ran on {sorted(ran_on)}, expected its slices {sorted(slices)}")
        elif not ran_on:
            errors.append(f"test project {name} is in {solution} and ran on no shard")
        elif len(ran_on) > 1:
            errors.append(f"{name} ran on {len(ran_on)} shards: {', '.join(sorted(ran_on))}")
        elif ran_on != [project_shard(backend, projects[name], landing)]:
            errors.append(f"{name} ran on {ran_on[0]} instead of {project_shard(backend, projects[name], landing)}")
    for name in sorted(set(where) - set(expected)):
        print(f"::warning title=GPU full-suite shards::{name} ran on {', '.join(where[name])} but {backend} takes no "
              f"such test project from {solution}")
    if portability:
        counts = {name: [0, 0] for name in PORTABILITY}
        for report in reports.values():
            for name, (passed, other) in report.get("portability", {}).items():
                if name in counts:
                    counts[name][0] += passed
                    counts[name][1] += other
        errors.extend(portability_errors(counts, "full"))

    rows = [f"### {backend} full suite across {len(expected_shards)} shards", "",
            "| assembly | shards | total | passed | failed | skipped |", "| --- | --- | --- | --- | --- | --- |"]
    for name in sorted(combined):
        entry = combined[name]
        rows.append(f"| {name} | {', '.join(sorted(where[name]))} | {entry['total']} | {entry['passed']} | "
                    f"{entry['failed']} | {entry['skipped']} |")
    grand = {key: sum(entry[key] for entry in combined.values()) for key in ("total", "passed", "failed", "skipped")}
    rows.append(f"| all {len(combined)} assemblies | | {grand['total']} | {grand['passed']} | {grand['failed']} | "
                f"{grand['skipped']} |")
    rows.append("")
    for shard in expected_shards:
        report = reports.get(shard)
        rows.append(f"- {shard}: {report['outcome'] if report else 'no report'}")
    text = "\n".join(rows)
    print(text)
    summary = os.environ.get("GITHUB_STEP_SUMMARY")
    if summary:
        with open(summary, "a", encoding="utf-8") as handle:
            handle.write(text + "\n")
    if errors:
        for error in errors:
            print(f"::error title={backend} full suite::{error}")
        sys.exit(1)


def cmd_check_landing(args):
    """Refuse macOS code in a shipped project that no test of a landing covers."""
    [solution] = args
    base, covered, faults, uncovered = Path(solution).resolve().parent, set(RENDER_COVERS), [], []
    tests = {str(PurePosixPath(path).parent) for path in solution_test_projects(solution).values()}
    shipped = {str(PurePosixPath(path).parent) for path in (project.attrib["Path"] for project in ET.parse(solution).iter("Project"))
               if "<IsPackable>false</IsPackable>" not in (base / path).read_text(encoding="utf-8")} - tests
    for name, text in sources_naming(base, *MAC_TEST[0], *MAC_WORDS):
        project = folder_of(name, tests | shipped)
        if project in tests:
            covers = set(MAC_TEST[1].findall(text))
            covered |= covers
            faults += [f"{name} covers {other}, which is no shipped project of {solution}" for other in sorted(covers - shipped)]
        elif project in shipped and MAC_CODE.search(text):
            uncovered.append((project, name))
    faults += [f"{name} has code for macOS, and a landing runs no test of it on its Mac. Give the test class that covers it "
               f'[Trait("MacLanding", "{project}")]' for project, name in uncovered if project not in covered]
    for fault in faults:
        print(f"::error title=Mac tests of a landing::{fault}")
    print(f"{len(uncovered)} shipped files have code for macOS. The tests of a landing's Mac cover {len(covered)} projects.")
    if faults:
        sys.exit(1)


ORDINARY_ROWS = "NativeRendererGpu!=Required"


def cmd_ordinary_filter(args):
    [selection] = args
    print(f"({selection})&{ORDINARY_ROWS}")


def cmd_comparison_filter(args):
    [selection] = args
    print(f"({selection})&VulkanFixture!=Required&{ORDINARY_ROWS}")


def native_renderer_part(name):
    """The Vulkan part that runs one native renderer case."""
    method = name.split("(", 1)[0]
    return next(part for part, rules in NATIVE_RENDERER_PARTS
                if not rules or any(rule_matches(op, value, method) for op, value in rules))


def cmd_native_renderer_filter(args):
    backend, *part = args
    if backend not in ("metal-native", "vulkan-native"):
        fail(f"no native renderer tests for {backend}")
    headless = ("PairedPixelComparisonTests", "NativeRendererGoldenFamilyTests", "NativeRendererRefusalTests",
                "NativeFramePacketTests.WarmWriterAllocatesNoManagedBytes",
                "NativeRendererRosterTests.EveryGoldenSnapshot3DSceneHasANativeRow", "SceneRendererSelectionTests")
    selection = "|".join(("NativeRendererGpu=Required", *(f"FullyQualifiedName~{name}" for name in headless)))
    if backend == "metal-native":
        selection = (f"({selection})&FullyQualifiedName!~NativeSceneRendererTests.Vulkan"
                     "&FullyQualifiedName!~NativeSceneRendererTests.WarmVulkan"
                     "&FullyQualifiedName!~NativeFramePacketTests.WriterRoundTripsThroughNativePrepare")
    else:
        selection = (f"({selection})&FullyQualifiedName!~NativeSceneRendererTests.Metal"
                     "&FullyQualifiedName!~NativeSceneRendererTests.WarmMetal")
    if part:
        names = [name for name, _ in NATIVE_RENDERER_PARTS]
        if backend != "vulkan-native" or len(part) != 1 or part[0] not in names:
            fail(f"no native renderer part {' '.join(part)} on {backend}")
        terms = partition_terms(NATIVE_RENDERER_PARTS, names.index(part[0]))
        selection = "&".join((*terms, f"({selection})"))
    print(selection)


def cmd_fault_filter(args):
    [part] = args
    selector = Path(__file__).resolve().parents[1] / "native/scripts/native_gpu_fault_parts.py"
    try:
        print(runpy.run_path(str(selector))["fault_filter"](part))
    except ValueError as error:
        fail(str(error))


def cmd_headless_scopes(args):
    [rid] = args
    if rid not in HEADLESS_LEGS:
        fail(f"no headless Vulkan route for {rid}")
    print(f"leg={HEADLESS_LEGS[rid]}")
    print(f"shards={json.dumps([*shards(HEADLESS_LEGS[rid]), 'sync'], separators=(',', ':'))}")


def cmd_diagnostic_scopes(args):
    [selection] = args
    render = [name for name, _ in render_slices(HEADLESS_WINDOWS)]
    picked = [name.strip() for name in selection.split(",")]
    if len(set(picked)) != len(picked) or not set(picked) <= set(render):
        fail(f"a diagnostic takes distinct Vulkan render shards from {', '.join(render)}")
    print(f"diagnostic={json.dumps(picked, separators=(',', ':'))}")


COMMANDS = {
    "comparison-filter": cmd_comparison_filter,
    "diagnostic-scopes": cmd_diagnostic_scopes,
    "headless-scopes": cmd_headless_scopes,
    "ordinary-filter": cmd_ordinary_filter,
    "native-renderer-filter": cmd_native_renderer_filter,
    "expand": cmd_expand,
    "filter": cmd_filter,
    "fault-filter": cmd_fault_filter,
    "solution": cmd_solution,
    "build-solution": cmd_build_solution,
    "check-landing": cmd_check_landing,
    "check-render": cmd_check_render,
    "report": cmd_report,
    "summarize": cmd_summarize,
    "portability": cmd_portability,
}

if __name__ == "__main__":
    if len(sys.argv) < 2 or sys.argv[1] not in COMMANDS:
        fail(f"usage: gpu-test-shards.py {{{'|'.join(COMMANDS)}}} ...")
    COMMANDS[sys.argv[1]](sys.argv[2:])
