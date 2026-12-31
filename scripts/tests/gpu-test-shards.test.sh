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

here=$(CDPATH='' cd -- "$(dirname -- "$0")" && pwd)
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

LEGS='[{"os":"macos-26","backend":"metal-native","fullSuite":"landing"},{"os":"ubuntu-latest","backend":"vulkan-native","fullSuite":"scheduled"},{"leg":"windows-vulkan-native","os":"windows-latest","backend":"vulkan-native","fullSuite":"scheduled"},{"leg":"managed-vulkan-native","os":"ubuntu-latest","backend":"vulkan-native","fullSuite":"weekly","renderer":"managed"}]'

expand() { # event, bake, render filter. Echoes "<matrix entries> <sharded backends>"
  printf '%s' "$LEGS" | EVENT=$1 BAKE=$2 RENDER_FILTER=$3 python3 "$PLAN" expand 2>/dev/null > "$OUTFILE"
  python3 - "$OUTFILE" <<'PY'
import json, sys
lines = dict(line.split("=", 1) for line in open(sys.argv[1]).read().splitlines())
matrix = json.loads(lines["matrix"])["include"]
sharded = json.loads(lines["sharded"])
primaries = [e["leg"] for e in matrix if e["primary"] == "1"]
assert set(primaries) == {e["leg"] for e in matrix} and len(primaries) == len(set(primaries)), "one primary entry per leg"
first = {"metal-landing": "projects-1"}
assert all(e["shard"] in ("", first.get(e["plan"], "rest")) for e in matrix if e["primary"] == "1"), "one shard of a plan is primary"
landing = "(GpuDevice=Required|MacLanding~KhaozEngine.)"
assert all(e["projectFilter"] == (landing if e["plan"] == "metal-landing" else "") for e in matrix), "only a landing leaves tests out"
assert all(e["plan"] in (e["leg"], "metal-landing") for e in matrix) and all(s["plan"] in {e["plan"] for e in matrix} for s in sharded)
print(len(matrix), ",".join(s["leg"] for s in sharded) or "none")
golden_filter = ("(FullyQualifiedName~Golden|FullyQualifiedName~FoliageGpuTests"
                "|FullyQualifiedName=KhaozEngine.Tests.Gpu.BloomGpuTests.Bloom_reads_the_current_frame_before_mip_filtered_downscale)"
                "&Category!=Diagnostic")
full_filter = "Category!=LiveSocket&Category!=Diagnostic"
def full(e):
    return e["testFilter"] == full_filter
print(",".join(sorted({e["leg"] for e in matrix if full(e)})) or "none",
      ",".join(sorted({e["leg"] for e in matrix if e.get("testFilter") == golden_filter})) or "none",
      len(json.loads(lines["sync"])))
PY
}

echo "expand: which triggers shard which legs"
# Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/1910
all='managed-vulkan-native,metal-native,vulkan-native,windows-vulkan-native'
landing='metal-native,vulkan-native,windows-vulkan-native'
scheduled='vulkan-native,windows-vulkan-native'
check "push keeps Metal's full suite on one job" "3 none
metal-native $scheduled 0" "$(expand push false '')"
check "pull request runs only goldens" "3 none
none $landing 0" "$(expand pull_request false '')"
check "merge group shards Metal only" "5 metal-native
metal-native $scheduled 0" "$(expand merge_group false '')"
check "dispatch shards every leg" "40 metal-native,vulkan-native,windows-vulkan-native,managed-vulkan-native
$all none 1" "$(expand workflow_dispatch false '')"
check "the schedule adds the eight native renderer parts of each Vulkan leg" "56 metal-native,vulkan-native,windows-vulkan-native,managed-vulkan-native
$all none 1" "$(expand schedule false '')"
check "a bake shards nothing and keeps only the legs that own goldens" "2 none
metal-native,vulkan-native none 0" "$(expand workflow_dispatch true '')"
check "a render filter shards nothing" "4 none
none none 1" "$(expand workflow_dispatch false 'FullyQualifiedName~Golden')"

metal_plans() { # event. Echoes "<plan>/<shard>" of each stock Metal job that is sharded
  printf '%s' "$LEGS" | EVENT=$1 python3 "$PLAN" expand 2>/dev/null | python3 -c 'import json,sys; print(*(e["plan"]+"/"+e["shard"] for e in json.loads(next(l for l in sys.stdin if l.startswith("matrix="))[7:])["include"] if e["backend"] == "metal-native" and e["shard"]))'
}
check "a landing has its own three Metal parts" "metal-landing/projects-1 metal-landing/render-1 metal-landing/render-2" "$(metal_plans merge_group)"
for event in schedule workflow_dispatch; do
  check "$event keeps every ordinary test on a Mac" "metal-native/rest metal-native/projects-1 metal-native/render-1 metal-native/render-2" "$(metal_plans $event)"
done

echo "expand: a dispatch that plans another trigger's jobs"
plan_for() { # event, planned trigger, then NAME=value. Echoes the outputs, or refused
  _event=$1; _trigger=$2; shift 2
  printf '%s' "$LEGS" | env EVENT="$_event" PLAN_FOR="$_trigger" "$@" python3 "$PLAN" expand 2>/dev/null || echo refused
}
for event in pull_request merge_group; do
  check "a dispatch can plan exactly the jobs of $event" "$(plan_for $event '')" "$(plan_for workflow_dispatch $event)"
done
check "a dispatch plans its own jobs by default" "$(plan_for workflow_dispatch '')" "$(plan_for workflow_dispatch workflow_dispatch)"
for choice in BAKE=true RENDERER=both RENDER_FILTER=FullyQualifiedName~X VULKAN_IMPLEMENTATION=both METAL_IMPLEMENTATION=control SHARD=rest; do
  check "a pull request plan refuses $choice" refused "$(plan_for workflow_dispatch pull_request $choice)"
done
check "a dispatch cannot plan the schedule" refused "$(plan_for workflow_dispatch schedule)"
check "a push cannot plan another trigger" refused "$(plan_for push pull_request)"

echo "expand: one shard of a dispatch"
one_shard() { # event, shard. Echoes the jobs and what the run says about whole legs, or refused
  printf '%s' "$LEGS" | EVENT=$1 SHARD=$2 python3 "$PLAN" expand 2>/dev/null > "$OUTFILE" || { echo refused; return; }
  python3 - "$OUTFILE" <<'PY'
import json, sys
lines = dict(line.split("=", 1) for line in open(sys.argv[1]).read().splitlines())
print(*sorted(f'{row["leg"]}/{row["shard"]}' for row in json.loads(lines["matrix"])["include"]),
      lines["sharded"], lines["native-sharded"], lines["sync"])
PY
}
check "a dispatch runs one shard of each leg and answers for none" \
  "managed-vulkan-native/rest metal-native/rest vulkan-native/rest windows-vulkan-native/rest [] [] []" "$(one_shard workflow_dispatch rest)"
check "a dispatch refuses a shard that no leg has" refused "$(one_shard workflow_dispatch render-99)"
for event in schedule push pull_request merge_group; do
  check "$event cannot choose a shard" refused "$(one_shard $event rest)"
done

echo "expand: the stock provider and the Windows legs"
runner_legs=$(printf '%s' "$LEGS" | sed 's/"os":"macos-26"/"os":"macos-26","runner":"macos-26","rid":"osx-arm64"/;s/"os":"windows-latest"/"os":"windows-latest","rid":"win-x64"/g;s/"os":"ubuntu-latest"/"os":"ubuntu-latest","rid":"linux-x64"/g')
providers() { # event, bake. Echoes "<leg> <provider> <receipt>" per leg, then the RIDs that need the gpu domain
  printf '%s' "$runner_legs" | EVENT=$1 BAKE=$2 python3 "$PLAN" expand 2>/dev/null > "$OUTFILE" || { echo refused; return; }
  python3 - "$OUTFILE" <<'PY'
import json, sys
lines = dict(line.split("=", 1) for line in open(sys.argv[1]).read().splitlines())
rows = [row for row in json.loads(lines["matrix"])["include"] + json.loads(lines["sync"]) if not row.get("nativeRenderer")]
assert all(row["providerSuffix"] == (f"-{row['renderer']}-renderer" if row.get("renderer") else "")
           for row in rows), "a stock job keeps its plain name, a pinned renderer names it"
print(*sorted({f'{row["leg"]}:{row["provider"] or "-"}:{"receipt" if row["vulkanEvidence"] or row["metalEvidence"] else "-"}' for row in rows}),
      lines["gpu-rids"], lines["candidate"], lines["metal_candidate"])
PY
}
stock='metal-native:stock:- vulkan-native:stock:- windows-vulkan-native:stock'
for event in pull_request push merge_group; do
  check "$event runs the stock provider from verified libraries" "$stock:- [\"osx-arm64\",\"linux-x64\",\"win-x64\"] false false" "$(providers $event false)"
done
# The native renderer jobs of the schedule bring the candidate libraries.
for event in schedule:true workflow_dispatch:false; do
  check "${event%:*} runs the stock provider, with a receipt on Windows" \
    "managed-vulkan-native:stock:- $stock:receipt [\"osx-arm64\",\"linux-x64\",\"win-x64\"] ${event#*:} ${event#*:}" \
    "$(providers "${event%:*}" false)"
done
check "a bake writes the goldens of the stock provider" \
  'metal-native:stock:- vulkan-native:stock:- ["osx-arm64","linux-x64"] false false' "$(providers workflow_dispatch true)"
for selection in control candidate both; do
  for api in VULKAN METAL; do
    check "a bake refuses the $selection $api provider" refused \
      "$(printf '%s' "$runner_legs" | env EVENT=workflow_dispatch BAKE=true "${api}_IMPLEMENTATION=$selection" python3 "$PLAN" expand 2>/dev/null || echo refused)"
  done
done
windows_leg='[{"leg":"windows-vulkan-native","os":"windows-latest","backend":"vulkan-native","rid":"win-x64","fullSuite":"scheduled"}]'
windows_providers() { # legs input, Vulkan implementation. Echoes the Windows Vulkan leg's providers and job suffixes
  printf '%s' "$windows_leg" \
    | EVENT=workflow_dispatch BAKE=false RENDER_FILTER=FullyQualifiedName~X WANT=$1 VULKAN_IMPLEMENTATION=$2 python3 "$PLAN" expand 2>/dev/null \
    | python3 -c 'import json,sys; print(*(e["provider"]+"/"+e["providerSuffix"] for e in json.loads(next(l for l in sys.stdin if l.startswith("matrix="))[7:])["include"]))'
}
check "both providers run when the leg is picked alone" "control/-control candidate/-candidate" "$(windows_providers windows-vulkan-native both)"
check "the leg can run the control alone" "control/-control" "$(windows_providers windows-vulkan-native control)"
check "a full comparison keeps the Windows leg on the candidate" "candidate/" "$(windows_providers all both)"
for choice in VULKAN_IMPLEMENTATION=both METAL_IMPLEMENTATION=control; do
  check "a dispatch with $choice leaves the managed renderer row out" 0 \
    "$(printf '%s' "$runner_legs" | env EVENT=workflow_dispatch BAKE=false "$choice" python3 "$PLAN" expand 2>/dev/null | grep -c managed-vulkan-native || true)"
done
check "a run that would have no leg is refused" refused \
  "$(printf '%s' "$windows_leg" | EVENT=workflow_dispatch BAKE=true python3 "$PLAN" expand 2>/dev/null || echo refused)"

echo "expand: a Product CI call picks one leg"
PICKED=$TMPROOT/picked
run_picker() { # legs input, event, renderer, bake. Runs the workflow's own leg picker and keeps its outputs in $PICKED
  python3 - "$here/../../.github/workflows/cross-platform-gpu.yml" "$1" "$2" "$3" "$4" "$here/../.." "$PICKED" > "$OUTFILE" 2>&1 <<'PYTHON'
import os, subprocess, sys, textwrap
workflow, legs, event, renderer, bake, root, picked = sys.argv[1:]
text = open(workflow).read()
call = text.split("  workflow_call:\n", 1)[1].split("\n  schedule:", 1)[0]
assert "      legs:\n" in call and "        default: all\n" in call, "the call input defaults to every leg"
step = text.split("      - id: pick\n", 1)[1].split("\n  metal-test-output:", 1)[0]
assert "          WANT: ${{ inputs.legs || (github.event_name == 'schedule' && 'linux') || 'all' }}\n" in step, "the picker reads the call input, and the Sunday run takes only Linux"
script = textwrap.dedent(step.split("        run: |\n", 1)[1])
open(picked, "w").close()
subprocess.run(["bash", "-c", script], cwd=root, check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
               env=dict(os.environ, WANT=legs, EVENT=event, BAKE=bake, RENDER_FILTER="", RENDERER=renderer,
                        METAL_IMPLEMENTATION="stock", VULKAN_IMPLEMENTATION="stock", GITHUB_OUTPUT=picked))
PYTHON
}
called_legs() { # legs input, event. Echoes "<entries> <backends> <sharded> <rids>"
  run_picker "$1" "$2" ordinary false || { cat "$OUTFILE"; return; }
  python3 - "$PICKED" > "$OUTFILE" 2>&1 <<'PYTHON'
import json, sys
lines = dict(line.split("=", 1) for line in open(sys.argv[1]).read().splitlines())
matrix = json.loads(lines["matrix"])["include"]
full = {e["leg"] for e in matrix if e["full"]}
print(len(matrix), ",".join(sorted({e["leg"] for e in matrix})), ",".join(sorted(full)) or "none",
      ",".join(s["leg"] for s in json.loads(lines["sharded"])) or "none", lines["physics-rids"])
PYTHON
  cat "$OUTFILE"
}
check "a reused merge group runs only the three Metal shards of a landing" \
  '3 metal-native metal-native metal-native ["osx-arm64"]' "$(called_legs metal-native merge_group)"
check "every other merge group runs Vulkan on Windows" \
  '5 metal-native,vulkan-native,windows-vulkan-native metal-native metal-native ["osx-arm64","linux-x64","win-x64"]' \
  "$(called_legs all merge_group)"
check "a pull request runs the same three legs" \
  '3 metal-native,vulkan-native,windows-vulkan-native none none ["osx-arm64","linux-x64","win-x64"]' "$(called_legs all pull_request)"
check "a dispatch can pick the Windows Vulkan leg alone" \
  '10 windows-vulkan-native windows-vulkan-native windows-vulkan-native ["win-x64"]' "$(called_legs windows-vulkan-native workflow_dispatch)"
check "the Linux schedule selection keeps both full suites and the native renderer jobs" \
  '34 managed-vulkan-native,vulkan-native managed-vulkan-native,vulkan-native vulkan-native,managed-vulkan-native ["linux-x64"]' \
  "$(called_legs linux schedule)"
check "a dispatch can pick the managed renderer row alone" \
  '13 managed-vulkan-native managed-vulkan-native managed-vulkan-native ["linux-x64"]' "$(called_legs managed-vulkan-native workflow_dispatch)"

echo "the managed renderer row"
managed_row() { # Runs the workflow's own picker for the schedule. Echoes what every job of the row and of the others pins.
  python3 - "$here/../../.github/workflows/cross-platform-gpu.yml" "$here/../.." > "$OUTFILE" 2>&1 <<'PYTHON'
import json, os, subprocess, sys, tempfile, textwrap
workflow, root = sys.argv[1:]
text = open(workflow).read()
step = text.split("      - id: pick\n", 1)[1].split("\n  metal-test-output:", 1)[0]
script = textwrap.dedent(step.split("        run: |\n", 1)[1])
with tempfile.NamedTemporaryFile("r") as output:
    subprocess.run(["bash", "-c", script], cwd=root, check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                   env=dict(os.environ, WANT="all", EVENT="schedule", BAKE="false", RENDER_FILTER="", RENDERER="ordinary",
                            METAL_IMPLEMENTATION="stock", VULKAN_IMPLEMENTATION="stock", GITHUB_OUTPUT=output.name))
    lines = dict(line.split("=", 1) for line in output.read().splitlines())
matrix = json.loads(lines["matrix"])["include"]
row = [e for e in matrix if e["leg"] == "managed-vulkan-native"]
print(*sorted({f'{e.get("renderer")}:{e["vulkanValidation"]}:{e["vulkanDevice"]}:{e["provider"]}:{e["full"]}' for e in row}))
print(sum("renderer" in e for e in matrix) - len(row), "other jobs pin a renderer")
pin = "(!matrix.nativeRenderer && (matrix.provider == 'control' || matrix.provider == 'candidate')) && 'managed' || matrix.renderer || ''"
print("suite step reads the pin" if f"KE_RENDERER: ${{{{ {pin} }}}}" in text else "the pin reaches no test")
PYTHON
  cat "$OUTFILE"
}
check "every job of the row runs the full suite on the pinned managed renderer" "managed:strict:llvmpipe:stock:True
0 other jobs pin a renderer
suite step reads the pin" "$(managed_row)"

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
assert all(row["provider"] == "candidate" for row in native if row["leg"] != "windows-vulkan-native")
jobs = {}
for row in native:
    jobs[row["leg"]] = jobs.get(row["leg"], 0) + 1
print(len(rows) - len(native), ",".join(f"{leg}:{count}" for leg, count in jobs.items()) or "none",
      outputs["candidate"], outputs["metal_candidate"], len(json.loads(outputs["sync"])))
PYTHON
}
check "ordinary uses only the ordinary suite legs" "4 none false false 1" "$(renderer_rows ordinary)"
check "native splits each Vulkan leg into parts, with no ordinary or sync rows" \
  "0 metal-native:1,vulkan-native:8,windows-vulkan-native:8 true true 0" "$(renderer_rows native)"
check "both keeps the ordinary legs and adds the native renderer jobs" \
  "4 metal-native:1,vulkan-native:8,windows-vulkan-native:8 true true 1" "$(renderer_rows both)"
check "the retired managed choice is refused, not run on the default renderer" 1 \
  "$(rc=0; native_matrix managed false "$renderer_legs" || rc=$?; echo "$rc")"
check "native mode refuses bake selection" 1 "$(rc=0; native_matrix native true "$renderer_legs" || rc=$?; echo "$rc")"
no_renderer_legs='[{"leg":"managed-vulkan-native","os":"ubuntu-latest","backend":"vulkan-native","fullSuite":"weekly","renderer":"managed"}]'
check "native mode refuses a selection without a renderer leg" 1 \
  "$(rc=0; native_matrix native false "$no_renderer_legs" || rc=$?; echo "$rc")"

# The Windows entry takes its driver, validation tier, runtime identifier and verified stage from its own fields.
windows_native() { # legs input, renderer, bake. Runs the workflow's own leg picker
  _rc=0
  run_picker "$1" workflow_dispatch "$2" "$3" || { echo refused; return; }
  python3 - "$PICKED" <<'PYTHON'
import json, sys
outputs = dict(line.split("=", 1) for line in open(sys.argv[1]).read().splitlines())
rows = [row for row in json.loads(outputs["matrix"])["include"] if row.get("nativeRenderer")
        and row["leg"] == "windows-vulkan-native"]
if not rows:
    print("none")
    sys.exit()
shards = [row.pop("shard") for row in rows]
assert all(row == rows[0] for row in rows), "the parts of a leg differ only in their shard"
assert rows[0].pop("testFilter"), "the entry keeps the leg's filter"
assert all("windows-vulkan-native" in [entry["leg"] for entry in json.loads(outputs[name])]
           for name in ("native-sharded",)), "the leg has a combined receipt check"
print(",".join(shards), json.dumps(rows[0], sort_keys=True, separators=(",", ":")),
      outputs["physics-rids"].count("win-x64"), outputs["gpu-rids"].count("win-x64"))
PYTHON
}
windows_entry='vulkan-1,vulkan-2,vulkan-3,vulkan-4,vulkan-5,vulkan-6,vulkan-8,vulkan-7 {"backend":"vulkan-native","full":true,"fullSuite":"scheduled","leg":"windows-vulkan-native","metalEvidence":false,"nativeContracts":false,"nativeRenderer":true,"os":"windows-latest","osPrimary":"","plan":"windows-vulkan-native","primary":"","projectFilter":"","provider":"stock","providerSuffix":"-native-renderer","rid":"win-x64","runner":"windows-latest","vulkanDevice":"llvmpipe","vulkanEvidence":false,"vulkanValidation":"strict"} 1 1'
for legs in windows-vulkan-native all; do
  for renderer in native both; do
    check "$legs with renderer=$renderer plans the Windows renderer parts" "$windows_entry" \
      "$(windows_native "$legs" "$renderer" false)"
  done
done
check "an ordinary dispatch has no Windows renderer entry" none "$(windows_native all ordinary false)"
check "a bake has no Windows renderer entry" none "$(windows_native all ordinary true)"

check "Metal has no renderer parts" 1 "$(run native-renderer-filter metal-native vulkan-1)"
check "an unknown renderer part is refused" 1 "$(run native-renderer-filter vulkan-native vulkan-9)"

echo "headless routes"
check "each headless route takes its own plan" \
  'linux-arm64 leg=vulkan-native 14 win-x64 leg=vulkan-headless-windows 16' \
  "$(for rid in linux-arm64 win-x64; do
       python3 "$PLAN" headless-scopes "$rid" | python3 -c 'import json,sys
leg, shards = sys.stdin.read().split()
print(sys.argv[1], leg, len(json.loads(shards.removeprefix("shards="))))' "$rid"
     done | xargs)"
check "a headless route refuses an unknown platform" 1 "$(run headless-scopes linux-x64)"

echo "page heap diagnostic scopes"
check "a diagnostic takes named Vulkan render shards" 'diagnostic=["render-10","render-12"]' \
  "$(python3 "$PLAN" diagnostic-scopes 'render-10, render-12' 2>/dev/null || true)"
check "a diagnostic knows the last slice of the Windows plan" 'diagnostic=["render-13"]' \
  "$(python3 "$PLAN" diagnostic-scopes render-13 2>/dev/null || true)"
check "a diagnostic refuses a shard that is not a Vulkan render slice" 1 "$(run diagnostic-scopes rest)"
check "a diagnostic refuses a repeated shard" 1 "$(run diagnostic-scopes render-10,render-10)"

check_comparison_renderers() {
  rc=0
  python3 -B - "$here" > "$OUTFILE" 2>&1 <<'PYTHON' || rc=$?
import json
from pathlib import Path
import sys

here = Path(sys.argv[1]).resolve()
sys.path.insert(0, str(here))
from packed_gpu_gate_workflows import EXECUTE, Call, Context, Dispatch

root = here.parents[1]
workflows = {path.name: path.read_text() for path in (root / ".github/workflows").glob("*.yml")}
dispatch = Dispatch(workflows, root, {"cross-platform-gpu.yml/legs/pick": EXECUTE})
for inputs in ({}, {"bake": True}, {"renderer": "both", "vulkanImplementation": "both", "metalImplementation": "both"}):
    call = Call(dispatch, "cross-platform-gpu.yml", "workflow_dispatch", inputs)
    suite = next(step for step in call.jobs["gpu-golden"]["steps"] if step.get("id") == "suite")
    for row in call.matrices("gpu-golden"):
        context = Context(call, "gpu-golden", row)
        context.step = suite
        comparison = row["provider"] in ("control", "candidate") and not row.get("nativeRenderer")
        expected = "managed" if comparison else row.get("renderer", "")
        assert context.value(suite["env"].get("KE_RENDERER", "")) == expected, row

for provider in ("stock", "control", "candidate"):
    row = {"provider": provider, "vulkanEvidence": provider != "stock"}
    call = Call(dispatch, "gpu-vulkan-sync.yml", "workflow_call", {"matrix": json.dumps([row])})
    context = Context(call, "sync", row)
    suite = next(step for step in call.jobs["sync"]["steps"] if step.get("id") == "suite")
    context.step = suite
    expected = "" if provider == "stock" else "managed"
    assert context.value(suite["env"].get("KE_RENDERER", "")) == expected, row
PYTHON
  echo "$rc"
}
check "provider comparisons and the managed row draw managed, a bake and other suites keep the default" 0 "$(check_comparison_renderers)"

echo "renderer filters"
check "Vulkan comparison excludes driver fixtures and opt-in renderer rows" \
  '(Category!=Diagnostic)&VulkanFixture!=Required&NativeRendererGpu!=Required' \
  "$(python3 "$PLAN" comparison-filter 'Category!=Diagnostic' 2>/dev/null || true)"
check "the ordinary suite excludes opt-in renderer rows" \
  '(Category!=Diagnostic)&NativeRendererGpu!=Required' \
  "$(python3 "$PLAN" ordinary-filter 'Category!=Diagnostic' 2>/dev/null || true)"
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
    $G.TemporalFollowPhaseGpuTests.The_fine_orthographic_follow_holds_its_bounds_from_every_start_phase_at_Quality
    $G.TemporalFollowPhaseGpuTests.The_display_orthographic_follow_holds_its_bounds_from_every_start_phase_at_Quality
    $G.TemporalFollowPhaseGpuTests.The_fine_orthographic_follow_holds_its_bounds_from_every_start_phase_at_Performance_and_Ultra
    $G.TemporalFollowPhaseGpuTests.The_display_orthographic_follow_holds_its_bounds_from_every_start_phase_at_Performance_and_Ultra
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
for backend in metal-native metal-landing vulkan-native windows-vulkan-native managed-vulkan-native vulkan-headless-windows; do
  check "$backend partitions the listing" 0 "$(run check-render "$backend" "$TMPROOT/list.txt")"
  check "$backend reports 25 methods, none unassigned or doubled" 1 \
    "$(grep -c '^25 Render.Tests methods listed, 0 unassigned, 0 assigned twice$' "$OUTFILE")"
done

partition_fault() {
  _rc=0
  python3 - "$PLAN" "$TMPROOT/list.txt" "$1" > "$OUTFILE" 2>&1 <<'PY' || _rc=$?
import importlib.util, sys

spec = importlib.util.spec_from_file_location("plan", sys.argv[1])
plan = importlib.util.module_from_spec(spec)
spec.loader.exec_module(plan)
backend = plan.METAL_LANDING
partition_terms = plan.partition_terms
phase_method = plan.PHASE + "The_orthographic_follow_holds_its_bounds_from_every_start_phase_at_Native"
new_class = "KhaozEngine.Tests.Render2D.SpriteBatchTests."

if sys.argv[3] == "overlap":
    # Give two slices the same rule, then drop its earlier-slice exclusion from the second filter.
    plan.RENDER_SLICES[backend] = [
        ("projects-1", [("=", phase_method)]), ("render-1", [("=", phase_method)]), ("render-2", []),
    ]

def faulty_terms(slices, index):
    terms = partition_terms(slices, index)
    if sys.argv[3] == "overlap" and index == 1:
        terms.remove("FullyQualifiedName!=" + phase_method)
    if sys.argv[3] == "gap" and index == len(slices) - 1:
        terms.append("FullyQualifiedName!~" + new_class)
    return terms

plan.partition_terms = faulty_terms
plan.cmd_check_render([backend, sys.argv[2]])
PY
  echo "$_rc"
}

check "a rule that admits the same method in two slices fails coverage" 1 "$(partition_fault overlap)"
check "only the duplicated method is counted twice" 1 \
  "$(grep -c '^25 Render.Tests methods listed, 0 unassigned, 1 assigned twice$' "$OUTFILE")"
check "a new class excluded by the catch-all fails coverage" 1 "$(partition_fault gap)"
check "only the new class is unassigned" 1 \
  "$(grep -c '^25 Render.Tests methods listed, 1 unassigned, 0 assigned twice$' "$OUTFILE")"

run check-render vulkan-native "$TMPROOT/list.txt" > /dev/null
check "vulkan render-1 holds the Quality and Performance/Ultra orthographic sweeps with the phase lines" 1 \
  "$(grep -c '^vulkan-native render-1: 5 listed test methods$' "$OUTFILE")"
check "vulkan render-5 holds Native, long hold and perspective follow" 1 "$(grep -c '^vulkan-native render-5: 3 listed test methods$' "$OUTFILE")"
check "vulkan render-6 holds the atmosphere fixture" 1 "$(grep -c '^vulkan-native render-6: 1 listed test methods$' "$OUTFILE")"
check "vulkan render-9 holds cascade and hold cadence" 1 "$(grep -c '^vulkan-native render-9: 2 listed test methods$' "$OUTFILE")"
check "vulkan render-11 holds the phase stop beside its named classes" 1 "$(grep -c '^vulkan-native render-11: 8 listed test methods$' "$OUTFILE")"
check "vulkan no longer dedicates render-2 to cascade culling" 0 "$(grep -c '^vulkan-native render-2:' "$OUTFILE")"
check "vulkan render-12 takes the unnamed classes" 1 "$(grep -c '^vulkan-native render-12: 2 listed test methods$' "$OUTFILE")"
run check-render windows-vulkan-native "$TMPROOT/list.txt" > /dev/null
check "Windows render-1 groups the Quality sweeps, follow camera and ghosting fixtures" 1 \
  "$(grep -c '^windows-vulkan-native render-1: 4 listed test methods$' "$OUTFILE")"
check "Windows render-4 groups the Native/Quality perspective sweep and reset fixture" 1 \
  "$(grep -c '^windows-vulkan-native render-4: 2 listed test methods$' "$OUTFILE")"
run check-render metal-native "$TMPROOT/list.txt" > /dev/null
check "metal projects-1 holds two phase sweeps" 1 "$(grep -c '^metal-native projects-1: 2 listed test methods$' "$OUTFILE")"
check "metal render-1 holds the remaining phase sweeps and the follow classes" 1 "$(grep -c '^metal-native render-1: 17 listed test methods$' "$OUTFILE")"
check "metal render-2 retains the unnamed fixture classes" 1 "$(grep -c '^metal-native render-2: 6 listed test methods$' "$OUTFILE")"
run check-render metal-landing "$TMPROOT/list.txt" > /dev/null
check "the landing fixtures distribute across the three parts" 3 "$(grep -c -E '^metal-landing (projects-1: 7|render-1: 10|render-2: 8) listed' "$OUTFILE")"
run check-render vulkan-headless-windows "$TMPROOT/list.txt" > /dev/null
check "the headless Windows plan gives each detail of a long sweep its own slice" 2 \
  "$(grep -c -E '^vulkan-headless-windows render-(1|2): 1 listed test methods$' "$OUTFILE")"
check "an empty listing is refused" 1 "$(run check-render metal-native /dev/null)"
check "an unknown backend is refused" 1 "$(run filter opengl render-1)"
check "the removed Vulkan cascade slice is refused" 1 "$(run filter vulkan-native render-2)"
check "an unknown slice is refused" 1 "$(run filter metal-native render-3)"
_rc=0
python3 - "$PLAN" > "$OUTFILE" 2>&1 <<'PY' || _rc=$?
import runpy, sys

plan = runpy.run_path(sys.argv[1])
for backend in plan["RENDER_SLICES"]:
    slices = plan["render_slices"](backend)
    last, rules = slices[-1]
    assert not rules, (backend, last)
    expected = [f"FullyQualifiedName!{op}{name}" for _, rules in slices[:-1] for op, name in rules]
    expected.append("FullyQualifiedName!=" + plan["COVERAGE_COST_METHOD"])
    actual = plan["slice_filter"](backend, last)
    assert sorted(actual.split("&")) == sorted(expected), (backend, last, actual)
PY
check "every catch-all negates each earlier rule and the excluded cost method" 0 "$_rc"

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
# The packed gate reads Metal's golden deltas from the render-N shards alone.
goldens = {path.name.split(".")[0] for path in (root / "KhaozEngine.Render.Tests").rglob("*GoldenTests.cs")}
assert goldens and all(plan.test_shard("metal-native", plan.RENDER_ASSEMBLY, f"{plan.GPU}{name}.Row").startswith("render-")
                       for name in goldens)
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
for backend in metal-native metal-landing vulkan-native windows-vulkan-native managed-vulkan-native; do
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
    if shard != "rest":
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
             "KhaozEngine.Server.Tests", "KhaozEngine.MapDoc.Physics.Tests", "KhaozEngine.WorldData.Tests"):
    path = base / name / (name + ".csproj")
    path.parent.mkdir()
    path.write_text('<Project><ItemGroup><PackageReference Include="Microsoft.NET.Test.Sdk" /></ItemGroup></Project>')
    ET.SubElement(solution.getroot(), "Project", Path=f"{name}/{name}.csproj")
sources = {
    "KhaozEngine.MapEditor.Tests/Draws.cs": '    [Collection("Gpu"), GpuFact]\n    public void Draws() { }\n',
    "KhaozEngine.Movement.Tests/Paths.cs": '// [GpuFact]\nclass Paths { const string Why = "a GpuFact and a MacLanding"; }\n',
    "KhaozEngine.Catalog.Tests/Files.cs": '[Trait("MacLanding", "Lib")]\npublic class Files { }\n',
    "KhaozEngine.Server.Tests/MacLanding.cs": '[assembly: AssemblyTrait("MacLanding", "Lib")]\n',
    "KhaozEngine.Render.Tests/Scene.cs": "    [GpuTheory]\n    public void Scene() { }\n",
    "Lib/Folder.cs": "if (OperatingSystem.IsMacOS()) return;\n",
}
for name, text in sources.items():
    (base / name).write_text(text)
solution.write(base / "Fixture.slnx")
(base / "output").mkdir()
PY
git -C "$S" init -q
git -C "$S" add .
check "rest solution excludes Render.Tests and the named projects" 0 \
  "$(run solution vulkan-native rest "$S/Fixture.slnx" "$S/output/rest.slnx")"
check "the named project solution is generated" 0 \
  "$(run solution vulkan-native projects-1 "$S/Fixture.slnx" "$S/output/projects.slnx")"
# #1897: The wire suite must not compete with another assembly on the hosted Metal runner.
for shard in projects-1 ''; do
  for stage in alone others; do
    check "Metal '$shard' $stage solution is generated" 0 \
      "$(run solution metal-native "$shard" "$S/Fixture.slnx" "$S/output/metal-$shard-$stage.slnx" --$stage)"
  done
  check "Metal '$shard' refuses one solution for MapEditor and other projects" 1 \
    "$(run solution metal-native "$shard" "$S/Fixture.slnx" "$S/output/invalid.slnx")"
done
check "Metal rest excludes the named projects and Render.Tests" 0 \
  "$(run solution metal-native rest "$S/Fixture.slnx" "$S/output/metal-rest.slnx")"
check "a shard without a project that runs alone has no stages" 1 \
  "$(run solution metal-native rest "$S/Fixture.slnx" "$S/output/invalid.slnx" --others)"
for stage in alone others; do
  check "a landing's $stage solution is generated" 0 \
    "$(run solution metal-landing projects-1 "$S/Fixture.slnx" "$S/output/landing-$stage.slnx" --$stage)"
done
check "a landing has no rest" 1 "$(run solution metal-landing rest "$S/Fixture.slnx" "$S/output/invalid.slnx")"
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
game, movement, physics, world = ({f"../KhaozEngine.{name}.Tests/KhaozEngine.{name}.Tests.csproj"}
                                  for name in ("Game", "Movement", "MapDoc.Physics", "WorldData"))
assert paths("rest") == rest | catalog | server | physics | world, paths("rest")
assert paths("projects") == editor | game | movement, paths("projects")
moved = movement | physics | world
assert paths("metal-projects-1-alone") == paths("metal--alone") == editor
assert paths("metal-projects-1-others") == moved, paths("metal-projects-1-others")
assert paths("metal-rest") == rest | game | catalog | server, paths("metal-rest")
assert paths("metal--others") == paths("metal-rest") | moved | render, paths("metal--others")
assert paths("landing-alone") == editor and paths("landing-others") == catalog | server, paths("landing-others")
assert not paths("rest") & paths("projects"), "project shards overlap"
assert all((base / "output" / p).exists() for p in paths("rest")), "paths were not rebased"
PY
check "derived solutions partition projects and rebase paths" 0 "$_rc"

echo "build solutions: only shard test roots and required instrumentation"
for backend in metal-native vulkan-native; do
  for shard in rest render-1; do
    check "$backend $shard build solution" 0 \
      "$(run build-solution "$backend" "$shard" "$S/Fixture.slnx" "$S/output/build-$backend-$shard.slnx")"
  done
done
for backend in metal-native vulkan-native; do
  check "$backend projects-1 build solution" 0 \
    "$(run build-solution "$backend" projects-1 "$S/Fixture.slnx" "$S/output/build-$backend-projects-1.slnx")"
done
for shard in projects-1 render-1; do
  check "metal-landing $shard build solution" 0 \
    "$(run build-solution metal-landing "$shard" "$S/Fixture.slnx" "$S/output/build-metal-landing-$shard.slnx")"
done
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
game, movement, physics, world = ({f"../KhaozEngine.{name}.Tests/KhaozEngine.{name}.Tests.csproj"}
                                  for name in ("Game", "Movement", "MapDoc.Physics", "WorldData"))
for backend in ("metal-native", "vulkan-native"):
    assert paths(backend, "render-1") == render
    rest = paths(backend, "rest")
    assert "../Lib/Lib.csproj" not in rest, "standalone library roots are unnecessary"
    assert "../A.Tests/A.Tests.csproj" in rest, "new test projects must default to rest"
    assert (render <= rest) == (backend == "vulkan-native"), "only the Linux Vulkan checks need Render.Tests"
assert paths("metal-native", "rest") == {"../A.Tests/A.Tests.csproj"} | game | catalog | server
assert paths("metal-native", "projects-1") == editor | movement | physics | world | render
assert paths("vulkan-native", "rest") == {"../A.Tests/A.Tests.csproj"} | catalog | server | physics | world | render
assert paths("vulkan-native", "projects-1") == editor | game | movement
assert paths("metal-landing", "projects-1") == editor | catalog | server | render
assert paths("metal-landing", "render-1") == render
PYBUILD
check "build roots preserve coverage and instrumentation" 0 "$_rc"
check "an unknown build shard fails" 1 "$(run build-solution metal-native render-3 "$S/Fixture.slnx" "$S/output/no.slnx")"


_rc=0
python3 -B - "$S" "$here/../metal-test-output.py" > "$OUTFILE" 2>&1 <<'PYMETAL' || _rc=$?
import os, pathlib, runpy, subprocess, sys, tarfile, xml.etree.ElementTree as ET
from unittest.mock import patch

base, script = map(lambda item: pathlib.Path(item).resolve(), sys.argv[1:])
os.chdir(base)
solution = ET.parse("Fixture.slnx")
canary = pathlib.Path("KhaozEngine.Physics.Jolt.Tests/KhaozEngine.Physics.Jolt.Tests.csproj")
canary.parent.mkdir()
canary.write_text('<Project><ItemGroup><PackageReference Include="Microsoft.NET.Test.Sdk" /></ItemGroup></Project>')
ET.SubElement(solution.getroot(), "Project", Path=str(canary))
solution.write("KhaozEngine.slnx")
subprocess.run(["git", "add", "KhaozEngine.slnx", canary], check=True)
subprocess.run(["git", "-c", "user.name=Test", "-c", "user.email=test@example.invalid", "-c",
                "core.hooksPath=/dev/null", "commit", "-qm", "Metal workspace"], check=True)
tree = subprocess.check_output(["git", "rev-parse", "HEAD^{tree}"])
output = runpy.run_path(str(script))
manifest = output["shard_projects"]
plan = runpy.run_path(str(script.with_name("gpu-test-shards.py")))
assembled = set()
run = subprocess.run

def assembly_name(project):
    return "Fixture.Editor.Tests" if project.parent.name == "KhaozEngine.MapEditor.Tests" else project.stem

def build_stub(command, **kwargs):
    if command[:2] != ["sh", "scripts/build-release-tests.sh"]:
        return run(command, **kwargs)
    target = command[2]
    assert target.name == "gpu-build.slnx", "Render.Tests must keep its derived-solution behavior"
    for project in manifest(target):
        assembled.add(project.relative_to(base))
        folder = project.parent / "bin/Release/net10.0"
        for rid in ("osx-arm64", "linux-x64", "win-x64", "unix"):
            native = folder / "runtimes" / rid
            native.mkdir(parents=True, exist_ok=True)
            (native / "asset").write_text(rid)
        (folder / f"{assembly_name(project)}.dll").touch()

# Simulate the compile at the runner path and build and read the real archives.
with (patch.dict(output["build"].__globals__, MAC_WORKSPACE=base),
      patch.dict(os.environ, COPYFILE_DISABLE="1"), patch.object(subprocess, "run", build_stub)):
    built = {}
    for name in ("metal-native", "metal-landing"):
        assembled.clear()
        output["build"](name, base / "archives" / name)
        built[name] = set(assembled)
names_of = {"metal-native": {"render", "rest", "projects-1"}, "metal-landing": {"render", "projects-1"}}
for name, expected in names_of.items():
    directory = base / "archives" / name
    assert {path.name for path in directory.iterdir()} == {"tree.txt", *(f"{part}.tar.zst" for part in expected)}, name
    assert (directory / "tree.txt").read_bytes() == tree, name
union = {name: set() for name in built}
for name, shard in ((name, shard) for name in built for shard in plan["shards"](name)):
    artifact = "render" if shard.startswith("render-") else shard
    target = base / "output" / f"metal-original-{shard}.slnx"
    run([sys.executable, str(script.with_name("gpu-test-shards.py")), "build-solution",
         name, shard, "KhaozEngine.slnx", target], check=True)
    projects = {project.relative_to(base) for project in manifest(target)}
    union[name] |= projects | ({canary} if name == "metal-landing" else set())
    expected = projects | {canary}
    assert (pathlib.Path(plan["RENDER_PROJECT"]) in projects) == (shard != "rest"), shard
    archive = base / "archives" / name / f"{artifact}.tar.zst"
    with subprocess.Popen(["zstd", "--long=27", "-dc", archive], stdout=subprocess.PIPE) as stream:
        with tarfile.open(fileobj=stream.stdout, mode="r|") as contents:
            files = {pathlib.Path(member.name) for member in contents if member.isfile()}
        assert stream.wait() == 0
    test_dlls = {project.parent / "bin/Release/net10.0" / f"{assembly_name(project)}.dll" for project in expected}
    expected_files = test_dlls | {
        path.parent / "runtimes" / rid / "asset" for path in test_dlls for rid in ("osx-arm64", "unix")
    }
    assert files == expected_files, (name, shard, sorted(expected_files - files), sorted(files - expected_files))
assert built == union, (built, union)

wrong = run([sys.executable, str(script), "check-workspace"], capture_output=True, text=True)
canonical = subprocess.check_output([sys.executable, str(script), "workspace"], text=True).strip()
assert wrong.returncode == 1 and canonical in wrong.stderr and str(base) in wrong.stderr
PYMETAL
check "Metal archives cover both plans and reject a mismatched workspace" 0 "$_rc"

project_reports() { # mutation, backend. Applied to an otherwise complete software backend
  rm -rf "$TMPROOT/reports"; mkdir -p "$TMPROOT/reports"
  python3 - "$PLAN" "$TMPROOT/reports" "$1" "$2" <<'PY'
import importlib.util, json, sys
spec = importlib.util.spec_from_file_location("plan", sys.argv[1])
plan = importlib.util.module_from_spec(spec)
spec.loader.exec_module(plan)
out, mutation, backend = sys.argv[2:]
one = {"total": 2, "passed": 2, "failed": 0, "skipped": 0, "runs": 1}
rest = [] if backend == "metal-landing" else ["rest"]
if backend.startswith("metal-"):
    game, world = rest, ["projects-1"] if rest else []
else:
    game, world = ["projects-1"], ["rest"]
where = {"a.tests": rest, "Fixture.Editor.Tests": ["projects-1"],
         "KhaozEngine.Game.Tests": game, "KhaozEngine.Movement.Tests": ["projects-1"] if rest else [],
         "KhaozEngine.MapDoc.Physics.Tests": world, "KhaozEngine.WorldData.Tests": world,
         "KhaozEngine.Server.Tests": rest or ["projects-1"], "KhaozEngine.Catalog.Tests": rest or ["projects-1"],
         "KhaozEngine.Render.Tests": [name for name, _ in plan.render_slices(backend)]}
moved = "Fixture.Editor.Tests"
if mutation == "duplicate":
    where[moved].append("render-1")
elif mutation == "missing":
    where[moved] = []
elif mutation == "covering project missing":
    where["KhaozEngine.Catalog.Tests"] = []
elif mutation == "wrong shard":
    where[moved] = ["render-1"]
elif mutation == "new project moved":
    where["a.tests"] = ["projects-1"]
elif mutation == "render moved":
    where["KhaozEngine.Render.Tests"].append("rest" if rest else "projects-2")
elif mutation == "slice missing":
    where["KhaozEngine.Render.Tests"].pop(0)
lost = {"part missing": "render-2"}.get(mutation)
for shard in [*plan.shards(backend), *(["projects-2"] if mutation == "render moved" and not rest else [])]:
    if shard == lost:
        continue
    assemblies = {name: dict(one) for name, shards in where.items() if shard in shards}
    if mutation == "twice on one" and shard == "projects-1":
        assemblies[moved]["runs"] = 2
    outcome = "failure" if mutation == "part red" and shard == "render-1" else "success"
    json.dump({"backend": backend, "shard": shard, "outcome": outcome, "assemblies": assemblies},
              open(f"{out}/{backend}-{shard}.json", "w"))
PY
}
for backend in metal-native vulkan-native; do
  project_reports none "$backend"
  check "$backend named assemblies once and new assemblies on rest pass" 0 \
    "$(run summarize "$backend" "$TMPROOT/reports" "$S/Fixture.slnx")"
  for mutation in duplicate missing 'wrong shard' 'new project moved' 'render moved' 'slice missing' 'twice on one'; do
    project_reports "$mutation" "$backend"
    check "$backend project coverage refuses $mutation" 1 "$(run summarize "$backend" "$TMPROOT/reports" "$S/Fixture.slnx")"
  done
done

project_reports none metal-landing
check "a landing passes without the ordinary projects" 0 "$(run summarize metal-landing "$TMPROOT/reports" "$S/Fixture.slnx")"
check "the summary of a landing names no project that it leaves out" 0 "$(grep -c 'A.Tests\|Movement' "$OUTFILE")"
check "the reports of a landing do not pass for the whole suite" 1 "$(run summarize metal-native "$TMPROOT/reports" "$S/Fixture.slnx")"
for mutation in duplicate missing 'covering project missing' 'wrong shard' 'render moved' 'slice missing' 'twice on one' 'part missing' 'part red'; do
  project_reports "$mutation" metal-landing
  check "a landing refuses $mutation" 1 "$(run summarize metal-landing "$TMPROOT/reports" "$S/Fixture.slnx")"
done
project_reports none metal-landing
printf '    [GpuTheory]\n    public void Draws() { }\n' >> "$S/KhaozEngine.Movement.Tests/Paths.cs"
check "a project with its first test that draws has to run in a landing" 1 "$(run summarize metal-landing "$TMPROOT/reports" "$S/Fixture.slnx")"
git -C "$S" checkout -q -- KhaozEngine.Movement.Tests/Paths.cs

echo "check-mac-tests: shipped code for macOS needs a test on the Mac of a landing"
mkdir -p "$S/.github"
printf '# render: Gone/**\nsql: Lib/**\nrender: Lib/** tools/Other/**\n' > "$S/.github/ci-scope.txt"
check_mac_tests() { # solution. Echoes the exit code
  _rc=0
  python3 -B "$here/../check-mac-tests.py" "$1" > "$OUTFILE" 2>&1 || _rc=$?
  echo "$_rc"
}
mac_code() { # text of Lib/Folder.cs, who covers it, then the text of a comment. Echoes the exit code
  printf '%s\n' "$1" > "$S/Lib/Folder.cs"
  printf '[assembly: AssemblyTrait("MacLanding", "%s")]\n' "$2" > "$S/KhaozEngine.Server.Tests/MacLanding.cs"
  printf '[Trait("MacLanding", "%s")]\npublic class Files { }\n' "$2" > "$S/KhaozEngine.Catalog.Tests/Files.cs"
  check_mac_tests "$S/Fixture.slnx"
}
check "covered macOS code passes" 0 "$(mac_code 'if (OperatingSystem.IsMacOS()) return;' Lib)"
check "macOS code that no test covers fails" 1 "$(mac_code 'if (OperatingSystem.IsMacOS()) return;' KhaozEngine.Render.Tests)"
check "the failure names the file" 1 "$(grep -c 'Lib/Folder.cs has code for macOS' "$OUTFILE")"
mkdir -p "$S/tools/Other" "$S/tools/Deep.Tests"
printf '<Project />\n' > "$S/tools/Other/Other.csproj"
cp "$S/A.Tests/A.Tests.csproj" "$S/tools/Deep.Tests/Deep.Tests.csproj"
printf '    [GpuFact]\n' > "$S/tools/Deep.Tests/Draws.cs"
sed 's|<Project Path="Lib/Lib.csproj" />|&<Project Path="tools/Other/Other.csproj" /><Project Path="tools/Deep.Tests/Deep.Tests.csproj" />|' \
  "$S/Fixture.slnx" > "$S/Other.slnx"
other_code() { # text of a file in the other project
  printf '%s\n' "$1" > "$S/tools/Other/Code.cs"
  git -C "$S" add .
  check_mac_tests "$S/Other.slnx"
}
mac_code 'return;' Lib > /dev/null
for code in 'if (OperatingSystem.IsMacOS()) return;' 'os == OSPlatform.OSX' '[SupportedOSPlatform("macos")]' '[DllImport("libSystem.dylib")]' 'Font("/System/Library/Fonts")'; do
  check "a new project with $code fails" 1 "$(other_code "$code")"
done
check "a comment about macOS needs no test" 0 "$(other_code '    // OperatingSystem.IsMacOS() is never asked here.')"
run solution metal-landing projects-1 "$S/Other.slnx" "$S/output/deep.slnx" --others > /dev/null
check "a project below another folder is found too" 1 "$(grep -c 'tools/Deep.Tests/Deep.Tests.csproj' "$S/output/deep.slnx")"
check "a trait that names no shipped project fails" 1 "$(mac_code 'return;' KhaozEngine.Gone)"
for scope in '# render: Lib/**' 'sql: Lib/**' 'render: Library/**'; do
  printf '%s\n' "$scope" > "$S/.github/ci-scope.txt"
  check "a trait for a project that starts no Metal job fails with $scope" 1 "$(mac_code 'return;' Lib)"
done
printf 'full: Lib/**\n' > "$S/.github/ci-scope.txt"
check "a project that selects every route starts the Metal jobs" 0 "$(mac_code 'return;' Lib)"

echo "build configuration: transitive references must stay in Release"
_rc=0
sh "$here/gpu-shard-build.test.sh" > "$OUTFILE" 2>&1 || _rc=$?
check "the root and transitive references build in Release" 0 "$_rc"

echo "gpu-test-shards.test: $pass passed, $fail failed"
[ "$fail" -eq 0 ]

python3 -B "$here/vulkan-suite-evidence.test.py"
python3 -B "$here/metal-suite-evidence.test.py"
python3 -B "$here/native-renderer-leg.test.py"
