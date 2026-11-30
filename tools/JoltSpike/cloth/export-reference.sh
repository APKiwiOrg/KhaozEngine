#!/bin/sh
set -eu

case "$#:${3-}" in
    2:|3:--cost-smoke|3:--fallback-host|3:--fallback-host-scoring) ;;
    *)
        printf '%s\n' "Usage: $0 <repo> <output-dir> [--cost-smoke|--fallback-host|--fallback-host-scoring]" >&2
        exit 2
        ;;
esac
repo="$(cd "$1" && pwd -P)"
mkdir -p "$2"
output="$(cd "$2" && pwd -P)"
tool="$(cd "$(dirname "$0")" && pwd -P)"
manifest="$tool/../../../KhaozEngine.Physics.Jolt.Tests/Fixtures/Cloth/reference.json"

umask 077
root=/tmp/khaozengine-m3-jolt-spike
mkdir -p "$root"
work="$(mktemp -d "$root/cloth-export.XXXXXXXX")"
trap 'rm -rf "$work"' EXIT
trap 'exit 1' HUP INT TERM

python3 - "$repo" "$manifest" "$work" <<'PY'
import hashlib
import json
from pathlib import Path
import subprocess
import sys

repo, manifest, work = sys.argv[1:]
work = Path(work)
source = json.loads(Path(manifest).read_text())

def git(*args):
    return subprocess.check_output(["git", "-C", repo, *args])

oracle = source["managedOracleCommit"]
measured = source["measuredReferenceCommit"]
parked = git("rev-parse", source["parkedCommit"] + "^{commit}").decode().strip()
for path, expected in source["fixtureSource"].items():
    actual = git("rev-parse", f"{oracle}:{path}").decode().strip()
    if actual != expected:
        sys.exit(f"Unexpected oracle blob for {path}: {actual}")

extra = [
    "test-shared/PanelDrape.cs", "test-shared/PanelGeometry.cs",
    *("KhaozEngine.Attachments.Tests/" + path for path in (
        "ClothDrapeTests.cs", "ClothDrapeReentryTests.cs", "FlatLipReentry.cs",
        "ClothContactTests.Hull.cs", "ClothContactTests.Sweep.cs")),
    *("KhaozEngine.Render.Tests/Render3D/" + path for path in (
        "HangingPanelDrawRig.PreparationCost.cs", "OutfitDrawTests.cs", "RigidAttachmentAssetTests.cs",
        "RigidAttachmentTestRig.cs", "SkinnedAttachmentSubmissionTests.cs")),
    "KhaozEngine.Render.Tests/Gpu/FakeGpuDevice.cs", "test-shared/SkinnedAttachmentGlbFixture.cs",
]
receipt = {}
for rev in (oracle, measured, parked):
    rows = {}
    for path in sorted(set(source["fixtureSource"]) | set(extra)):
        identity = subprocess.run(["git", "-C", repo, "rev-parse", "--verify", f"{rev}:{path}"],
                                  capture_output=True, text=True)
        if identity.returncode:
            rows[path] = None
            continue
        blob = identity.stdout.strip()
        data = git("cat-file", "blob", blob)
        rows[path] = {"blob": blob, "sha256": hashlib.sha256(data).hexdigest()}
    receipt[rev] = rows
(work / "sources.json").write_text(json.dumps(receipt))
(work / "revisions").write_text(measured + "\n" + oracle + "\n")
PY

{
    read -r measured
    read -r oracle
} < "$work/revisions"

cost_mode="${3:-}"
fallback_host=false
case "$cost_mode" in
    --fallback-host|--fallback-host-scoring) fallback_host=true ;;
esac
if [ "$cost_mode" = "--cost-smoke" ] || [ "$fallback_host" = true ]; then
    set -- direct
else
    set -- direct sparse
fi
for role do
    revision="$measured"
    define=CLOTH_MEASURED_REVISION
    sparse=0
    if [ "$role" = sparse ]; then
        revision="$oracle"
        define=CLOTH_SPARSE_REVISION
        sparse=1
    fi
    archive="$work/$role-source"
    mkdir -p "$archive" "$work/$role"
    git -C "$repo" archive --format=tar -o "$work/source.tar" "$revision"
    tar -xf "$work/source.tar" -C "$archive"
    rm "$work/source.tar"
    mkdir -p "$archive/local-feed"
    {
        printf '#define %s\n' "$define"
        cat "$tool/ClothReferenceExport.cs"
    } > "$archive/KhaozEngine.Render.Tests/Render3D/ClothReferenceExport.cs"
    if [ "$fallback_host" = true ]; then
        {
            if [ "$cost_mode" = "--fallback-host" ]; then
                printf '%s\n' '#define KHAOZ_PINNED_CLOTH_COST_PROBES'
            fi
            cat "$tool/PinnedFallbackWearer.cs"
        } > "$archive/KhaozEngine.Render.Tests/Render3D/PinnedFallbackWearer.cs"
        if [ "$cost_mode" = "--fallback-host" ]; then
            cp "$tool/PinnedClothCostProbe.cs" "$archive/KhaozEngine.Attachments/"
        fi
    fi
    python3 - "$archive/KhaozEngine.Render.Tests/KhaozEngine.Render.Tests.csproj" "$cost_mode" <<'PYTHON'
from pathlib import Path
import re
import sys

project = Path(sys.argv[1])
root = project.parent
helpers = {
    "OutfitDrawTests": "internal sealed partial class OutfitRig",
    "RigidAttachmentAssetTests": "internal sealed class AttachmentAssetHarness",
    "SkinnedAttachmentSubmissionTests": "internal sealed class MixedAttachmentScene",
}
for name, first_type in helpers.items():
    source = (root / "Render3D" / f"{name}.cs").read_text()
    namespace = "namespace KhaozEngine.Tests.Render3D;"
    header = source[:source.index(namespace) + len(namespace)]
    header = header.replace("using KhaozEngine.TileWorld;\n", "")
    (root / f"{name}.Fixture.cs").write_text(header + "\n\n" + source[source.index(first_type):])

render = [
    "ClothReferenceExport", "HangingPanelDrawRig", "HangingPanelDrawRig.Cloth",
    "HangingClothWearerTests", "RigidAttachmentTestRig",
]
if sys.argv[2] == "--cost-smoke":
    render += ["HangingPanelDrawRig.PreparationCost", "ClothPreparationAdmission",
               "ClothPreparationCostDiagnostics", "ClothPreparationStatistics"]
if sys.argv[2] in ("--fallback-host", "--fallback-host-scoring"):
    render += ["PinnedFallbackWearer", "SwingCostFixture", "LayeredSwingCostOutfit"]
    rig = root / "Render3D" / "HangingPanelDrawRig.cs"
    source = rig.read_text()
    for before, after in (
        ("float clothBlendSeconds = 0)", "float clothBlendSeconds = 0, bool layeredCost = false)"),
        ("outfit = rig.Cache.BindOutfit(bodyRegions, [support, garmentSet]);",
         "outfit = layeredCost ? BuildCostOutfit(support, garmentSet) : rig.Cache.BindOutfit(bodyRegions, [support, garmentSet]);"),
        ("motion = outfit.CreateMotion(null, new ChainSimulationOptions",
         "motion = outfit.CreateMotion(layeredCost ? SwingCostFixture.LoadColliders(rig) : null, new ChainSimulationOptions"),
    ):
        if source.count(before) != 1:
            sys.exit(f"Missing pinned outfit seam in {rig}")
        source = source.replace(before, after)
    rig.write_text(source)
    motion = root.parent / "KhaozEngine.Attachments.Render3D" / "WornMotion.cs"
    source = motion.read_text()
    seam = "    internal IReadOnlyList<ChainLink> RigLinksForTests"
    if source.count(seam) != 1:
        sys.exit("Missing pinned lower chain output")
    motion.write_text(source.replace(seam, "    internal ColliderCapsule CostSegment(ChainSegment segment) => _simulation.ShownSegment(segment);\n" + seam))
if sys.argv[2] == "--fallback-host":
    for area, file, signature, phase in (
        ("Attachments", "ChainRestPlacement.cs", r"private void Place\(", 1),
        ("Attachments", "ChainSegmentContact.cs", r"internal static Vector3 Clear\(", 1),
        ("Attachments", "ChainFirstPassContacts.cs", r"internal ChainCapsuleCandidates Select\(", 1),
        ("Attachments", "ChainSheetContact.cs", r"internal bool ProjectPass\(", 1),
        ("Attachments", "ClothSimulation.cs", r"private ClothStepResult ProjectDisplayCore\(", 1),
        ("Attachments.Render3D", "ClothDetailedSweep.cs", r"internal ClothStepResult Verify\(", 1),
        ("Attachments.Render3D", "WornClothDetail.cs", r"internal ClothStepResult Stage\(", 2),
    ):
        path = root.parent / f"KhaozEngine.{area}" / file
        source, count = re.subn("(" + signature + r"[^{}]*?\n    \{)",
                                lambda match: match[1] + f"\n        using var costPhase = PinnedClothCostProbe.Enter({phase});",
                                path.read_text(), count=1)
        if count != 1:
            sys.exit(f"Missing pinned phase seam in {path}")
        path.write_text(source)
shared = ["SkinnedAttachmentGlbFixture", "HangingPanelFixture", "HangingPanelCut", "PanelDrape", "PanelGeometry"]
attachments = ["ClothDrapeFixture", "FlatLipReentry"]
sources = [
    *[f"Render3D/{name}.cs" for name in render],
    *[f"../test-shared/{name}.cs" for name in shared],
    *[f"../KhaozEngine.Attachments.Tests/{name}.cs" for name in attachments],
    "Gpu/FakeGpuDevice.cs", "*.Fixture.cs",
]
refs = ["Attachments", "Attachments.Render3D", "Diagnostics", "Gpu", "Imaging", "Primitives", "Render3D", "Simulation"]
packages = ["Microsoft.NET.Test.Sdk", "xunit", "xunit.runner.visualstudio", "SharpGLTF.Toolkit"]
project.write_text("""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <IsPackable>false</IsPackable>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
    <AllowUnsafeBlocks>true</AllowUnsafeBlocks>
  </PropertyGroup>
  <ItemGroup>
""" + "".join(f'    <Compile Include="{path}" />\n' for path in sources)
    + "".join(f'    <ProjectReference Include="../KhaozEngine.{name}/KhaozEngine.{name}.csproj" />\n' for name in refs)
    + "".join(f'    <PackageReference Include="{name}" />\n' for name in packages)
    + "  </ItemGroup>\n</Project>\n")
PYTHON
    if [ "$fallback_host" = true ]; then
        if [ "${GITHUB_ACTIONS:-}" = true ] && [ "${RUNNER_ENVIRONMENT:-}" = github-hosted ]; then
            set -- dotnet
        else
            set -- build-slot --heavy --label m3-cloth-fallback-host -- dotnet
        fi
        "$@" build "$archive/KhaozEngine.Render.Tests" -c Release -o "$output" \
            -p:CopyLocalLockFileAssemblies=true -p:ContinuousIntegrationBuild=false \
            -p:EnableSourceLink=false -p:EnableSourceControlManagerQueries=false
        exit 0
    fi
    if [ "$cost_mode" = "--cost-smoke" ]; then
        KE_CLOTH_PREPARATION_SMOKE=1 build-slot --heavy --label m3-cloth-reference-cost-smoke -- \
            dotnet test "$archive/KhaozEngine.Render.Tests" -c Release -p:ContinuousIntegrationBuild=false \
            -p:EnableSourceLink=false -p:EnableSourceControlManagerQueries=false \
            --filter FullyQualifiedName~ClothPreparationCostDiagnostics.Report_close_cloth_preparation_cost \
            --logger 'trx;LogFileName=cost.trx' --results-directory "$work"
        python3 - "$work/cost.trx" "$output/reference-cost-smoke.json" "$measured" <<'PYTHON'
import json
from pathlib import Path
import sys
import xml.etree.ElementTree as ET

report = ET.parse(sys.argv[1])
rows = [json.loads(line.strip()) for node in report.iterfind(".//{*}StdOut")
        for line in (node.text or "").splitlines()
        if line.lstrip().startswith('{"diagnostic":"ClothPreparationCostDiagnostics"')]
if len(rows) != 1 or rows[0]["mode"] != "untimed-smoke" or rows[0]["wearerCount"] != 1:
    raise SystemExit("The reference cost smoke receipt is missing or invalid.")
result = rows[0]
expected = {(144, "cloth"), (144, "simulated-chain-fallback"),
            (60, "cloth"), (60, "simulated-chain-fallback")}
if len(result["rows"]) != len(expected) or {(row["rateHz"], row["tier"]) for row in result["rows"]} != expected:
    raise SystemExit("The reference cost smoke omitted a prescribed case.")
if any(metric is not None for row in result["rows"] for metric in row["timing"].values()):
    raise SystemExit("The reference cost smoke recorded a duration.")
result["sourceCommit"] = sys.argv[3]
Path(sys.argv[2]).write_text(json.dumps(result, indent=2) + "\n")
PYTHON
        exit 0
    fi
    KE_JOLT_CLOTH_EXPORT="$work/$role" KE_JOLT_CLOTH_SPARSE="$sparse" \
        build-slot --heavy --label "m3-cloth-export-$role" -- dotnet test "$archive/KhaozEngine.Render.Tests" \
        -c Release -p:ContinuousIntegrationBuild=false -p:EnableSourceLink=false -p:EnableSourceControlManagerQueries=false \
        --filter FullyQualifiedName~ClothReferenceExport.ExportSyntheticCloth
    rm -rf "$archive"
done

python3 - "$manifest" "$work" "$output" <<'PY'
from array import array
import gzip
import hashlib
import json
from pathlib import Path
import struct
import sys

manifest, work, output = map(Path, sys.argv[1:])
reference = json.loads(manifest.read_text())
reference["sourceReceipt"] = json.loads((work / "sources.json").read_text())
reference["exportedTraces"] = {}
reference["missingPhases"] = [
    "Cost and phase timings were not collected.",
    "Handoff, outfit swaps, rebases, and isolated moving lower-segment, hull and fold regressions are separate from this drape replay.",
]
geometry = reference["geometryFixture"]
output_packet = work / "portable-inputs.bin"

def hashed(data):
    return hashlib.sha256(data).hexdigest()

def pack_trace(raw, vertices):
    coordinates = vertices * 3
    header_size = 10
    stride = header_size + coordinates * 4
    if len(raw) % stride:
        sys.exit("Unexpected cloth observation stride.")
    headers = b"".join(raw[i:i + header_size] for i in range(0, len(raw), stride))
    positions = b"".join(raw[i + header_size:i + stride] for i in range(0, len(raw), stride))
    words = array("I", positions)
    if words.itemsize != 4:
        sys.exit("The exporter needs 32-bit unsigned words.")
    if sys.byteorder == "big":
        words.byteswap()
    for i in range(len(words) - 1, coordinates - 1, -1):
        words[i] = (words[i] - words[i - coordinates]) & 0xffffffff
    if sys.byteorder == "big":
        words.byteswap()
    deltas = words.tobytes()
    planes = b"".join(deltas[byte::4] for byte in range(4))
    return gzip.compress(headers + planes, compresslevel=6, mtime=0)

with output_packet.open("wb") as packet:
    packet.write(b"KECLTH01")
    for name in ("flat", "raised"):
        direct = (work / "direct" / f"{name}.input").read_bytes()
        sparse = (work / "sparse" / f"{name}.input").read_bytes()
        if direct != sparse:
            sys.exit(f"Input bytes differ between measured and oracle revisions for {name}.")

        packet.write(struct.pack("<I", len(direct)))
        packet.write(direct)
        row = {"inputSha256": hashed(direct)}
        for role in ("direct", "sparse"):
            identity = json.loads((work / role / f"{name}.identity").read_text())
            if (identity["mesh"] != geometry["garmentMeshSha256"]
                    or identity["definition"] != geometry["garmentDefinitionSha256"]):
                sys.exit(f"Unexpected generated garment digest for {name}/{role}: {identity}.")
            raw = (work / role / f"{name}.trace").read_bytes()
            packed = pack_trace(raw, geometry["detailedVerticesPerFrame"])
            packet.write(struct.pack("<I", len(packed)))
            packet.write(packed)
            row[role + "Sha256"] = hashed(raw)
        reference["exportedTraces"][name] = row

reference["portableInputSha256"] = hashed(output_packet.read_bytes())
(output / "portable-inputs.bin").write_bytes(output_packet.read_bytes())
(output / "reference.json").write_text(json.dumps(reference, indent=2) + "\n")
print(reference["portableInputSha256"])
PY
