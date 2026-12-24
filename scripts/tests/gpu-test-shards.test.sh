#!/bin/sh
# Exercises scripts/gpu-test-shards.py, the shard plan and coverage guard of the GPU matrix's full suites
# (#1438): which legs a trigger shards, that every backend's slice filters partition a listing exactly once,
# that a shard report reads its totals from TRX files, and that the per-backend summary fails a missing shard,
# a red shard and an assembly that ran twice. A small SDK fixture also proves transitive references stay
# in Release when their projects are absent from the derived solution.
#
# Fixture-only: every listing, TRX file, report and solution below is written under mktemp.
#
# Run it from anywhere:  sh scripts/tests/gpu-test-shards.test.sh
set -eu

here=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
PLAN=$here/../gpu-test-shards.py
[ -f "$PLAN" ] || { echo "gpu-test-shards.test: missing $PLAN" >&2; exit 2; }

TMPROOT=$(mktemp -d)
trap 'rm -rf "$TMPROOT"' EXIT
OUTFILE="$TMPROOT/out"

pass=0
fail=0
check() { # name, expected, actual
  if [ "$2" = "$3" ]; then pass=$((pass+1)); echo "  ok    $1"
  else fail=$((fail+1)); echo "  FAIL  $1 (expected $2, got $3)"; echo "  ----- output -----"; sed 's/^/  | /' "$OUTFILE"; fi
}

run() { # runs the plan with the remaining args, echoes the exit code
  _rc=0; python3 "$PLAN" "$@" > "$OUTFILE" 2>&1 || _rc=$?; echo "$_rc"
}

LEGS='[{"os":"macos-26","backend":"metal-native","fullSuite":"landing"},{"os":"windows-latest","backend":"direct3d11-native","fullSuite":"scheduled"},{"os":"ubuntu-latest","backend":"vulkan-native","fullSuite":"scheduled"},{"leg":"windows-vulkan-native","os":"windows-latest","backend":"vulkan-native","fullSuite":"weekly"}]'

expand() { # event, bake, render filter. Echoes "<matrix entries> <sharded backends>"
  printf '%s' "$LEGS" | EVENT=$1 BAKE=$2 RENDER_FILTER=$3 python3 "$PLAN" expand 2>/dev/null > "$OUTFILE"
  python3 - "$OUTFILE" <<'PY'
import json, sys
lines = dict(line.split("=", 1) for line in open(sys.argv[1]).read().splitlines())
matrix = json.loads(lines["matrix"])["include"]
sharded = json.loads(lines["sharded"])
primaries = [e["leg"] for e in matrix if e["primary"] == "1"]
assert set(primaries) == {e["leg"] for e in matrix} and len(primaries) == len(set(primaries)), "one primary entry per leg"
assert all(e["shard"] in ("", "rest") for e in matrix if e["primary"] == "1"), "only rest is primary when sharded"
print(len(matrix), ",".join(s["leg"] for s in sharded) or "none")
golden_filter = ("(FullyQualifiedName~Golden|FullyQualifiedName~FoliageGpuTests"
                "|FullyQualifiedName=KhaozEngine.Tests.Gpu.BloomGpuTests.Bloom_reads_the_current_frame_before_mip_filtered_downscale)"
                "&Category!=Diagnostic")
print(",".join(sorted({e["leg"] for e in matrix if e.get("testFilter") == "Category!=LiveSocket&Category!=Diagnostic"})) or "none",
      ",".join(sorted({e["leg"] for e in matrix if e.get("testFilter") == golden_filter})) or "none",
      len(json.loads(lines["sync"])))
PY
}

echo "expand: which triggers shard which legs"
# Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/1910
full='direct3d11-native,metal-native,vulkan-native'
scheduled='direct3d11-native,vulkan-native'
check "push keeps Metal's full suite on one job" "3 none
metal-native $scheduled 0" "$(expand push false '')"
check "pull request runs only goldens" "3 none
none $full 0" "$(expand pull_request false '')"
check "merge group shards Metal only" "6 metal-native
metal-native $scheduled 0" "$(expand merge_group false '')"
check "dispatch shards every leg" "33 metal-native,direct3d11-native,vulkan-native,windows-vulkan-native
$full,windows-vulkan-native none 1" "$(expand workflow_dispatch false '')"
check "schedule matches dispatch" "33 metal-native,direct3d11-native,vulkan-native,windows-vulkan-native
$full,windows-vulkan-native none 1" "$(expand schedule false '')"
check "a bake shards nothing and leaves out the Windows Vulkan leg" "3 none
$full none 0" "$(expand workflow_dispatch true '')"
check "a render filter shards nothing" "4 none
none none 1" "$(expand workflow_dispatch false 'FullyQualifiedName~Golden')"

echo "expand: the Windows Vulkan leg and the landing tier"
windows_legs() { # Direct3D 11 tier, Windows Vulkan tier, event. Echoes per Windows leg "<leg> <full> <provider> <once-per-OS steps>"
  printf '[{"leg":"direct3d11-native","os":"windows-latest","backend":"direct3d11-native","rid":"win-x64","fullSuite":"%s"},{"leg":"windows-vulkan-native","os":"windows-latest","backend":"vulkan-native","rid":"win-x64","fullSuite":"%s"}]' "$1" "$2" \
    | EVENT=$3 BAKE=${4:-false} RENDER_FILTER= VULKAN_IMPLEMENTATION=control python3 "$PLAN" expand > "$OUTFILE" 2>&1 || { echo refused; return; }
  python3 - "$OUTFILE" <<'PY'
import json, sys
lines = dict(line.split("=", 1) for line in open(sys.argv[1]).read().splitlines() if "=" in line)
assert lines["physics-rids"] == '["win-x64"]' and lines["candidate"] == "false", lines
rows = [e for e in json.loads(lines["matrix"])["include"] if e["primary"] == "1"]
for e in rows:
    print(e["leg"], e["full"], e["provider"] or "-", e["osPrimary"] or "-", e["fxc"] or "-", bool(e["vulkanEvidence"]), e["providerSuffix"] or "-")
PY
}
for event in pull_request push merge_group; do
  check "today only Direct3D 11 runs on $event" "direct3d11-native False - 1 1 False -" "$(windows_legs scheduled weekly $event)"
  check "with the tiers swapped only Windows Vulkan runs on $event" "windows-vulkan-native False candidate 1 1 True -" \
    "$(windows_legs weekly scheduled $event)"
done
for tiers in "scheduled weekly" "weekly scheduled"; do
  # shellcheck disable=SC2086
  check "the schedule runs both in full with the tiers $tiers" "direct3d11-native True - 1 1 False -
windows-vulkan-native True candidate - - True -" "$(windows_legs $tiers schedule)"
done
windows_providers() { # legs input, Vulkan implementation. Echoes the Windows Vulkan leg's providers and job suffixes
  printf '[{"leg":"windows-vulkan-native","os":"windows-latest","backend":"vulkan-native","rid":"win-x64","fullSuite":"weekly"}]' \
    | EVENT=workflow_dispatch BAKE=false RENDER_FILTER=FullyQualifiedName~X WANT=$1 VULKAN_IMPLEMENTATION=$2 python3 "$PLAN" expand 2>/dev/null \
    | python3 -c 'import json,sys; print(*(e["provider"]+"/"+e["providerSuffix"] for e in json.loads(next(l for l in sys.stdin if l.startswith("matrix="))[7:])["include"]))'
}
fxc_jobs() { # render filter, Vulkan implementation, legs. Echoes the jobs that run FXC validation as its own step
  printf '%s' "$3" | EVENT=workflow_dispatch BAKE=false RENDER_FILTER=$1 WANT=windows-vulkan-native VULKAN_IMPLEMENTATION=$2 python3 "$PLAN" expand 2>/dev/null \
    | python3 -c 'import json,sys; print(*(e["leg"]+e["providerSuffix"] for e in json.loads(next(l for l in sys.stdin if l.startswith("matrix="))[7:])["include"] if e["fxc"]))'
}
alone='[{"leg":"windows-vulkan-native","os":"windows-latest","backend":"vulkan-native","rid":"win-x64","fullSuite":"weekly"}]'
check "the whole Vulkan suite holds the FXC tests" "" "$(fxc_jobs '' control "$alone")"
check "a filtered Vulkan run keeps the FXC step" windows-vulkan-native "$(fxc_jobs 'FullyQualifiedName~TemporalEntryIdentityGpuTests' control "$alone")"
check "a filtered comparison runs the FXC step once" windows-vulkan-native-control "$(fxc_jobs 'FullyQualifiedName~DumpFoliageOpaqueDisassembly' both "$alone")"
check "a filtered full dispatch runs the FXC step on Direct3D 11 alone" direct3d11-native "$(fxc_jobs 'FullyQualifiedName~Golden' control "$LEGS")"
check "the foliage dump upload runs where its FXC step runs" "True True" "$(python3 - "$here/../../.github/workflows/cross-platform-gpu.yml" <<'PY'
import re, sys
steps = open(sys.argv[1]).read().split("\n      - name: ")
conditions = [re.search(r"^        if: (.*)$", next(step for step in steps if step.startswith(name)), re.M)[1]
              for name in ("Shader FXC validation", "Upload bundled foliage DXBC capture")]
print(*("matrix.fxc == '1'" in re.split(r" && ", condition) for condition in conditions))
PY
)"
check "both providers run when the leg is picked alone" "control/-control candidate/-candidate" "$(windows_providers windows-vulkan-native both)"
check "the leg picked alone defaults to the candidate" "candidate/" "$(windows_providers windows-vulkan-native control)"
check "a full comparison keeps the Windows leg on the candidate" "candidate/" "$(windows_providers all both)"
check "a bake keeps Direct3D 11 alone" "direct3d11-native True - 1 1 False -" "$(windows_legs weekly scheduled workflow_dispatch true)"
check "a run that would have no leg is refused" refused "$(windows_legs weekly weekly pull_request)"

echo "expand: a Product CI call picks one leg"
called_legs() { # legs input, event. Runs the workflow's own leg picker. Echoes "<entries> <backends> <sharded> <rids>"
  python3 - "$here/../../.github/workflows/cross-platform-gpu.yml" "$1" "$2" "$here/../.." > "$OUTFILE" 2>&1 <<'PYTHON'
import json, os, subprocess, sys, tempfile, textwrap
workflow, legs, event, root = sys.argv[1:]
text = open(workflow).read()
call = text.split("  workflow_call:\n", 1)[1].split("\n  schedule:", 1)[0]
assert "      legs:\n" in call and "        default: all\n" in call, "the call input defaults to every leg"
step = text.split("      - id: pick\n", 1)[1].split("\n  vulkan-stage:", 1)[0]
assert "          WANT: ${{ inputs.legs || 'all' }}\n" in step, "the picker reads the call input"
script = textwrap.dedent(step.split("        run: |\n", 1)[1])
with tempfile.NamedTemporaryFile("r") as output:
    subprocess.run(["bash", "-c", script], cwd=root, check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                   env=dict(os.environ, WANT=legs, EVENT=event, BAKE="false", RENDER_FILTER="", RENDERER="managed",
                            METAL_IMPLEMENTATION="control", VULKAN_IMPLEMENTATION="control",
                            GITHUB_OUTPUT=output.name))
    lines = dict(line.split("=", 1) for line in output.read().splitlines())
matrix = json.loads(lines["matrix"])["include"]
full = {e["leg"] for e in matrix if e["testFilter"] == "Category!=LiveSocket&Category!=Diagnostic"}
print(len(matrix), ",".join(sorted({e["leg"] for e in matrix})), ",".join(sorted(full)) or "none",
      ",".join(s["leg"] for s in json.loads(lines["sharded"])) or "none", lines["physics-rids"])
PYTHON
  cat "$OUTFILE"
}
check "a reused merge group runs only the four Metal full-suite shards" \
  '4 metal-native metal-native metal-native ["osx-arm64"]' "$(called_legs metal-native merge_group)"
check "every other call keeps all three legs" \
  '6 direct3d11-native,metal-native,vulkan-native metal-native metal-native ["osx-arm64","win-x64","linux-x64"]' \
  "$(called_legs all merge_group)"
check "a dispatch can pick the Windows Vulkan leg alone" \
  '10 windows-vulkan-native windows-vulkan-native windows-vulkan-native ["win-x64"]' "$(called_legs windows-vulkan-native workflow_dispatch)"
check "the schedule adds the Windows Vulkan leg" \
  '33 direct3d11-native,metal-native,vulkan-native,windows-vulkan-native direct3d11-native,metal-native,vulkan-native,windows-vulkan-native metal-native,direct3d11-native,vulkan-native,windows-vulkan-native ["osx-arm64","win-x64","linux-x64"]' \
  "$(called_legs all schedule)"

echo "expand: native renderer dispatch"
native_matrix() {
  renderer=$1
  bake=$2
  legs=$3
  printf '%s' "$legs" | EVENT=workflow_dispatch RENDERER="$renderer" BAKE="$bake" \
    RENDER_FILTER=FullyQualifiedName~Golden python3 "$PLAN" expand > "$OUTFILE" 2>/dev/null
}
renderer_legs=$(printf '%s' "$LEGS" | sed 's/"os":"macos-26"/"os":"macos-26","runner":"macos-26"/')
renderer_rows() {
  native_matrix "$1" false "$renderer_legs" || return
  python3 - "$OUTFILE" <<'PYTHON'
import json, sys
outputs = dict(line.split("=", 1) for line in open(sys.argv[1]).read().splitlines())
rows = json.loads(outputs["matrix"])["include"]
native = [row for row in rows if row.get("nativeRenderer")]
assert all(row["provider"] == "candidate" and row["shard"] == "" for row in native)
print(len(rows) - len(native), ",".join(row["backend"] for row in native) or "none",
      outputs["candidate"], outputs["metal_candidate"], len(json.loads(outputs["sync"])))
PYTHON
}
check "managed uses only the existing managed legs" "4 none false false 1" "$(renderer_rows managed)"
check "native uses both C++ candidates with no managed or sync rows" \
  "0 metal-native,vulkan-native true true 0" "$(renderer_rows native)"
check "both keeps the managed legs and adds both C++ candidates" \
  "4 metal-native,vulkan-native true true 1" "$(renderer_rows both)"
check "native mode refuses bake selection" 1 "$(rc=0; native_matrix native true "$renderer_legs" || rc=$?; echo "$rc")"
no_renderer_legs='[{"os":"windows-latest","backend":"direct3d11-native","fullSuite":"scheduled"},{"leg":"windows-vulkan-native","os":"windows-latest","backend":"vulkan-native","fullSuite":"weekly"}]'
check "native mode refuses a selection without candidate legs" 1 \
  "$(rc=0; native_matrix native false "$no_renderer_legs" || rc=$?; echo "$rc")"

echo "page heap diagnostic scopes"
check "a diagnostic takes named Vulkan render shards" 'diagnostic=["render-10","render-12"]' \
  "$(python3 "$PLAN" diagnostic-scopes 'render-10, render-12' 2>/dev/null || true)"
check "a diagnostic refuses a shard that is not a Vulkan render slice" 1 "$(run diagnostic-scopes rest)"
check "a diagnostic refuses a repeated shard" 1 "$(run diagnostic-scopes render-10,render-10)"

echo "renderer filters"
check "Vulkan comparison excludes driver fixtures and opt-in renderer rows" \
  '(Category!=Diagnostic)&VulkanFixture!=Required&NativeRendererGpu!=Required' \
  "$(python3 "$PLAN" comparison-filter 'Category!=Diagnostic' 2>/dev/null || true)"
check "managed selection excludes opt-in renderer rows" \
  '(Category!=Diagnostic)&NativeRendererGpu!=Required' \
  "$(python3 "$PLAN" managed-renderer-filter 'Category!=Diagnostic' 2>/dev/null || true)"
check "native selection includes the opt-in renderer trait" 1 \
  "$(python3 "$PLAN" native-renderer-filter vulkan-native 2>/dev/null | grep -c 'NativeRendererGpu=Required' || true)"
check "Metal native selection excludes the Vulkan-only frame facts" 1 \
  "$(python3 "$PLAN" native-renderer-filter metal-native 2>/dev/null | grep -c 'NativeSceneRendererTests.WarmVulkan' || true)"

check "Vulkan native selection excludes the Metal-only frame facts" 1 \
  "$(python3 "$PLAN" native-renderer-filter vulkan-native 2>/dev/null | grep -c 'FullyQualifiedName!~NativeSceneRendererTests.WarmMetal' || true)"

echo "check-render: every backend's slices partition a listing exactly once"
G=KhaozEngine.Tests.Gpu
cat > "$TMPROOT/list.txt" <<EOF
Build started.
The following Tests are available:
    $G.TemporalFollowPhaseGpuTests.The_orthographic_follow_holds_its_bounds_from_every_start_phase_at_Native
    $G.TemporalFollowPhaseGpuTests.The_orthographic_follow_holds_its_bounds_from_every_start_phase_at_Quality
    $G.TemporalFollowPhaseGpuTests.The_orthographic_follow_holds_its_bounds_from_every_start_phase_at_Performance_and_Ultra
    $G.TemporalFollowPhaseGpuTests.The_perspective_follow_holds_its_bounds_from_every_start_phase_at_Native_and_Quality
    $G.TemporalFollowPhaseGpuTests.The_follow_stop_holds_its_bounds_from_every_start_phase
    $G.TemporalFollowPhaseGpuTests.The_follow_lines_hold_their_share_from_every_start_phase
    $G.TemporalFollowCameraGpuTests.A_followed_keyed_box_leaves_no_trail_on_the_wall_it_uncovers(preset: Quality)
    $G.TemporalFollowLinesGpuTests.The_follow_lines_table_prints_every_walk
    $G.TemporalLongHoldFollowGpuTests.The_long_hold_follow_camera_table_prints_every_walk
    $G.TemporalGhostingGpuTests.TheGhostingTableCoversEveryPreset
    $G.TemporalPerspectiveFollowGpuTests.A_followed_avatar_leaves_no_trail_on_the_ground_it_uncovers
    $G.TemporalResetGpuTests.TheFrameAfterAResetMatchesAFromScratchRender
    $G.ShadowCascadeCullPerfGpuTests.A_small_caster_fixture_draws_fewer_instances_with_culling
    $G.ShadowRerecordBenchGpuTests.The_hold_releases_on_a_cadence_the_threshold_predicts
    KhaozEngine.Tests.MapDoc.NativeMapGoldenGpuTests.NativeMapFamilies_CertifyCompleteAndDetectOmission(variant: paint)
    KhaozEngine.Tests.MapDoc.NativeMapSnapshotGpuTests.TwoFocuses_ReusePublishedFoliageAndChangeCutoffAndLodPixels
    KhaozEngine.Tests.MapDoc.NativeResourceUploadGpuTests.PublishedHandles_DrawRigidMidpointAndFoliageWithoutResourceUpload
    KhaozEngine.Tests.MapDoc.NativeMapReadinessTests.NativeSink_FocusSequenceReusesItsPublishedBatch
    KhaozEngine.Tests.MapDoc.NativeMapAllocationTests.WarmGpuQueueUpdateDraw_AllocateZero
    $G.WaterGoldenTests.Golden_water
    $G.AtmosphereFogGoldenTests.Golden_fog
    KhaozEngine.Tests.Render3D.WaterFlatPlaneGoldenTests.FlatQuadsMatchTheTessellatedFlatReferenceInEveryGridMode
    KhaozEngine.Tests.Render2D.SpriteBatchTests.A_brand_new_class_lands_in_the_last_slice
EOF
for backend in metal-native direct3d11-native vulkan-native windows-vulkan-native; do
  check "$backend partitions the listing" 0 "$(run check-render "$backend" "$TMPROOT/list.txt")"
  check "$backend reports 23 methods, none unassigned or doubled" 1 \
    "$(grep -c '^23 Render.Tests methods listed, 0 unassigned, 0 assigned twice$' "$OUTFILE")"
done
run check-render vulkan-native "$TMPROOT/list.txt" > /dev/null
check "vulkan render-1 holds the Quality orthographic sweep alone" 1 "$(grep -c '^vulkan-native render-1: 1 listed test methods$' "$OUTFILE")"
check "vulkan render-5 holds Native, long hold and perspective follow" 1 "$(grep -c '^vulkan-native render-5: 3 listed test methods$' "$OUTFILE")"
check "vulkan render-6 holds the phase lines and atmosphere" 1 "$(grep -c '^vulkan-native render-6: 2 listed test methods$' "$OUTFILE")"
check "vulkan render-9 holds cascade and hold cadence" 1 "$(grep -c '^vulkan-native render-9: 2 listed test methods$' "$OUTFILE")"
check "vulkan render-11 holds the phase stop beside its named classes" 1 "$(grep -c '^vulkan-native render-11: 8 listed test methods$' "$OUTFILE")"
check "vulkan no longer dedicates render-2 to cascade culling" 0 "$(grep -c '^vulkan-native render-2:' "$OUTFILE")"
check "vulkan render-12 takes the unnamed classes" 1 "$(grep -c '^vulkan-native render-12: 2 listed test methods$' "$OUTFILE")"
run check-render direct3d11-native "$TMPROOT/list.txt" > /dev/null
check "d3d11 no longer dedicates render-1 to cascade culling" 0 "$(grep -c '^direct3d11-native render-1:' "$OUTFILE")"
check "d3d11 render-4 takes every class outside Temporal" 1 "$(grep -c '^direct3d11-native render-4: 6 listed test methods$' "$OUTFILE")"
run check-render metal-native "$TMPROOT/list.txt" > /dev/null
check "metal render-1 holds half the phase sweeps and the follow classes" 1 "$(grep -c '^metal-native render-1: 13 listed test methods$' "$OUTFILE")"
check "metal render-2 holds the other phase sweeps" 1 "$(grep -c '^metal-native render-2: 10 listed test methods$' "$OUTFILE")"
check "an empty listing is refused" 1 "$(run check-render metal-native /dev/null)"
check "an unknown backend is refused" 1 "$(run filter opengl render-1)"
check "the removed Windows cascade slice is refused" 1 "$(run filter direct3d11-native render-1)"
check "the removed Vulkan cascade slice is refused" 1 "$(run filter vulkan-native render-2)"
check "an unknown slice is refused" 1 "$(run filter metal-native render-3)"
check "the last slice negates every earlier rule" 0 "$(run filter metal-native render-2)"
check "the last slice filter" "FullyQualifiedName!=$G.TemporalFollowPhaseGpuTests.The_orthographic_follow_holds_its_bounds_from_every_start_phase_at_Native&FullyQualifiedName!=$G.TemporalFollowPhaseGpuTests.The_orthographic_follow_holds_its_bounds_from_every_start_phase_at_Quality&FullyQualifiedName!=$G.TemporalFollowPhaseGpuTests.The_perspective_follow_holds_its_bounds_from_every_start_phase_at_Performance_and_Ultra&FullyQualifiedName!=$G.TemporalFollowPhaseGpuTests.The_follow_stop_holds_its_bounds_from_every_start_phase&FullyQualifiedName!~$G.TemporalFollowCameraGpuTests.&FullyQualifiedName!~$G.TemporalFollowLinesGpuTests.&FullyQualifiedName!~$G.TemporalFollowStopGpuTests.&FullyQualifiedName!~$G.TemporalLongHoldFollowGpuTests.&FullyQualifiedName!~$G.TemporalM&FullyQualifiedName!~$G.TemporalP&FullyQualifiedName!~$G.TemporalR&FullyQualifiedName!~$G.TemporalV&FullyQualifiedName!~$G.TemporalD&FullyQualifiedName!~$G.TemporalE&FullyQualifiedName!~KhaozEngine.Tests.MapDoc.NativeResourceUploadGpuTests.&FullyQualifiedName!~KhaozEngine.Tests.MapDoc.NativeMapReadinessTests.&FullyQualifiedName!~KhaozEngine.Tests.MapDoc.NativeMapGoldenGpuTests.&FullyQualifiedName!~KhaozEngine.Tests.MapDoc.NativeMapSnapshotGpuTests.&FullyQualifiedName!=KhaozEngine.Tests.MapDoc.NativeMapAllocationTests.WarmGpuQueueUpdateDraw_AllocateZero&FullyQualifiedName!=$G.CoverageRecessionCostGpuTests.Real_body_size_carry_and_scene_overhead_for_1_and_32_actors" "$(cat "$OUTFILE")"

echo "coverage: actual native correctness methods occur once per backend, cost remains explicit"
_rc=0
python3 - "$PLAN" > "$OUTFILE" 2>&1 <<'PY' || _rc=$?
import importlib.util, pathlib, re, sys
spec = importlib.util.spec_from_file_location("plan", sys.argv[1])
plan = importlib.util.module_from_spec(spec)
spec.loader.exec_module(plan)
root = pathlib.Path(sys.argv[1]).resolve().parents[1]
methods = []
for name in plan.COVERAGE_CORRECTNESS_CLASSES:
    source = (root / "KhaozEngine.Render.Tests/Gpu" / (name + ".cs")).read_text()
    names = re.findall(r'\[GpuFact\]\s*public void (\w+)\(', source)
    assert names, name + " must have nonempty correctness inventory"
    assert '"Diagnostic"' not in source, name + " must remain ordinary correctness"
    methods.extend(plan.GPU + name + "." + method for method in names)
assert len(methods) == len(set(methods))
cross_frame = plan.GPU + "CoverageRecessionComputeGpuTests.Frame_N_reads_the_surface_slot_written_by_frame_N_minus_1"
assert cross_frame in methods and "Compute" in cross_frame
for backend in plan.RENDER_SLICES:
    filters = [plan.parse_filter(plan.slice_filter(backend, shard)) for shard, _ in plan.render_slices(backend)]
    for method in methods:
        assert sum(predicate(method) for predicate in filters) == 1, (backend, method)
    assert not any(predicate(plan.COVERAGE_COST_METHOD) for predicate in filters), backend
cost = (root / "KhaozEngine.Render.Tests/Gpu/CoverageRecessionCostGpuTests.cs").read_text()
names = re.findall(r'\[CoverageRecessionHardwareFact\]\s*\[Trait\("Category", "Diagnostic"\)\]\s*public void (\w+)\(', cost)
assert names == ["Real_body_size_carry_and_scene_overhead_for_1_and_32_actors"]
approved = plan.GPU + "CoverageRecessionCostGpuTests." + names[0]
assert approved == plan.COVERAGE_COST_METHOD
selected = plan.parse_filter("FullyQualifiedName=" + approved)
assert [method for method in [*methods, approved] if selected(method)] == [approved]
print(len(methods), "native correctness methods, exactly once per backend. Cost is one explicit Diagnostic fact.")
PY
check "native recession, retained arithmetic, precise and poison fixtures partition exactly once" 0 "$_rc"
cp "$TMPROOT/list.txt" "$TMPROOT/list-with-cost.txt"
printf '    %s\n' "$G.CoverageRecessionCostGpuTests.Real_body_size_carry_and_scene_overhead_for_1_and_32_actors" >> "$TMPROOT/list-with-cost.txt"
for backend in metal-native direct3d11-native vulkan-native windows-vulkan-native; do
  check "$backend coverage inventory deliberately excludes the cost unit" 0 "$(run check-render "$backend" "$TMPROOT/list-with-cost.txt")"
  check "$backend reports the explicit cost exclusion" 1 "$(grep -c '^Separately approved coverage cost unit excluded from every default slice$' "$OUTFILE")"
done

echo "report: totals come from TRX files"
trx() { # path, storage, then outcome per result
  _path=$1; _storage=$2; shift 2
  {
    echo '<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><Results>'
    _i=0; for _o in "$@"; do _i=$((_i+1)); echo "<UnitTestResult testId=\"t$_i\" outcome=\"$_o\" />"; done
    echo '</Results><TestDefinitions>'
    _i=0; for _o in "$@"; do _i=$((_i+1)); printf '<UnitTest id="t%s" storage="%s" />\n' "$_i" "$_storage"; done
    echo '</TestDefinitions></TestRun>'
  } > "$_path"
}
mkdir -p "$TMPROOT/results"
trx "$TMPROOT/results/a.trx" 'd:\a\khaozengine\khaozengine.alpha.tests\bin\release\net10.0\khaozengine.alpha.tests.dll' Passed Passed NotExecuted
trx "$TMPROOT/results/b.trx" '/Users/runner/work/KhaozEngine/KhaozEngine.Beta.Tests/bin/Release/net10.0/KhaozEngine.Beta.Tests.dll' Passed Failed Timeout
echo '<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><Results /></TestRun>' > "$TMPROOT/results/empty.trx"
check "report reads the TRX files" 0 "$(run report metal-native rest success "$TMPROOT/results" "$TMPROOT/r.json")"
check "report totals" '{"KhaozEngine.Beta.Tests": [3, 1, 2, 0, 1], "khaozengine.alpha.tests": [3, 2, 0, 1, 1]}' \
  "$(python3 -c 'import json,sys; r=json.load(open(sys.argv[1]))["assemblies"]; print(json.dumps({k: [v[x] for x in ("total","passed","failed","skipped","runs")] for k, v in r.items()}, sort_keys=True))' "$TMPROOT/r.json")"
echo 'not xml' > "$TMPROOT/results/broken.trx"
run report metal-native rest success "$TMPROOT/results" "$TMPROOT/broken.json" > /dev/null
check "an unreadable TRX fails the shard's outcome" "unreadable TRX (success)" \
  "$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["outcome"])' "$TMPROOT/broken.json")"

echo "portability: Metal stands in for the dropped macOS terrain and foliage rows"
ptrx() { # path, then class:outcome per result
  _path=$1; shift
  {
    echo '<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><Results>'
    _i=0; for _r in "$@"; do _i=$((_i+1)); echo "<UnitTestResult testId=\"p$_i\" outcome=\"${_r#*:}\" />"; done
    echo '</Results><TestDefinitions>'
    _i=0; for _r in "$@"; do _i=$((_i+1)); printf '<UnitTest id="p%s" storage="fixture.dll"><TestMethod className="KhaozEngine.Tests.Fixture.%s" name="Row%s" /></UnitTest>\n' "$_i" "${_r%%:*}" "$_i"; done
    echo '</TestDefinitions></TestRun>'
  } > "$_path"
}
portability() { # tier, then class:outcome per result
  _tier=$1; shift
  rm -rf "$TMPROOT/portability"; mkdir -p "$TMPROOT/portability"
  ptrx "$TMPROOT/portability/rows.trx" "$@"
  run portability "$_tier" "$TMPROOT/portability"
}
T=ContactTerrainGoldenTests
F=FoliagePlatformPinsTests
G=GroundCoverTraceTests
check "the golden subset proves the terrain golden" 0 "$(portability golden "$T:Passed" OtherTests:Passed)"
check "a skipped terrain golden refuses the golden subset" 1 "$(portability golden "$T:NotExecuted")"
check "a missing terrain golden refuses the golden subset" 1 "$(portability golden OtherTests:Passed)"
check "a second terrain golden row refuses the exact count" 1 "$(portability golden "$T:Passed" "$T:Passed")"
check "the full suite proves terrain and both foliage fixtures" 0 "$(portability full "$T:Passed" "$F:Passed" "$F:Passed" "$G:Passed")"
check "a skipped foliage row refuses the full suite" 1 "$(portability full "$T:Passed" "$F:Passed" "$F:NotExecuted" "$G:Passed")"
check "a missing ground cover fixture refuses the full suite" 1 "$(portability full "$T:Passed" "$F:Passed")"
ptrx "$TMPROOT/results/p.trx" "$T:Passed" "$G:NotExecuted"
rm -f "$TMPROOT/results/broken.trx"
run report metal-native rest success "$TMPROOT/results" "$TMPROOT/p.json" > /dev/null
check "a shard report records the fixture rows" '[[1, 0], [0, 0], [0, 1]]' \
  "$(python3 -c 'import json,sys; p=json.load(open(sys.argv[1]))["portability"]; print(json.dumps([p[k] for k in sys.argv[2:]]))' "$TMPROOT/p.json" "$T" "$F" "$G")"

echo "summarize: the per-backend full suite check"
S=$TMPROOT/sln
mkdir -p "$S/A.Tests" "$S/KhaozEngine.Render.Tests" "$S/KhaozEngine.MapEditor.Tests" "$S/Lib"
printf '<Project><ItemGroup><PackageReference Include="Microsoft.NET.Test.Sdk" /></ItemGroup></Project>\n' > "$S/A.Tests/A.Tests.csproj"
printf '<Project><PropertyGroup><AssemblyName>KhaozEngine.Render.Tests</AssemblyName></PropertyGroup><ItemGroup><PackageReference Include="Microsoft.NET.Test.Sdk" /></ItemGroup></Project>\n' > "$S/KhaozEngine.Render.Tests/KhaozEngine.Render.Tests.csproj"
printf '<Project><PropertyGroup><AssemblyName>Fixture.Editor.Tests</AssemblyName></PropertyGroup><ItemGroup><PackageReference Include="Microsoft.NET.Test.Sdk" /></ItemGroup></Project>\n' > "$S/KhaozEngine.MapEditor.Tests/KhaozEngine.MapEditor.Tests.csproj"
printf '<Project />\n' > "$S/Lib/Lib.csproj"
printf '<Solution><Project Path="A.Tests/A.Tests.csproj" /><Folder Name="/x/"><Project Path="KhaozEngine.Render.Tests/KhaozEngine.Render.Tests.csproj" /><Project Path="KhaozEngine.MapEditor.Tests/KhaozEngine.MapEditor.Tests.csproj" /></Folder><Project Path="Lib/Lib.csproj" /></Solution>\n' > "$S/Fixture.slnx"
reports() { # outcome of render-2, where a.tests ran (comma list)
  rm -rf "$TMPROOT/reports"; mkdir -p "$TMPROOT/reports"
  python3 - "$TMPROOT/reports" "$1" "$2" <<'PY'
import json, sys
out, render2, a_on = sys.argv[1], sys.argv[2], sys.argv[3].split(",")
one = {"total": 2, "passed": 2, "failed": 0, "skipped": 0, "runs": 1}
for shard in ["rest", "projects-1", "render-1", "render-2"]:
    if shard == "render-2" and render2 == "missing":
        continue
    assemblies = {}
    if shard in a_on:
        assemblies["a.tests"] = dict(one)
    if shard == "projects-1":
        assemblies["Fixture.Editor.Tests"] = dict(one)
    if shard.startswith("render-"):
        assemblies["KhaozEngine.Render.Tests"] = dict(one)
    outcome = render2 if shard == "render-2" else "success"
    json.dump({"backend": "metal-native", "shard": shard, "outcome": outcome, "assemblies": assemblies},
              open(f"{out}/metal-native-{shard}.json", "w"))
PY
}
reports success rest
check "every shard green and every assembly once passes" 0 "$(run summarize metal-native "$TMPROOT/reports" "$S/Fixture.slnx")"
check "the lower-cased TRX name is matched to its project" 1 "$(grep -c '^| A.Tests | rest | 2 | 2 | 0 | 0 |$' "$OUTFILE")"
reports missing rest
check "a missing shard fails the backend" 1 "$(run summarize metal-native "$TMPROOT/reports" "$S/Fixture.slnx")"
reports failure rest
check "a red shard fails the backend" 1 "$(run summarize metal-native "$TMPROOT/reports" "$S/Fixture.slnx")"
reports success rest,render-1
check "an assembly on two shards fails the backend" 1 "$(run summarize metal-native "$TMPROOT/reports" "$S/Fixture.slnx")"
reports success ''
check "a test project that ran nowhere fails the backend" 1 "$(run summarize metal-native "$TMPROOT/reports" "$S/Fixture.slnx")"
shard_portability() { # rest rows, render-1 rows, as JSON
  reports success rest
  python3 - "$TMPROOT/reports" "$1" "$2" <<'PY'
import json, sys
out = sys.argv[1]
for shard, rows in (("rest", sys.argv[2]), ("render-1", sys.argv[3])):
    path = f"{out}/metal-native-{shard}.json"
    report = json.load(open(path))
    report["portability"] = json.loads(rows)
    json.dump(report, open(path, "w"))
PY
}
shard_portability "{\"$T\": [1, 0], \"$F\": [3, 0]}" "{\"$G\": [2, 0]}"
check "portability adds the fixture rows across shards" 0 "$(run summarize metal-native "$TMPROOT/reports" "$S/Fixture.slnx" --portability)"
shard_portability "{\"$T\": [1, 0], \"$F\": [3, 0]}" "{\"$G\": [2, 1]}"
check "a skipped fixture row on any shard fails portability" 1 "$(run summarize metal-native "$TMPROOT/reports" "$S/Fixture.slnx" --portability)"
shard_portability "{\"$T\": [1, 0], \"$F\": [3, 0]}" "{}"
check "a fixture on no shard fails portability" 1 "$(run summarize metal-native "$TMPROOT/reports" "$S/Fixture.slnx" --portability)"
check "the summary without portability ignores the fixtures" 0 "$(run summarize metal-native "$TMPROOT/reports" "$S/Fixture.slnx")"

echo "project shards: named projects move once, new projects stay on rest"
python3 - "$S" <<'PY'
import pathlib, sys, xml.etree.ElementTree as ET
base = pathlib.Path(sys.argv[1])
solution = ET.parse(base / "Fixture.slnx")
for name in ("KhaozEngine.Game.Tests", "KhaozEngine.Movement.Tests", "KhaozEngine.Catalog.Tests",
             "KhaozEngine.Server.Tests"):
    path = base / name / (name + ".csproj")
    path.parent.mkdir()
    path.write_text('<Project><ItemGroup><PackageReference Include="Microsoft.NET.Test.Sdk" /></ItemGroup></Project>')
    ET.SubElement(solution.getroot(), "Project", Path=f"{name}/{name}.csproj")
solution.write(base / "Fixture.slnx")
(base / "output").mkdir()
PY
check "rest solution excludes Render.Tests and the named projects" 0 \
  "$(run solution vulkan-native rest "$S/Fixture.slnx" "$S/output/rest.slnx")"
check "the named project solution is generated" 0 \
  "$(run solution vulkan-native projects-1 "$S/Fixture.slnx" "$S/output/projects.slnx")"
check "unsharded isolation keeps all non-render projects" 0 \
  "$(run solution vulkan-native '' "$S/Fixture.slnx" "$S/output/all.slnx")"
# #1897: The wire suite must not compete with another assembly on the hosted Metal runner.
check "the Metal MapEditor solution is generated" 0 \
  "$(run solution metal-native projects-1 "$S/Fixture.slnx" "$S/output/metal-editor.slnx")"
check "Metal rest excludes MapEditor and Render.Tests" 0 \
  "$(run solution metal-native rest "$S/Fixture.slnx" "$S/output/metal-rest.slnx")"
check "single-job Metal keeps Render.Tests in the remaining solution" 0 \
  "$(run solution metal-native rest "$S/Fixture.slnx" "$S/output/metal-single-job-rest.slnx" --include-render)"
check "Windows rest excludes the named projects" 0 \
  "$(run solution direct3d11-native rest "$S/Fixture.slnx" "$S/output/windows.slnx")"
check "the Windows named project solution is generated" 0 \
  "$(run solution direct3d11-native projects-1 "$S/Fixture.slnx" "$S/output/windows-projects.slnx")"
check "the second Windows named project solution is generated" 0 \
  "$(run solution direct3d11-native projects-2 "$S/Fixture.slnx" "$S/output/windows-projects-2.slnx")"
check "Render slices cannot generate a project solution" 1 \
  "$(run solution vulkan-native render-1 "$S/Fixture.slnx" "$S/output/invalid.slnx")"
_rc=0
python3 - "$S" > "$OUTFILE" 2>&1 <<'PY' || _rc=$?
import pathlib, sys, xml.etree.ElementTree as ET
base = pathlib.Path(sys.argv[1])
def paths(name):
    return {p.get("Path") for p in ET.parse(base / "output" / (name + ".slnx")).iter("Project")}
rest = {"../A.Tests/A.Tests.csproj", "../Lib/Lib.csproj"}
catalog = {"../KhaozEngine.Catalog.Tests/KhaozEngine.Catalog.Tests.csproj"}
server = {"../KhaozEngine.Server.Tests/KhaozEngine.Server.Tests.csproj"}
editor = {"../KhaozEngine.MapEditor.Tests/KhaozEngine.MapEditor.Tests.csproj"}
render = {"../KhaozEngine.Render.Tests/KhaozEngine.Render.Tests.csproj"}
named = {f"../{name}/{name}.csproj" for name in
         ("KhaozEngine.MapEditor.Tests", "KhaozEngine.Game.Tests", "KhaozEngine.Movement.Tests")}
assert paths("rest") == rest | catalog | server, paths("rest")
assert paths("projects") == named, paths("projects")
assert paths("all") == rest | named | catalog | server, paths("all")
assert paths("windows") == rest | (named - editor), paths("windows")
assert paths("windows-projects") == catalog, paths("windows-projects")
assert paths("windows-projects-2") == editor | server, paths("windows-projects-2")
assert paths("metal-editor") == editor, paths("metal-editor")
assert paths("metal-rest") == rest | (named - editor) | catalog | server, paths("metal-rest")
assert paths("metal-single-job-rest") == paths("metal-rest") | render, paths("metal-single-job-rest")
assert not paths("rest") & paths("projects"), "project shards overlap"
for a, b in (("windows", "windows-projects"), ("windows", "windows-projects-2"), ("windows-projects", "windows-projects-2")):
    assert not paths(a) & paths(b), f"Windows shards {a} and {b} overlap"
assert all((base / "output" / p).exists() for p in paths("all")), "paths were not rebased"
PY
check "derived solutions partition projects and rebase paths" 0 "$_rc"

echo "build solutions: only shard test roots and required instrumentation"
for backend in metal-native direct3d11-native vulkan-native; do
  render_shard=render-1
  [ "$backend" != direct3d11-native ] || render_shard=render-4
  for shard in rest "$render_shard"; do
    check "$backend $shard build solution" 0 \
      "$(run build-solution "$backend" "$shard" "$S/Fixture.slnx" "$S/output/build-$backend-$shard.slnx")"
  done
done
for backend in metal-native direct3d11-native vulkan-native; do
  check "$backend projects-1 build solution" 0 \
    "$(run build-solution "$backend" projects-1 "$S/Fixture.slnx" "$S/output/build-$backend-projects-1.slnx")"
done
check "direct3d11-native projects-2 build solution" 0 \
  "$(run build-solution direct3d11-native projects-2 "$S/Fixture.slnx" "$S/output/build-direct3d11-native-projects-2.slnx")"
_rc=0
python3 - "$S" > "$OUTFILE" 2>&1 <<'PYBUILD' || _rc=$?
import pathlib, sys, xml.etree.ElementTree as ET
base = pathlib.Path(sys.argv[1])
def paths(backend, shard):
    return {p.get("Path") for p in ET.parse(base / "output" / f"build-{backend}-{shard}.slnx").iter("Project")}
render = {"../KhaozEngine.Render.Tests/KhaozEngine.Render.Tests.csproj"}
catalog = {"../KhaozEngine.Catalog.Tests/KhaozEngine.Catalog.Tests.csproj"}
server = {"../KhaozEngine.Server.Tests/KhaozEngine.Server.Tests.csproj"}
editor = {"../KhaozEngine.MapEditor.Tests/KhaozEngine.MapEditor.Tests.csproj"}
named = {f"../{n}/{n}.csproj" for n in
         ("KhaozEngine.MapEditor.Tests", "KhaozEngine.Game.Tests", "KhaozEngine.Movement.Tests")}
for backend in ("metal-native", "direct3d11-native", "vulkan-native"):
    render_shard = "render-4" if backend == "direct3d11-native" else "render-1"
    assert paths(backend, render_shard) == render
    rest = paths(backend, "rest")
    assert "../Lib/Lib.csproj" not in rest, "standalone library roots are unnecessary"
    assert "../A.Tests/A.Tests.csproj" in rest, "new test projects must default to rest"
    assert (render <= rest) == (backend != "metal-native"), "once-per-leg checks need Render.Tests"
assert paths("metal-native", "rest") == {"../A.Tests/A.Tests.csproj"} | (named - editor) | catalog | server
assert paths("metal-native", "projects-1") == editor
assert paths("direct3d11-native", "rest") == {"../A.Tests/A.Tests.csproj"} | (named - editor) | render
assert paths("vulkan-native", "rest") == {"../A.Tests/A.Tests.csproj"} | catalog | server | render
assert paths("direct3d11-native", "projects-1") == catalog
assert paths("direct3d11-native", "projects-2") == editor | server
assert paths("vulkan-native", "projects-1") == named
PYBUILD
check "build roots preserve coverage and instrumentation" 0 "$_rc"
check "an unknown build shard fails" 1 "$(run build-solution metal-native render-3 "$S/Fixture.slnx" "$S/output/no.slnx")"

project_reports() { # mutation, backend. Applied to an otherwise complete software backend
  rm -rf "$TMPROOT/reports"; mkdir -p "$TMPROOT/reports"
  python3 - "$PLAN" "$TMPROOT/reports" "$1" "$2" <<'PY'
import importlib.util, json, sys
spec = importlib.util.spec_from_file_location("plan", sys.argv[1])
plan = importlib.util.module_from_spec(spec)
spec.loader.exec_module(plan)
out, mutation, backend = sys.argv[2:]
one = {"total": 2, "passed": 2, "failed": 0, "skipped": 0, "runs": 1}
if backend == "metal-native":
    editor, world, server, catalog = ["projects-1"], ["rest"], ["rest"], ["rest"]
elif backend == "vulkan-native":
    editor, world, server, catalog = ["projects-1"], ["projects-1"], ["rest"], ["rest"]
else:
    editor, world, server, catalog = ["projects-2"], ["rest"], ["projects-2"], ["projects-1"]
where = {"a.tests": ["rest"], "Fixture.Editor.Tests": editor,
         "KhaozEngine.Game.Tests": world.copy(), "KhaozEngine.Movement.Tests": world.copy(),
         "KhaozEngine.Server.Tests": server, "KhaozEngine.Catalog.Tests": catalog,
         "KhaozEngine.Render.Tests": [name for name, _ in plan.render_slices(backend)]}
moved = "KhaozEngine.Catalog.Tests" if backend == "direct3d11-native" else "Fixture.Editor.Tests"
if mutation == "duplicate":
    where[moved].append("rest")
elif mutation == "missing":
    where[moved] = []
elif mutation == "wrong shard":
    where[moved] = ["rest"]
elif mutation == "new project moved":
    where["a.tests"] = ["projects-1"]
elif mutation == "render moved":
    where["KhaozEngine.Render.Tests"].append("projects-1")
for shard in [name for name in plan.shards(backend) if not name.startswith("render-")] + where["KhaozEngine.Render.Tests"]:
    assemblies = {name: dict(one) for name, shards in where.items() if shard in shards}
    if mutation == "twice on one" and shard == "projects-1":
        assemblies[moved]["runs"] = 2
    json.dump({"backend": backend, "shard": shard, "outcome": "success", "assemblies": assemblies},
              open(f"{out}/{backend}-{shard}.json", "w"))
PY
}
for backend in metal-native direct3d11-native vulkan-native; do
  project_reports none "$backend"
  check "$backend named assemblies once and new assemblies on rest pass" 0 \
    "$(run summarize "$backend" "$TMPROOT/reports" "$S/Fixture.slnx")"
  for mutation in duplicate missing 'wrong shard' 'new project moved' 'render moved' 'twice on one'; do
    project_reports "$mutation" "$backend"
    check "$backend project coverage refuses $mutation" 1 "$(run summarize "$backend" "$TMPROOT/reports" "$S/Fixture.slnx")"
  done
done

echo "build configuration: transitive references must stay in Release"
_rc=0
sh "$here/gpu-shard-build.test.sh" > "$OUTFILE" 2>&1 || _rc=$?
check "the root and transitive references build in Release" 0 "$_rc"

echo "gpu-test-shards.test: $pass passed, $fail failed"
[ "$fail" -eq 0 ]

python3 -B "$here/vulkan-suite-evidence.test.py"
python3 -B "$here/metal-suite-evidence.test.py"
