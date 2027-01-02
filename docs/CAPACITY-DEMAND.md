# Evaluated capacity demand

`KhaozEngine.Diagnostics.CapacityDemandDiagnostics.Observe(Action<CapacityDemand>)` subscribes to
count-only evaluated demand. Dispose the returned subscription when the measurement finishes.
The callback receives a value record directly, without reflection or a logging sink. It runs on the
evaluating thread, including preparation workers, so a shared collector must synchronize its storage.
Keep a high water per key instead of retaining every event from a large world.

```csharp
using var observation = CapacityDemandDiagnostics.Observe(demand =>
{
    collector.Record(demand);
});
```

Each event names its site and limit and carries current demand, proposed increment, requested total,
allowance and refusal predicate. An allowance can be an effective remaining view or an original profile
allowance when the gate carries origin provenance. Numeric admission identities
are stable within the process for the lifetime of the counter owner. Operation, parent operation and root operation
identities distinguish nested acquisitions, cluster cells and windows. They are diagnostic identities,
not hashes, document keys or content. The stream never publishes authored identifiers, source bytes,
geometry, assets or mutable admission objects.

`FinalInventory` samples retained preparation inventory after successful publication.
`Inventory` counts an attempted retained set, `Transient` counts simultaneous live storage or a temporary peak,
and `Cumulative` counts work spent across the admission. A snapshot gate reports `0 + total`.
An incremental gate reports `current + increment`. A byte view reports its effective allowance,
including reused or already retained storage. Counts wider than decimal saturate at `decimal.MaxValue` and set `Saturated`, so they remain explicit lower bounds.
An inventory attempt is not a promise that the enclosing
operation completed or retained its output. Group by admission, site, effective limit and operation
when computing maxima. Summing all events double-counts probes, shared views and repeated checks.

Every gate whose effective allowance is a remainder (`limit - consumed`) or a minimum of several limits
publishes one event for each originating profile field instead of the derived value. Each origin event carries
that field's name, its consumed baseline plus this gate's demand, and its original ceiling, and compares its
own requested total. A refusal at one origin does not mark a larger origin refused. Collectors grouping by
`LimitName` recover each profile field's full demand without decoding a site name or adding a consumed
remainder themselves. The effective admission predicate remains unchanged.

Derived limit copies carry their provenance inside the engine. The internal `CapacityDemandDiagnostics.Derive`,
`Origins` and `Inherit` record, flatten and copy the originating fields of a derived allowance, and only
`KhaozEngine.MapDoc`, `KhaozEngine.MapDoc.Render3D` and, for synthetic provenance rows, `KhaozEngine.MapDoc.Tests`
have friend access to them, so no caller can attach
provenance to an engine-held record or change another collector's stream. A gate passes the derived object as
`allowanceSource`. An origin's `Scale` converts one derived unit into its own units, so a gate demand `d` is
reported as `Consumed + Scale * d`. Provenance is recorded only while an observer is subscribed, so subscribe
before the build you measure. The fixed `MaxFoliageClearanceWork` allowance is 1,048,576 cumulative units per foliage evaluation call.
In a cold mask search or a door search with targeted doors, the query charges 1 plus the number of prepared
rows divided by 64, rounded down. Each reached row whose bounds meet the tested point costs one unit.
Each compatible target lookup costs 32 units, including a lookup answered by the previous result at that point.
Rows after a blocking answer make no charge. Area queries share this allowance across chunks.
A refusal reports the first unit beyond the allowance.

The engine's derived allowances are:

- A foliage input's query cap intersects the scope's `MapQueryLimits` and its refinement field by field.
  Both profiles report at every query and refinement gate unless they hold the same value.
- A point membership context reports `MaxInspectedFaces` as prism vertices plus context faces, and its
  patch ceiling as `MaxCandidatePatches` and, when declared, the refinement `MaxContextPatches`.
  A foliage support context reports only the acquisition's `MaxCandidatePatches`, the ceiling it enforces.
- A native foliage chunk copy reports `MaxPrepareScopes` with the scene's `MaxPatchScopes`, `MaxFaces` with
  `MaxPreparedFaces` and the remaining preparation bytes at 2560 bytes per face, `MaxQuerySamples` with
  the samples of earlier chunks, and `MaxQueryRetainedBytes` with the remaining preparation bytes.
  The render cache copy adds the bytes it already retains against the aggregate `MaxQueryRetainedBytes`.
- A comparison's chunk face ceiling reports `MaxComparisonRetainedBytes` at 1280 bytes per face.
- Remaining preparation bytes report the root ledger's origins and every open window, such as
  `MaxPlanBytes`. A residency build's root reports both `MaxPreparedBytes` and `MaxQueuedBytes`.
  Its share of `MaxPlanBytes` per window never binds first, because the build charges only inside windows
  and each window reports `MaxPlanBytes` itself. Root and window demand events count required bytes,
  while live peak counters include reclaimable workspace for as long as it is held.
- A residency build reports `MaxResidentCpuBytes` at actual lease growth, including decode allocations.
  It reports the resident charge already held and the growth, which can include up to 4,095 bytes of padding. A refusal
  reports the exact need. Required growth can reclaim optional workspace. Source admission and build growth trim idle inputs before reporting a refusal. The build returns
  surplus credit between windows. A build that fits can continue to publication or report a later limit.
  A window that keeps its accepted plan does no preparation. Its payload remains resident, and its new
  epoch binding charges resident CPU separately. Queue demand still reports the queued byte allowances.
- A native decode peak reports the remaining preparation bytes and a declared `MaxPeakBytes` at decoder,
  scratch and bounded image gates. Decode with a separate resident allowance also reports that allowance as
  `MaxResidentCpuBytes` with the residency bytes already held.
- A selected asset set's later pieces report the admitted parts and bytes against `MaxParts` and
  `MaxDecodedBytes`. Refusals use the selected-set allowance identity.
- A metadata token window clamped to one array reports `MaxMetadataBytes` and `Int32.MaxValue`.
- The capture rule index and per-placement tag and match scratch are outside `MaxMetadataBytes`.
- Instance and chunk retention minima report `MaxSamples` and `MaxQuerySamples` separately.

The support grid's cell ceiling is `4 * MaxFaces + 64`, so a grid of `cells` needs
`f = max(0, ceil((cells - 64) / 4))` faces. Each `MaxFaces` origin reports that face demand in its own field's
units, as `Consumed` plus `Scale * f` against its own ceiling, and refuses exactly when the gate does.

The diagnostic returns the original predicate unchanged. It does not reserve, refund, retry, continue,
raise an allowance or materialize rejected work. Observer exceptions are isolated from the engine.
Without an observer, checks and operation scopes allocate no extra storage. Observed calls may allocate
identities, scope frames and collector storage. Collect outside allocation measurements.

For profile sizing, first supply permissive explicit limits, then observe a complete representative
build. A refusal reports the evaluated attempted amount and stops the run. It cannot reveal work beyond that
refusal. Observation makes native foliage select support at each point, so a workspace refusal can stop an
observed run at the same gate as an unobserved one or earlier. Queue and per-update limits also expose probes
and throttles, so an exceeded gate can mean deferred work or eviction rather than a failed scene.

## Limit sites

The same scalar can bound several different sets. These are separate sizing observations.
Derived and context sites report original profile allowances and consumed baselines.
The source contract below also lists helper expressions whose runtime limit names come from callers.

`MaxTerrainFeatherEdgeChecks` charges each feather sample's complete candidate count before
measuring distances. The candidate count is the size of its index cell or the full outline when
no cell index is available. The counter spans all parts in the terrain preparation.

Water footprint containment charges a visit before each indexed piece-bounds node. The remaining
candidate sweep and exact intersections use the same cumulative `MaxPairChecks` allowance.

`MaxPrismPeerChecks` charges each distinct overlapping peer pair before checking whether
the owners are the same or one is an ancestor. A separate charge to `MaxPairChecks` applies
only when the pair reaches an exact comparison. The peer pass admits the ancestry table
as workspace and resolves each owner chain on first use. Native and managed
coverage check the second owner's ancestry before the first owner's ancestry.

`MaxPrismFragmentWork` counts one step for every fragment bounds comparison. Before clipping an
overlapping fragment, it additionally counts the number of clip edges times the maximum vertex
count during the cut. This is cumulative across a strict room coverage pass. Native strict roof
preparation reports this same work refusal when its fragment pass reaches the ceiling. Equal canonical
footprint cells can share refinement while each authored occurrence retains its original
piece checks. An optional refinement cache lives only through the footprint pass.

`MaxOccupiedClipWork` charges one evaluation per corner plus the initial closing corner before each
half-plane pass of a polygon intersection or difference. The charge applies when the starting subject
corner count times the cutter edge count exceeds 128. One pair check covers cuts at or below that
product. Strict coverage shares this counter with its occupied partition. Occupied water has one counter
for each occupied partition it builds. Uncovered-fragment subtraction has its own
`MaxPrismFragmentWork` charge.
Native strict roof and occupied water return typed clip-budget refusals.

| Limit | Evaluated sites |
| --- | --- |
| `Array.MaxLength` | `MapRenderExtentValidator` |
| `Int32.MaxValue` | `MapSceneMetadataReader (clamped token window origin)` |
| `MaxActiveWindows` | `MapRenderResidency` |
| `MaxAppliesPerUpdate` | `MapRenderResidency` |
| `MaxBindings` | `MapPrefabPreflight` |
| `MaxBoundCells` | `MapWaterWorkBudget` |
| `MaxBoundFaces` | `MapWaterWorkBudget` |
| `MaxCandidatePatches` | `MapBoundAcquisition`, `MapBoundPreparation (query-derived context allowance)`, `MapComposedSurfaceSource`, `MapDocumentSurfaceSource`, `MapEffectiveAcquisition`, `MapEffectiveSurfaceSource`, `MapFoliageCandidateSupport (via bound preparation)`, `MapScopedAcquisition`, `MapSpaceMembershipScratch`, `MapSurfaceQuery`, `MapSurfaceSessionState` |
| `MaxCandidates` | `MapFoliageDistribution`, `MapFoliageGenerationAdmission`, `MapFoliageInstanceDistribution` |
| `MaxCaptureLights` | `MapCaptureDependencies` |
| `MaxCaptureScopes` | `MapCaptureDependencies` |
| `MaxCells` | `MapWaterScopedCompiler`, `NativeMapWater` |
| `MaxChangeRows` | `MapFoliageDifferential` |
| `MaxChildren` | `MapPrefabPreflight` |
| `MaxChunkDescriptors` | `MapFoliageContextPreflight`, `MapFoliageWindowCapture`, `MapSceneAdmission` |
| `MaxComparisonPreparedChunks` | `MapFoliageDistribution` |
| `MaxComparisonRetainedBytes` | `MapBoundFaceContext (comparison face origin)`, `MapFoliageDistribution`, `MapFoliageSupportBuilder (comparison face origin)` |
| `MaxContextFaces` | `MapBoundFaceContext`, `MapPartialPaintCompiler` |
| `MaxContextPatches` | `MapBoundPreparation`, `MapPartialPaintCompiler` |
| `MaxDecodedBytes` | `MapRenderAssetAllowance`, `MapRenderAssets` |
| `MaxDifferentialCandidates` | `MapFoliageDifferential` |
| `MaxDisposalsPerUpdate` | `MapRenderResidency` |
| `MaxEmittedVertices` | `MapWaterResourceCell`, `MapWaterScopedCompiler`, `NativeMapWater` |
| `MaxFaces` | `MapBoundFaceContext (foliage origin)`, `MapFoliageSupportBuilder` |
| `MaxFacesPerPatch` | `MapBoundFaceContext`, `MapSpaceMembershipScratch`, `MapSurfaceCompiler` |
| `MaxFootprintCells` | `MapWaterWorkBudget` |
| `MaxFoliageClearanceWork` | `MapFoliageClearanceWork` |
| `MaxFoliageOwnerWork` | `MapFoliageWindowMetadata` |
| `MaxFoliageRuleChecks` | `MapFoliageCaptureRules` |
| `MaxGeometryElements` | `MapPrefabPreflight` |
| `MaxImageBufferPixels` | `GltfDecodeAdmission`, `ImageRgba`, `MapRenderMaterials` |
| `MaxImagePixels` | `GltfDecodeAdmission`, `ImageRgba`, `MapRenderMaterials` |
| `MaxImages` | `GltfDecodeAdmission`, `MapRenderMaterials` |
| `MaxInFlightUploadCpuBytes` | `MapRenderAdmission`, `MapRenderUploadPreflight` |
| `MaxInFlightUploadStagingGpuBytes` | `MapRenderAdmission`, `MapRenderUploadPreflight` |
| `MaxIndices` | `GltfDecodeAdmission` |
| `MaxInspectedFaces` | `MapBoundFaceContext (query-derived face allowance)`, `MapPrismGeometry`, `MapSpaceMembership`, `MapSpaceMembershipScratch` |
| `MaxInstances` | `MapPrefabPreflight` |
| `MaxLods` | `MapRenderAssets` |
| `MaxMaskCandidates` | `MapFoliageClearance` |
| `MaxMaterials` | `NativeMapTerrain` |
| `MaxMemberships` | `MapSceneMetadataReader` |
| `MaxMembershipsPerResource` | `MapSceneMetadataReader` |
| `MaxMetadataBytes` | `MapSceneMetadataReader`, `MapSceneSource` |
| `MaxMetadataRows` | `MapSceneMetadataReader`, `MapSceneSource` |
| `MaxOverrides` | `MapPrefabPreflight` |
| `MaxPageMetadataChecks` | `MapComposedSurfaceSource.Admission`, `MapPageBudget` |
| `MaxPageRangeOperations` | `MapComposedSurfaceSource.Admission`, `MapPageBudget` |
| `MaxPageReads` | `MapComposedSurfaceSource.Admission`, `MapPageBudget` |
| `MaxPaintTargets` | `MapFoliageContextPreflight`, `MapSceneAdmission` |
| `MaxPairChecks` | `MapEffectiveGeometry`, `MapPartialPaintCompiler`, `MapWaterWorkBudget` |
| `MaxParts` | `MapRenderAssetAllowance`, `MapRenderAssets` |
| `MaxPatchScopes` | `MapFoliageOwners (native chunk origin)`, `MapFoliageSupport (native chunk origin)`, `MapSceneAdmission` |
| `MaxPatches` | `MapPrefabPreflight` |
| `MaxPayloadBytes` | `MapPrefabPreflight` |
| `MaxPeakBytes` | `GltfDecodeAdmission`, `GltfDecodeBudget`, `ImageRgba` |
| `MaxPieceVertices` | `MapWaterWorkBudget` |
| `MaxPieces` | `MapWaterWorkBudget` |
| `MaxPlacements` | `MapFoliageContextPreflight`, `MapSceneAdmission` |
| `MaxPlanBytes` | `GltfDecodeAdmission (decode origin)`, `GltfDecodeBudget (decode origin)`, `ImageRgba (decode origin)`, `MapBoundFaceContext (native chunk origin)`, `MapFoliageColumnBudget (native chunk origin)`, `MapFoliageGenerationAdmission (native chunk origin)`, `MapFoliageSupportBuilder (native chunk origin)`, `MapPreparationLedger.Demand` |
| `MaxPrepareScopes` | `MapFoliageOwners`, `MapFoliageSupport` |
| `MaxPreparedBytes` | `GltfDecodeAdmission (decode origin)`, `GltfDecodeBudget (decode origin)`, `ImageRgba (decode origin)`, `MapBoundFaceContext (native chunk origin)`, `MapFoliageColumnBudget (native chunk origin)`, `MapFoliageGenerationAdmission (native chunk origin)`, `MapFoliageSupportBuilder (native chunk origin)`, `MapPreparationLedger.Demand`, `MapRoofEvaluationBuffer`, `MapSceneAdmission` |
| `MaxPreparedFaces` | `MapBoundFaceContext (native chunk origin)`, `MapFoliageSupportBuilder (native chunk origin)`, `MapRoofEvaluationBuffer`, `MapSceneAdmission` |
| `MaxPreparedSides` | `MapFoliageDependents` |
| `MaxPrismFragmentWork` | `MapPrismFragmentWork` |
| `MaxPrismPeerChecks` | `MapPrismPeerWork` |
| `MaxOccupiedClipWork` | `MapOccupiedClipWork` |
| `MaxProofBytes` | `MapRenderExtentValidator` |
| `MaxQueryChunks` | `MapFoliageDistribution` |
| `MaxQueryRetainedBytes` | `MapFoliageColumnBudget`, `MapFoliageGenerationAdmission`, `MapFoliageRenderCache`, `MapFoliageRetentionBudget` |
| `MaxQuerySamples` | `MapFoliageInstanceBuilder`, `MapFoliageRetentionBudget`, `NativeMapFoliage` |
| `MaxQueuedBytes` | `GltfDecodeAdmission (build origin)`, `GltfDecodeBudget (build origin)`, `ImageRgba (build origin)`, `MapBoundFaceContext (build origin)`, `MapFoliageColumnBudget (build origin)`, `MapFoliageGenerationAdmission (build origin)`, `MapFoliageSupportBuilder (build origin)`, `MapPreparationLedger.Demand`, `MapRenderBuildQueue` |
| `MaxQueuedPlans` | `MapRenderBuildQueue` |
| `MaxRecordDepth` | `MapEffectiveAcquisition`, `MapMembershipPointKernel`, `MapOccupiedPartitions`, `MapScopedAcquisition` |
| `MaxRecordReads` | `MapEffectiveAcquisition`, `MapScopedAcquisition` |
| `MaxRecords` | `MapPrefabPreflight` |
| `MaxReferenceEdges` | `MapPrefabPreflight` |
| `MaxRefinementFaces` | `MapEffectiveGeometry`, `MapOccupiedPartitions`, `MapPartialPaintCompiler` |
| `MaxRefinementVertices` | `MapEffectiveGeometry`, `MapOccupiedPartitions`, `MapPartialPaintCompiler` |
| `MaxResidentCpuBytes` | `GltfDecodeAdmission (decode origin)`, `GltfDecodeBudget (decode origin)`, `ImageRgba (decode origin)`, `MapRenderAdmission`, `MapRenderUploadPreflight` |
| `MaxResidentGpuBytes` | `MapRenderAdmission`, `MapRenderUploadPreflight` |
| `MaxRuleCandidates` | `MapFoliageClearance` |
| `MaxSamples` | `MapFoliageDistribution`, `MapFoliageInstanceBuilder` |
| `MaxScannedBatches` | `MapFoliageDependents` |
| `MaxScannedBytes` | `MapSceneMetadataReader` |
| `MaxSelectedResources` | `MapCaptureDependencies`, `MapSceneAcquisition`, `MapSceneAdmission`, `MapSceneSpatialIndex`, `NativeMapFoliage` |
| `MaxSourceFacesPerBound` | `MapBoundPreparation`, `MapEffectiveGeometry`, `MapPartialPaintCompiler`, `MapWaterBoundReads` |
| `MaxSourceUtf8Bytes` | `MapFoliageContextPreflight`, `MapSceneAdmission` |
| `MaxSupportIntersections` | `MapSupportSelection` |
| `MaxSurfacePatches` | `MapFoliageContextPreflight`, `MapSceneAdmission` |
| `MaxTerrainFeatherEdgeChecks` | `MapTerrainFeatherWork` |
| `MaxTiles` | `MapSceneSource` |
| `MaxTransfers` | `MapPrefabPreflight` |
| `MaxTriangles` | `MapWaterWorkBudget` |
| `MaxUploadBytesPerUpdate` | `MapRenderResidency` |
| `MaxVertices` | `GltfDecodeAdmission` |
| `MaxWorkers` | `MapRenderBuildQueue` |
| `SupportCandidateBuffer` | `MapSupportQuery` |

`MaxMembershipRooms` allows 256 prisms and `MaxWindowRecords` allows 1,536 topology records on served
effective patches per window. These fixed limits have no profile origin and are absent from the scope digest.
`MaxRecordReads` defaults to 64 additional record-anchor patch reads, and a window in a full map with two floors can
use 50 of them.

A request against a moved floor counts toward `MaxSelectedResources` even when the slot is empty. The bound lookup skips
a request when an existing range already proves the slot empty.

`MaxPageReads` defaults to 128. A window holds the ground just beside its border whole. Two floors with a patch in
each of four by three squares can take up to 94 reads when moved by half a square. `MapFilledGroundSceneTests`
keeps a quarter of the default free for those windows. A dense street can open with 122 reads, and a 200 m window over
ground with a footprint in each patch can open with 120. Both are about 95 percent of the default. A caller can raise
`MapQueryLimits.MaxPageReads` for its window. If the allowance runs out, the refusal names `MaxPageReads` and the window
does not report empty ground.

`MaxPageMetadataChecks` and `MaxPageRangeOperations` are representation ceilings scaled from
`MaxPageReads` as `1 + 4 * 256 * MaxPageReads`, not profile fields. A page budget taken from a query profile, and the
composed surface ceiling, also report each check against every origin of the caller's `MaxPageReads` in whole page
reads, at their `.2` sites. A check that brings the count to `m + 1` needs `ceil(m / 1024)` page reads, which the
ceiling admits exactly when it fits, so each origin refuses exactly where the ceiling does. A storage budget with no
query profile reports only the ceiling. The bound preflight of an effective acquisition counts against a metadata budget
of its own, one check for each footprint cell it visits and one for each posed support floor. It visits the cells that can
touch the request, and every cell of a footprint that lies on a posed surface or whose slot is not proven representable.
This table lists each site under the
limit it compares directly. The derived allowances above also publish their origin names at those sites. The accessor pre-check before an accessor's role is known compares
against the larger of `MaxVertices` and `MaxIndices`, a maximum rather than a minimum, so it reports that one field.

## Source gate contract

The following exact source expressions are checked by `CapacityDemandSourceContractTests` against
all native-scene `Check` and typed-origin `Report` call sites. Dynamic names are intentional for ledger windows, typed refusal
translation, decode accessor kinds and shared admission helpers. Their caller profile and originating
identity choose the runtime limit. The `origin.LimitName` marker denotes an originating-profile
report whose consumed baseline and original allowance travel with its typed origin. The guard checks those expressions too, while behavioral tests
assert the resolved limit and baseline. This inventory covers evaluated gates, including
representation and throttle gates. It does not claim every site is reached by every build.

| Source | Site expression | Limit expression |
| --- | --- | --- |
| KhaozEngine.MapDoc.Render3D/MapCaptureDependencies.cs | `"MapCaptureDependencies.AddScope"` | `"MaxCaptureScopes"` |
| KhaozEngine.MapDoc.Render3D/MapCaptureDependencies.cs | `"MapCaptureDependencies.MaxCaptureLights"` | `"MaxCaptureLights"` |
| KhaozEngine.MapDoc.Render3D/MapCaptureDependencies.cs | `"MapCaptureDependencies.MaxSelectedResources"` | `"MaxSelectedResources"` |
| KhaozEngine.MapDoc.Render3D/MapCaptureDependencies.cs | `"MapCaptureDependencies.ScopeGrid"` | `"MaxCaptureScopes"` |
| KhaozEngine.MapDoc.Render3D/MapFoliageGenerationAdmission.cs | `"MapFoliageGenerationAdmission.MaxCandidates.1"` | `"MaxCandidates"` |
| KhaozEngine.MapDoc.Render3D/MapFoliageGenerationAdmission.cs | `"MapFoliageGenerationAdmission.MaxQueryRetainedBytes.1"` | `"MaxQueryRetainedBytes"` |
| KhaozEngine.MapDoc.Render3D/MapFoliageGenerationAdmission.cs | `"MapFoliageGenerationAdmission.MaxQueryRetainedBytes.2"` | `"MaxQueryRetainedBytes"` |
| KhaozEngine.MapDoc.Render3D/MapFoliageRenderCache.cs | `"MapFoliageRenderCache.MaxQueryRetainedBytes.1"` | `"MaxQueryRetainedBytes"` |
| KhaozEngine.MapDoc.Render3D/MapFoliageRenderCache.cs | `"MapFoliageRenderCache.MaxQueryRetainedBytes.2"` | `"MaxQueryRetainedBytes"` |
| KhaozEngine.MapDoc.Render3D/MapRenderAdmission.cs | `"MapRenderAdmission.BuildCpu"` | `nameof(MapRenderBudgets.MaxResidentCpuBytes)` |
| KhaozEngine.MapDoc.Render3D/MapRenderAdmission.cs | `"MapRenderAdmission.MaxInFlightUploadCpuBytes.1"` | `"MaxInFlightUploadCpuBytes"` |
| KhaozEngine.MapDoc.Render3D/MapRenderAdmission.cs | `"MapRenderAdmission.MaxInFlightUploadStagingGpuBytes.1"` | `"MaxInFlightUploadStagingGpuBytes"` |
| KhaozEngine.MapDoc.Render3D/MapRenderAdmission.cs | `"MapRenderAdmission.MaxResidentCpuBytes.1"` | `"MaxResidentCpuBytes"` |
| KhaozEngine.MapDoc.Render3D/MapRenderAdmission.cs | `"MapRenderAdmission.MaxResidentCpuBytes.2"` | `"MaxResidentCpuBytes"` |
| KhaozEngine.MapDoc.Render3D/MapRenderAdmission.cs | `"MapRenderAdmission.MaxResidentGpuBytes.1"` | `"MaxResidentGpuBytes"` |
| KhaozEngine.MapDoc.Render3D/MapRenderAssetAllowance.cs | `"MapRenderAssetAllowance.MaxDecodedBytes.1"` | `"MaxDecodedBytes"` |
| KhaozEngine.MapDoc.Render3D/MapRenderAssetAllowance.cs | `"MapRenderAssetAllowance.MaxParts.1"` | `"MaxParts"` |
| KhaozEngine.MapDoc.Render3D/MapRenderAssets.cs | `"MapRenderAssets.MaxDecodedBytes.1"` | `"MaxDecodedBytes"` |
| KhaozEngine.MapDoc.Render3D/MapRenderAssets.cs | `"MapRenderAssets.MaxLods.1"` | `"MaxLods"` |
| KhaozEngine.MapDoc.Render3D/MapRenderAssets.cs | `"MapRenderAssets.MaxParts.1"` | `"MaxParts"` |
| KhaozEngine.MapDoc.Render3D/MapRenderBuildQueue.cs | `"MapRenderBuildQueue.Bytes"` | `nameof(MapRenderBudgets.MaxQueuedBytes)` |
| KhaozEngine.MapDoc.Render3D/MapRenderBuildQueue.cs | `"MapRenderBuildQueue.Plans"` | `nameof(MapRenderBudgets.MaxQueuedPlans)` |
| KhaozEngine.MapDoc.Render3D/MapRenderBuildQueue.cs | `"MapRenderBuildQueue.Workers"` | `nameof(MapRenderBudgets.MaxWorkers)` |
| KhaozEngine.MapDoc.Render3D/MapRenderExtentValidator.cs | `"MapRenderExtentValidator.Array.MaxLength.1"` | `"Array.MaxLength"` |
| KhaozEngine.MapDoc.Render3D/MapRenderExtentValidator.cs | `"MapRenderExtentValidator.MaxProofBytes.1"` | `"MaxProofBytes"` |
| KhaozEngine.MapDoc.Render3D/MapRenderExtentValidator.cs | `"MapRenderExtentValidator.MaxProofBytes.2"` | `"MaxProofBytes"` |
| KhaozEngine.MapDoc.Render3D/MapRenderMaterials.cs | `"MapRenderMaterials.MaxImageBufferPixels.1"` | `"MaxImageBufferPixels"` |
| KhaozEngine.MapDoc.Render3D/MapRenderMaterials.cs | `"MapRenderMaterials.MaxImagePixels.1"` | `"MaxImagePixels"` |
| KhaozEngine.MapDoc.Render3D/MapRenderMaterials.cs | `"MapRenderMaterials.MaxImages.1"` | `"MaxImages"` |
| KhaozEngine.MapDoc.Render3D/MapRenderResidency.cs | `"MapRenderResidency.Applies"` | `nameof(MapRenderBudgets.MaxAppliesPerUpdate)` |
| KhaozEngine.MapDoc.Render3D/MapRenderResidency.cs | `"MapRenderResidency.Disposals"` | `nameof(MapRenderBudgets.MaxDisposalsPerUpdate)` |
| KhaozEngine.MapDoc.Render3D/MapRenderResidency.cs | `"MapRenderResidency.MaxActiveWindows.1"` | `"MaxActiveWindows"` |
| KhaozEngine.MapDoc.Render3D/MapRenderResidency.cs | `"MapRenderResidency.UploadBytes"` | `nameof(MapRenderBudgets.MaxUploadBytesPerUpdate)` |
| KhaozEngine.MapDoc.Render3D/MapRenderUploadPreflight.cs | `"MapRenderUploadPreflight.3288.1"` | `name` |
| KhaozEngine.MapDoc.Render3D/MapRenderUploadPreflight.cs | `"MapRenderUploadPreflight.ResidentCapacity.1"` | `name` |
| KhaozEngine.MapDoc.Render3D/NativeMapFoliage.cs | `"NativeMapFoliage.MaxQuerySamples.1"` | `"MaxQuerySamples"` |
| KhaozEngine.MapDoc.Render3D/NativeMapFoliage.cs | `"NativeMapFoliage.MaxSelectedResources.1"` | `"MaxSelectedResources"` |
| KhaozEngine.MapDoc.Render3D/NativeMapTerrain.cs | `"NativeMapTerrain.MaterialUnion"` | `"MaxMaterials"` |
| KhaozEngine.MapDoc.Render3D/NativeMapTerrain.cs | `"NativeMapTerrain.MaxMaterials"` | `"MaxMaterials"` |
| KhaozEngine.MapDoc.Render3D/NativeMapWater.cs | `"NativeMapWater.MaxCells.1"` | `"MaxCells"` |
| KhaozEngine.MapDoc.Render3D/NativeMapWater.cs | `"NativeMapWater.MaxEmittedVertices.1"` | `"MaxEmittedVertices"` |
| KhaozEngine.MapDoc.Render3D/NativeMapWater.cs | `"NativeMapWater.MaxEmittedVertices.2"` | `"MaxEmittedVertices"` |
| KhaozEngine.MapDoc/Foliage/MapFoliageClearance.cs | `"MapFoliageClearance.MaxMaskCandidates.1"` | `"MaxMaskCandidates"` |
| KhaozEngine.MapDoc/Foliage/MapFoliageClearance.cs | `"MapFoliageClearance.MaxRuleCandidates.1"` | `"MaxRuleCandidates"` |
| KhaozEngine.MapDoc/Foliage/MapFoliageClearance.cs | `"MapFoliageClearance.MaxRuleCandidates.2"` | `"MaxRuleCandidates"` |
| KhaozEngine.MapDoc/Foliage/MapFoliageColumnBudget.cs | `"MapFoliageColumnBudget.MaxQueryRetainedBytes.1"` | `"MaxQueryRetainedBytes"` |
| KhaozEngine.MapDoc/Foliage/MapFoliageContextPreflight.cs | `"MapFoliageContextPreflight.MaxChunkDescriptors.1"` | `"MaxChunkDescriptors"` |
| KhaozEngine.MapDoc/Foliage/MapFoliageContextPreflight.cs | `"MapFoliageContextPreflight.MaxPaintTargets.1"` | `"MaxPaintTargets"` |
| KhaozEngine.MapDoc/Foliage/MapFoliageContextPreflight.cs | `"MapFoliageContextPreflight.MaxPlacements.1"` | `"MaxPlacements"` |
| KhaozEngine.MapDoc/Foliage/MapFoliageContextPreflight.cs | `"MapFoliageContextPreflight.MaxSurfacePatches.1"` | `"MaxSurfacePatches"` |
| KhaozEngine.MapDoc/Foliage/MapFoliageContextPreflight.cs | `"MapFoliageContextPreflight.SourceBytes"` | `nameof(MapFoliageContextLimits.MaxSourceUtf8Bytes)` |
| KhaozEngine.MapDoc/Foliage/MapFoliageContextPreflight.cs | `"MapFoliageContextPreflight.SourceCharge"` | `nameof(MapFoliageContextLimits.MaxSourceUtf8Bytes)` |
| KhaozEngine.MapDoc/Foliage/MapFoliageDependents.cs | `"MapFoliageDependents.MaxPreparedSides"` | `"MaxPreparedSides"` |
| KhaozEngine.MapDoc/Foliage/MapFoliageDependents.cs | `"MapFoliageDependents.MaxScannedBatches"` | `"MaxScannedBatches"` |
| KhaozEngine.MapDoc/Foliage/MapFoliageClearanceWork.cs | `"MapFoliageClearanceWork.Take"` | `Name` |
| KhaozEngine.MapDoc/Foliage/MapFoliageDifferential.cs | `"MapFoliageDifferential.MaxChangeRows.1"` | `"MaxChangeRows"` |
| KhaozEngine.MapDoc/Foliage/MapFoliageDifferential.cs | `"MapFoliageDifferential.MaxChangeRows.2"` | `"MaxChangeRows"` |
| KhaozEngine.MapDoc/Foliage/MapFoliageDifferential.cs | `"MapFoliageDifferential.MaxChangeRows.3"` | `"MaxChangeRows"` |
| KhaozEngine.MapDoc/Foliage/MapFoliageDifferential.cs | `"MapFoliageDifferential.MaxDifferentialCandidates.1"` | `"MaxDifferentialCandidates"` |
| KhaozEngine.MapDoc/Foliage/MapFoliageDifferential.cs | `"MapFoliageDifferential.MaxDifferentialCandidates.2"` | `"MaxDifferentialCandidates"` |
| KhaozEngine.MapDoc/Foliage/MapFoliageDistribution.cs | `"MapFoliageDistribution.MaxCandidates.1"` | `"MaxCandidates"` |
| KhaozEngine.MapDoc/Foliage/MapFoliageDistribution.cs | `"MapFoliageDistribution.MaxComparisonPreparedChunks.1"` | `"MaxComparisonPreparedChunks"` |
| KhaozEngine.MapDoc/Foliage/MapFoliageDistribution.cs | `"MapFoliageDistribution.MaxComparisonPreparedChunks.2"` | `"MaxComparisonPreparedChunks"` |
| KhaozEngine.MapDoc/Foliage/MapFoliageDistribution.cs | `"MapFoliageDistribution.MaxComparisonRetainedBytes.1"` | `"MaxComparisonRetainedBytes"` |
| KhaozEngine.MapDoc/Foliage/MapFoliageDistribution.cs | `"MapFoliageDistribution.MaxQueryChunks.1"` | `"MaxQueryChunks"` |
| KhaozEngine.MapDoc/Foliage/MapFoliageDistribution.cs | `"MapFoliageDistribution.MaxQueryChunks.2"` | `"MaxQueryChunks"` |
| KhaozEngine.MapDoc/Foliage/MapFoliageDistribution.cs | `"MapFoliageDistribution.MaxSamples.1"` | `"MaxSamples"` |
| KhaozEngine.MapDoc/Foliage/MapFoliageInstanceBuilder.cs | `"MapFoliageInstanceBuilder.MaxQuerySamples.1"` | `origin.LimitName` |
| KhaozEngine.MapDoc/Foliage/MapFoliageInstanceBuilder.cs | `"MapFoliageInstanceBuilder.MaxSamples"` | `"MaxSamples"` |
| KhaozEngine.MapDoc/Foliage/MapFoliageInstanceDistribution.cs | `"MapFoliageInstanceDistribution.MaxCandidates.1"` | `"MaxCandidates"` |
| KhaozEngine.MapDoc/Foliage/MapFoliageOwners.cs | `"MapFoliageOwners.MaxPrepareScopes.1"` | `"MaxPrepareScopes"` |
| KhaozEngine.MapDoc/Foliage/MapFoliageRetentionBudget.cs | `"MapFoliageRetentionBudget.MaxQueryRetainedBytes.1"` | `"MaxQueryRetainedBytes"` |
| KhaozEngine.MapDoc/Foliage/MapFoliageRetentionBudget.cs | `"MapFoliageRetentionBudget.MaxQueryRetainedBytes.2"` | `"MaxQueryRetainedBytes"` |
| KhaozEngine.MapDoc/Foliage/MapFoliageRetentionBudget.cs | `"MapFoliageRetentionBudget.MaxQuerySamples.1"` | `"MaxQuerySamples"` |
| KhaozEngine.MapDoc/Foliage/MapFoliageSupport.cs | `"MapFoliageSupport.MaxPrepareScopes.1"` | `"MaxPrepareScopes"` |
| KhaozEngine.MapDoc/Foliage/MapFoliageSupportBuilder.cs | `"MapFoliageSupportBuilder.MaxFaces.1"` | `origin.LimitName` |
| KhaozEngine.MapDoc/Foliage/MapFoliageSupportBuilder.cs | `"MapFoliageSupportBuilder.MaxFaces.2"` | `origin.LimitName` |
| KhaozEngine.MapDoc/Foliage/MapFoliageWindowCapture.cs | `"MapFoliageWindowCapture.MaxChunkDescriptors.1"` | `"MaxChunkDescriptors"` |
| KhaozEngine.MapDoc/Foliage/MapFoliageCaptureRules.cs | `"MapFoliageCaptureRules.MaxFoliageRuleChecks.1"` | `"MaxFoliageRuleChecks"` |
| KhaozEngine.MapDoc/Foliage/MapFoliageWindowMetadata.Owners.cs | `"MapFoliageWindowMetadata.MaxFoliageOwnerWork.1"` | `"MaxFoliageOwnerWork"` |
| KhaozEngine.MapDoc/Interiors/MapRoofEvaluationBuffer.cs | `"MapRoofEvaluationBuffer.Bytes"` | `"MaxPreparedBytes"` |
| KhaozEngine.MapDoc/Interiors/MapRoofEvaluationBuffer.cs | `"MapRoofEvaluationBuffer.Faces"` | `"MaxPreparedFaces"` |
| KhaozEngine.MapDoc/Prefabs/MapPrefabPreflight.cs | `"MapPrefabPreflight.MaxBindings.1"` | `"MaxBindings"` |
| KhaozEngine.MapDoc/Prefabs/MapPrefabPreflight.cs | `"MapPrefabPreflight.MaxChildren.1"` | `"MaxChildren"` |
| KhaozEngine.MapDoc/Prefabs/MapPrefabPreflight.cs | `"MapPrefabPreflight.MaxGeometryElements.1"` | `"MaxGeometryElements"` |
| KhaozEngine.MapDoc/Prefabs/MapPrefabPreflight.cs | `"MapPrefabPreflight.MaxInstances.1"` | `"MaxInstances"` |
| KhaozEngine.MapDoc/Prefabs/MapPrefabPreflight.cs | `"MapPrefabPreflight.MaxOverrides.1"` | `"MaxOverrides"` |
| KhaozEngine.MapDoc/Prefabs/MapPrefabPreflight.cs | `"MapPrefabPreflight.MaxPatches.1"` | `"MaxPatches"` |
| KhaozEngine.MapDoc/Prefabs/MapPrefabPreflight.cs | `"MapPrefabPreflight.MaxPayloadBytes.1"` | `"MaxPayloadBytes"` |
| KhaozEngine.MapDoc/Prefabs/MapPrefabPreflight.cs | `"MapPrefabPreflight.MaxRecords.1"` | `"MaxRecords"` |
| KhaozEngine.MapDoc/Prefabs/MapPrefabPreflight.cs | `"MapPrefabPreflight.MaxReferenceEdges.1"` | `"MaxReferenceEdges"` |
| KhaozEngine.MapDoc/Prefabs/MapPrefabPreflight.cs | `"MapPrefabPreflight.MaxTransfers.1"` | `"MaxTransfers"` |
| KhaozEngine.MapDoc/Scene/MapPreparationLedger.Demand.cs | `"MapPreparationLedger."+site` | `limitName` |
| KhaozEngine.MapDoc/Scene/MapPreparationLedger.Demand.cs | `"MapPreparationLedger.FinalRetained"` | `limitName` |
| KhaozEngine.MapDoc/Scene/MapPreparationLedger.Demand.cs | `"MapPreparationLedger.Window."+site` | `window.LimitName` |
| KhaozEngine.MapDoc/Scene/MapPreparationWindowAttribution.cs | `"MapPreparationWindowAttribution.Acquire"` | `binding.LimitName` |
| KhaozEngine.MapDoc/Scene/MapSceneAcquisition.cs | `"MapSceneAcquisition.MaxSelectedResources.1"` | `"MaxSelectedResources"` |
| KhaozEngine.MapDoc/Scene/MapSceneAcquisition.cs | `"MapSceneAcquisition.MaxSelectedResources.2"` | `"MaxSelectedResources"` |
| KhaozEngine.MapDoc/Scene/MapSceneAcquisition.cs | `"MapSceneAcquisition.MaxSelectedResources.3"` | `"MaxSelectedResources"` |
| KhaozEngine.MapDoc/Scene/MapSceneAdmission.cs | `"MapSceneAdmission.CanReservePreparation.Faces"` | `nameof(MapSceneLimits.MaxPreparedFaces)` |
| KhaozEngine.MapDoc/Scene/MapSceneAdmission.cs | `"MapSceneAdmission.MaxChunkDescriptors.1"` | `"MaxChunkDescriptors"` |
| KhaozEngine.MapDoc/Scene/MapSceneAdmission.cs | `"MapSceneAdmission.MaxPaintTargets.1"` | `"MaxPaintTargets"` |
| KhaozEngine.MapDoc/Scene/MapSceneAdmission.cs | `"MapSceneAdmission.MaxPatchScopes.1"` | `"MaxPatchScopes"` |
| KhaozEngine.MapDoc/Scene/MapSceneAdmission.cs | `"MapSceneAdmission.MaxPlacements.1"` | `"MaxPlacements"` |
| KhaozEngine.MapDoc/Scene/MapSceneAdmission.cs | `"MapSceneAdmission.MaxPreparedFaces.1"` | `"MaxPreparedFaces"` |
| KhaozEngine.MapDoc/Scene/MapSceneAdmission.cs | `"MapSceneAdmission.MaxSelectedResources.1"` | `"MaxSelectedResources"` |
| KhaozEngine.MapDoc/Scene/MapSceneAdmission.cs | `"MapSceneAdmission.MaxSourceUtf8Bytes.1"` | `"MaxSourceUtf8Bytes"` |
| KhaozEngine.MapDoc/Scene/MapSceneAdmission.cs | `"MapSceneAdmission.MaxSurfacePatches.1"` | `"MaxSurfacePatches"` |
| KhaozEngine.MapDoc/Scene/MapSceneMetadataReader.cs | `"MapSceneMetadataReader.MaxMemberships.1"` | `"MaxMemberships"` |
| KhaozEngine.MapDoc/Scene/MapSceneMetadataReader.cs | `"MapSceneMetadataReader.MaxMembershipsPerResource.1"` | `"MaxMembershipsPerResource"` |
| KhaozEngine.MapDoc/Scene/MapSceneMetadataReader.cs | `"MapSceneMetadataReader.MaxMetadataBytes.1"` | `"MaxMetadataBytes"` |
| KhaozEngine.MapDoc/Scene/MapSceneMetadataReader.cs | `"MapSceneMetadataReader.MaxMetadataBytes.2"` | `"MaxMetadataBytes"` |
| KhaozEngine.MapDoc/Scene/MapSceneMetadataReader.cs | `"MapSceneMetadataReader.MaxMetadataBytes.3"` | `"MaxMetadataBytes"` |
| KhaozEngine.MapDoc/Scene/MapSceneMetadataReader.cs | `"MapSceneMetadataReader.MaxMetadataBytes.4"` | `"MaxMetadataBytes"` |
| KhaozEngine.MapDoc/Scene/MapSceneMetadataReader.cs | `"MapSceneMetadataReader.MaxMetadataRows.1"` | `"MaxMetadataRows"` |
| KhaozEngine.MapDoc/Scene/MapSceneMetadataReader.cs | `"MapSceneMetadataReader.MaxMetadataRows.2"` | `"MaxMetadataRows"` |
| KhaozEngine.MapDoc/Scene/MapSceneMetadataReader.cs | `"MapSceneMetadataReader.MaxScannedBytes.1"` | `"MaxScannedBytes"` |
| KhaozEngine.MapDoc/Scene/MapSceneSource.cs | `"MapSceneSource.MaxMetadataBytes.1"` | `"MaxMetadataBytes"` |
| KhaozEngine.MapDoc/Scene/MapSceneSource.cs | `"MapSceneSource.MaxMetadataRows.1"` | `"MaxMetadataRows"` |
| KhaozEngine.MapDoc/Scene/MapSceneSource.cs | `"MapSceneSource.MaxTiles.1"` | `"MaxTiles"` |
| KhaozEngine.MapDoc/Scene/MapSceneSource.cs | `"MapSceneSource.OwnerRows"` | `"MaxMetadataRows"` |
| KhaozEngine.MapDoc/Scene/MapSceneSpatialIndex.cs | `"MapSceneSpatialIndex.MaxSelectedResources.1"` | `"MaxSelectedResources"` |
| KhaozEngine.MapDoc/Spaces/MapBoundFaceContext.cs | `"MapBoundFaceContext.MaxContextFaces.1"` | `"MaxContextFaces"` |
| KhaozEngine.MapDoc/Spaces/MapBoundFaceContext.cs | `"MapBoundFaceContext.MaxContextFaces.1"` | `origin.LimitName` |
| KhaozEngine.MapDoc/Spaces/MapBoundFaceContext.cs | `"MapBoundFaceContext.MaxFacesPerPatch"` | `"MaxFacesPerPatch"` |
| KhaozEngine.MapDoc.Render3D/MapTerrainFeatherWork.cs | `"MapTerrainFeatherWork.Charge"` | `Budget` |
| KhaozEngine.MapDoc/Spaces/MapBoundPreparation.cs | `"MapBoundPreparation.MaxContextPatches.1"` | `"MaxContextPatches"` |
| KhaozEngine.MapDoc/Spaces/MapBoundPreparation.cs | `"MapBoundPreparation.MaxSourceFacesPerBound.1"` | `"MaxSourceFacesPerBound"` |
| KhaozEngine.MapDoc/Spaces/MapBoundPreparation.cs | `"MapBoundPreparation.MaxSourceFacesPerBound.2"` | `"MaxSourceFacesPerBound"` |
| KhaozEngine.MapDoc/Spaces/MapBoundPreparation.cs | `"MapBoundPreparation.MaxSourceFacesPerBound.3"` | `"MaxSourceFacesPerBound"` |
| KhaozEngine.MapDoc/Spaces/MapCapacityDemandOrigin.cs | `site` | `LimitName` |
| KhaozEngine.MapDoc/Spaces/MapMembershipPointKernel.cs | `"MapMembershipPointKernel.MaxRecordDepth.1"` | `"MaxRecordDepth"` |
| KhaozEngine.MapDoc/Spaces/MapOccupiedClipWork.cs | `"MapOccupiedClipWork.Charge"` | `Budget` |
| KhaozEngine.MapDoc/Spaces/MapOccupiedPartitions.cs | `"MapOccupiedPartitions.MaxRecordDepth.1"` | `"MaxRecordDepth"` |
| KhaozEngine.MapDoc/Spaces/MapOccupiedPartitions.cs | `"MapOccupiedPartitions.MaxRecordDepth.2"` | `"MaxRecordDepth"` |
| KhaozEngine.MapDoc/Spaces/MapOccupiedPartitions.cs | `"MapOccupiedPartitions.MaxMembershipRooms.1"` | `MapMembershipWorkLimit.RoomsBudget` |
| KhaozEngine.MapDoc/Spaces/MapOccupiedPartitions.cs | `"MapOccupiedPartitions.MaxMembershipRooms.2"` | `MapMembershipWorkLimit.RoomsBudget` |
| KhaozEngine.MapDoc/Spaces/MapOccupiedPartitions.cs | `"MapOccupiedPartitions.MaxRefinementFaces.1"` | `"MaxRefinementFaces"` |
| KhaozEngine.MapDoc/Spaces/MapOccupiedPartitions.cs | `"MapOccupiedPartitions.MaxRefinementVertices.1"` | `"MaxRefinementVertices"` |
| KhaozEngine.MapDoc/Spaces/MapOccupiedPartitions.cs | `"MapOccupiedPartitions.PrismVertices.1"` | `"MaxRefinementVertices"` |
| KhaozEngine.MapDoc/Spaces/MapPrismFragmentWork.cs | `"MapPrismFragmentWork.Charge"` | `Budget` |
| KhaozEngine.MapDoc/Spaces/MapPrismGeometry.cs | `"MapPrismGeometry.MaxInspectedFaces.1"` | `"MaxInspectedFaces"` |
| KhaozEngine.MapDoc/Spaces/MapPrismPeerWork.cs | `"MapPrismPeerWork.Charge"` | `Budget` |
| KhaozEngine.MapDoc/Spaces/MapSpaceMembership.cs | `"MapSpaceMembership.MaxInspectedFaces.1"` | `"MaxInspectedFaces"` |
| KhaozEngine.MapDoc/Spaces/MapSpaceMembership.cs | `"MapSpaceMembership.MaxInspectedFaces.2"` | `"MaxInspectedFaces"` |
| KhaozEngine.MapDoc/Spaces/MapSpaceMembership.cs | `"MapSpaceMembership.MaxMembershipRooms.1"` | `MapMembershipWorkLimit.RoomsBudget` |
| KhaozEngine.MapDoc/Spaces/MapSpaceMembershipScratch.cs | `"MapSpaceMembershipScratch.MaxCandidatePatches.1"` | `"MaxCandidatePatches"` |
| KhaozEngine.MapDoc/Spaces/MapSpaceMembershipScratch.cs | `"MapSpaceMembershipScratch.MaxFacesPerPatch"` | `"MaxFacesPerPatch"` |
| KhaozEngine.MapDoc/Spaces/MapSpaceMembershipScratch.cs | `"MapSpaceMembershipScratch.MaxInspectedFaces.1"` | `"MaxInspectedFaces"` |
| KhaozEngine.MapDoc/Spaces/MapSpaceMembershipScratch.cs | `"MapSpaceMembershipScratch.MaxInspectedFaces.2"` | `"MaxInspectedFaces"` |
| KhaozEngine.MapDoc/Spaces/MapSpaceMembershipScratch.cs | `"MapSpaceMembershipScratch.MaxMembershipRooms.1"` | `MapMembershipWorkLimit.RoomsBudget` |
| KhaozEngine.MapDoc/Storage/MapBoundAcquisition.cs | `"MapBoundAcquisition.MaxCandidatePatches.1"` | `"MaxCandidatePatches"` |
| KhaozEngine.MapDoc/Storage/MapComposedSurfaceSource.Admission.cs | `"MapComposedSurfaceSource.Admission.MaxPageMetadataChecks.1"` | `"MaxPageMetadataChecks"` |
| KhaozEngine.MapDoc/Storage/MapComposedSurfaceSource.Admission.cs | `"MapComposedSurfaceSource.Admission.MaxPageMetadataChecks.2"` | `origin.LimitName` |
| KhaozEngine.MapDoc/Storage/MapComposedSurfaceSource.Admission.cs | `"MapComposedSurfaceSource.Admission.MaxPageRangeOperations.1"` | `"MaxPageRangeOperations"` |
| KhaozEngine.MapDoc/Storage/MapComposedSurfaceSource.Admission.cs | `"MapComposedSurfaceSource.Admission.MaxPageRangeOperations.2"` | `origin.LimitName` |
| KhaozEngine.MapDoc/Storage/MapComposedSurfaceSource.Admission.cs | `"MapComposedSurfaceSource.Admission.MaxPageReads.1"` | `"MaxPageReads"` |
| KhaozEngine.MapDoc/Storage/MapComposedSurfaceSource.cs | `"MapComposedSurfaceSource.MaxCandidatePatches.1"` | `"MaxCandidatePatches"` |
| KhaozEngine.MapDoc/Storage/MapDocumentSurfaceSource.cs | `"MapDocumentSurfaceSource.MaxCandidatePatches.1"` | `"MaxCandidatePatches"` |
| KhaozEngine.MapDoc/Storage/MapEffectiveAcquisition.cs | `"MapEffectiveAcquisition.MaxCandidatePatches.1"` | `"MaxCandidatePatches"` |
| KhaozEngine.MapDoc/Storage/MapEffectiveAcquisition.cs | `"MapEffectiveAcquisition.MaxCandidatePatches.2"` | `"MaxCandidatePatches"` |
| KhaozEngine.MapDoc/Storage/MapEffectiveAcquisition.cs | `"MapEffectiveAcquisition.MaxCandidatePatches.3"` | `"MaxCandidatePatches"` |
| KhaozEngine.MapDoc/Storage/MapEffectiveAcquisition.cs | `"MapEffectiveAcquisition.MaxCandidatePatches.4"` | `"MaxCandidatePatches"` |
| KhaozEngine.MapDoc/Storage/MapEffectiveAcquisition.cs | `"MapEffectiveAcquisition.MaxRecordDepth.1"` | `"MaxRecordDepth"` |
| KhaozEngine.MapDoc/Storage/MapEffectiveAcquisition.cs | `"MapEffectiveAcquisition.MaxRecordReads.1"` | `"MaxRecordReads"` |
| KhaozEngine.MapDoc/Storage/MapEffectiveSurfaceSource.cs | `"MapEffectiveSurfaceSource.MaxCandidatePatches.1"` | `"MaxCandidatePatches"` |
| KhaozEngine.MapDoc/Storage/MapEffectiveSurfaceSource.cs | `"MapEffectiveSurfaceSource.MaxWindowRecords.1"` | `WindowRecordsBudget` |
| KhaozEngine.MapDoc/Storage/MapPageBudget.cs | `"MapPageBudget.MaxPageMetadataChecks.1"` | `"MaxPageMetadataChecks"` |
| KhaozEngine.MapDoc/Storage/MapPageBudget.cs | `"MapPageBudget.MaxPageMetadataChecks.2"` | `origin.LimitName` |
| KhaozEngine.MapDoc/Storage/MapPageBudget.cs | `"MapPageBudget.MaxPageRangeOperations.1"` | `"MaxPageRangeOperations"` |
| KhaozEngine.MapDoc/Storage/MapPageBudget.cs | `"MapPageBudget.MaxPageRangeOperations.2"` | `origin.LimitName` |
| KhaozEngine.MapDoc/Storage/MapPageBudget.cs | `"MapPageBudget.MaxPageReads.1"` | `"MaxPageReads"` |
| KhaozEngine.MapDoc/Storage/MapPageBudget.cs | `"MapPageBudget.MaxPageReads.2"` | `"MaxPageReads"` |
| KhaozEngine.MapDoc/Storage/MapScopedAcquisition.cs | `"MapScopedAcquisition.MaxCandidatePatches.1"` | `"MaxCandidatePatches"` |
| KhaozEngine.MapDoc/Storage/MapScopedAcquisition.cs | `"MapScopedAcquisition.MaxCandidatePatches.2"` | `"MaxCandidatePatches"` |
| KhaozEngine.MapDoc/Storage/MapScopedAcquisition.cs | `"MapScopedAcquisition.MaxRecordDepth.1"` | `"MaxRecordDepth"` |
| KhaozEngine.MapDoc/Storage/MapScopedAcquisition.cs | `"MapScopedAcquisition.MaxRecordReads.1"` | `"MaxRecordReads"` |
| KhaozEngine.MapDoc/Storage/MapSurfaceQuery.cs | `"MapSurfaceQuery.MaxCandidatePatches.1"` | `"MaxCandidatePatches"` |
| KhaozEngine.MapDoc/Storage/MapSurfaceSessionState.cs | `"MapSurfaceSessionState.MaxCandidatePatches.1"` | `"MaxCandidatePatches"` |
| KhaozEngine.MapDoc/Support/MapSupportQuery.cs | `"MapSupportQuery.SupportCandidateBuffer.1"` | `"SupportCandidateBuffer"` |
| KhaozEngine.MapDoc/Support/MapSupportSelection.cs | `"MapSupportSelection.MaxSupportIntersections.1"` | `"MaxSupportIntersections"` |
| KhaozEngine.MapDoc/Surfaces/MapEffectiveGeometry.cs | `"MapEffectiveGeometry.MaxPairChecks.1"` | `"MaxPairChecks"` |
| KhaozEngine.MapDoc/Surfaces/MapEffectiveGeometry.cs | `"MapEffectiveGeometry.MaxRefinementFaces.1"` | `"MaxRefinementFaces"` |
| KhaozEngine.MapDoc/Surfaces/MapEffectiveGeometry.cs | `"MapEffectiveGeometry.MaxRefinementVertices.1"` | `"MaxRefinementVertices"` |
| KhaozEngine.MapDoc/Surfaces/MapEffectiveGeometry.cs | `"MapEffectiveGeometry.MaxSourceFacesPerBound.1"` | `"MaxSourceFacesPerBound"` |
| KhaozEngine.MapDoc/Surfaces/MapEffectiveGeometry.cs | `"MapEffectiveGeometry.MaxSourceFacesPerBound.2"` | `"MaxSourceFacesPerBound"` |
| KhaozEngine.MapDoc/Surfaces/MapPartialPaintCompiler.cs | `"MapPartialPaintCompiler."+caller` | `name` |
| KhaozEngine.MapDoc/Surfaces/MapPartialPaintCompiler.cs | `"MapPartialPaintCompiler.MaxContextPatches.1"` | `"MaxContextPatches"` |
| KhaozEngine.MapDoc/Surfaces/MapPartialPaintCompiler.cs | `"MapPartialPaintCompiler.MaxContextPatches.1"` | `origin.LimitName` |
| KhaozEngine.MapDoc/Surfaces/MapSurfaceCompiler.cs | `"MapSurfaceCompiler.MaxFacesPerPatch.1"` | `"MaxFacesPerPatch"` |
| KhaozEngine.MapDoc/Water/MapWaterBoundReads.cs | `"MapWaterBoundReads.CellFaces"` | `"MaxSourceFacesPerBound"` |
| KhaozEngine.MapDoc/Water/MapWaterBoundReads.cs | `"MapWaterBoundReads.ChunkCells"` | `"MaxSourceFacesPerBound"` |
| KhaozEngine.MapDoc/Water/MapWaterBoundReads.cs | `"MapWaterBoundReads.ChunkFaces"` | `"MaxSourceFacesPerBound"` |
| KhaozEngine.MapDoc/Water/MapWaterBoundReads.cs | `"MapWaterBoundReads.RowCells"` | `"MaxSourceFacesPerBound"` |
| KhaozEngine.MapDoc/Water/MapWaterBoundReads.cs | `"MapWaterBoundReads.RowFaces"` | `"MaxSourceFacesPerBound"` |
| KhaozEngine.MapDoc/Water/MapWaterBoundReads.cs | `"MapWaterBoundReads.RunCells"` | `"MaxSourceFacesPerBound"` |
| KhaozEngine.MapDoc/Water/MapWaterBoundReads.cs | `"MapWaterBoundReads.RunFaces"` | `"MaxSourceFacesPerBound"` |
| KhaozEngine.MapDoc/Water/MapWaterResourceCell.cs | `"MapWaterResourceCell.MaxEmittedVertices"` | `"MaxEmittedVertices"` |
| KhaozEngine.MapDoc/Water/MapWaterScopedCompiler.cs | `"MapWaterScopedCompiler.MaxCells.1"` | `"MaxCells"` |
| KhaozEngine.MapDoc/Water/MapWaterScopedCompiler.cs | `"MapWaterScopedCompiler.MaxCells.2"` | `"MaxCells"` |
| KhaozEngine.MapDoc/Water/MapWaterScopedCompiler.cs | `"MapWaterScopedCompiler.MaxEmittedVertices.1"` | `"MaxEmittedVertices"` |
| KhaozEngine.MapDoc/Water/MapWaterWorkBudget.cs | `"MapWaterWorkBudget.MaxBoundFaces.1"` | `"MaxBoundFaces"` |
| KhaozEngine.MapDoc/Water/MapWaterWorkBudget.cs | `"MapWaterWorkBudget.MaxPairChecks.1"` | `"MaxPairChecks"` |
| KhaozEngine.MapDoc/Water/MapWaterWorkBudget.cs | `"MapWaterWorkBudget.MaxPieceVertices.1"` | `"MaxPieceVertices"` |
| KhaozEngine.MapDoc/Water/MapWaterWorkBudget.cs | `"MapWaterWorkBudget.MaxPieces.1"` | `"MaxPieces"` |
| KhaozEngine.MapDoc/Water/MapWaterWorkBudget.cs | `"MapWaterWorkBudget.name.1"` | `name` |
| KhaozEngine.MapDoc/Water/MapWaterWorkBudget.cs | `"MapWaterWorkMeter.Traversal"` | `nameof(MapWaterCompileLimits.MaxBoundCells)` |

### Decode gates

`ImageDecodeAdmission` publishes the bounded header estimate at `ImageRgba.MaxPeakBytes.1`.
If the native allocator refuses an allocation, the same gate reports the attempted live bytes,
including the RGBA destination and any realloc overlap. Both checks use the caller's allowance
and its originating profile fields.

The gate takes the larger of the native and managed live heap stages for the encoded layout.
Each tracked allocation uses the 32-byte bookkeeping bound
`KHAOZ_IMAGE_ALLOCATION_HEADER_BYTES`. The caller allowance remains the native allocator's
hard cap. Fixed call stack and system allocator metadata are outside these heap estimates.

- **PNG** first validates complete chunk framing through IEND. The declared length of each
  chunk must fit the input. The model, count and decoders use that envelope, and trailing bytes
  beyond IEND do not contribute to decoder scratch. PNG adds a filter byte per packed row. Adam7 sums the nonempty passes with their own row
  widths. Native inflates only the exact scanline payload. Reconstruction holds the inflated
  rows, its raster and two packed filter rows, and Adam7 also holds the full interleaved raster.
  Native frees the inflated rows before palette or channel conversion. The estimate charges
  the final format conversion, including simultaneous RGBA16 and RGBA8 during depth reduction.
  Grayscale reserves a possible transparency channel.
- **Managed PNG** starts IDAT storage at the larger of 4,096 bytes and the first nonempty chunk.
  IDAT growth charges both blocks. The port also holds its read transfer array at twice the
  largest request that grew it, including old and new arrays during growth. Inflation starts
  from its non-interlaced row guess and doubles as needed, charging the old and new blocks.
  The inflated allocation stays live through reconstruction and palette conversion. A
  count-only DEFLATE pass walks the IDAT chunks before managed pixel decode. It counts surplus
  inflated bytes as well and uses that length to price the same growth stages. Native ignores
  bytes that would inflate beyond the scanlines, including an invalid DEFLATE remainder.
- **JPEG** charges the whole MCU-padded component planes and alignment, the resampling rows,
  the RGBA8 output, and the 20,480-byte fixed workspace reserve. Progressive frames add two
  coefficient bytes per padded sample plus their own plane alignment. Native releases
  coefficients before resampling and uses the larger of those stages. StbImageSharp retains
  coefficients through resampling and conversion, so its stage includes both.
- **Encoded bytes and delivery** are accounted for by their owners. Native borrows its input
  and reserves the caller destination throughout decode. The managed estimate charges its
  `encoded.ToArray()` as well as simultaneous unmanaged and managed RGBA at final copy.
  Strict glTF and map material reservations pass the evaluated decoder demand into decode
  so the managed count runs once per logical image in a strict glTF load. Admission and decode
  use the native reader's image rows and look up each texture's demand by its image index. The
  native reader borrows the pinned model snapshot and shares image ranges with the managed decoder.
  Managed PNG evaluation uses the fixed decode ceiling. Reservation checks the live balance. Composed loaders account
  for their own model or defensive resource copy and retained RGBA separately.

`ImageDecodeAdmission.PeakBytesFor` uses the layout estimate to gate both providers. The
managed PNG pass adjusts the gate's requested bytes when surplus needs more memory.
The JPEG gate adds the fixed workspace reserve to `maxPeakBytes`, saturating at
`long.MaxValue`. PNG uses the supplied allowance directly. Both paths refuse a budget
below the evaluated demand before pixel decode. CgBI PNG and JPEG frame types that the
decoder cannot read return the typed unsupported result.

| Source | Site expression | Limit expression |
| --- | --- | --- |
| KhaozEngine.Render2D/ImageDecodeAdmission.cs | `"ImageRgba.MaxPeakBytes.1"` | `"MaxPeakBytes"` |
| KhaozEngine.Render2D/ImageRgba.cs | `"ImageRgba.MaxImageBufferPixels.1"` | `"MaxImageBufferPixels"` |
| KhaozEngine.Render2D/ImageRgba.cs | `"ImageRgba.MaxImagePixels.1"` | `"MaxImagePixels"` |
| KhaozEngine.Render3D/Models/GltfDecodeAdmission.cs | `"GltfDecodeAdmission.5999.1"` | `budget.Limits.MaxVertices>=budget.Limits.MaxIndices?"MaxVertices":"MaxIndices"` |
| KhaozEngine.Render3D/Models/GltfDecodeAdmission.cs | `"GltfDecodeAdmission.7136.1"` | `components==1?"MaxIndices":"MaxVertices"` |
| KhaozEngine.Render3D/Models/GltfDecodeAdmission.cs | `"GltfDecodeAdmission.MaxImageBufferPixels.1"` | `"MaxImageBufferPixels"` |
| KhaozEngine.Render3D/Models/GltfDecodeAdmission.cs | `"GltfDecodeAdmission.MaxImagePixels.1"` | `"MaxImagePixels"` |
| KhaozEngine.Render3D/Models/GltfDecodeAdmission.cs | `"GltfDecodeAdmission.MaxImages.1"` | `"MaxImages"` |
| KhaozEngine.Render3D/Models/GltfDecodeAdmission.cs | `"GltfDecodeAdmission.MaxIndices.1"` | `"MaxIndices"` |
| KhaozEngine.Render3D/Models/GltfDecodeAdmission.cs | `"GltfDecodeAdmission.MaxPeakBytes.1"` | `"MaxPeakBytes"` |
| KhaozEngine.Render3D/Models/GltfDecodeAdmission.cs | `"GltfDecodeAdmission.MaxPeakBytes.2"` | `"MaxPeakBytes"` |
| KhaozEngine.Render3D/Models/GltfDecodeAdmission.cs | `"GltfDecodeAdmission.MaxPeakBytes.3"` | `"MaxPeakBytes"` |
| KhaozEngine.Render3D/Models/GltfDecodeAdmission.cs | `"GltfDecodeAdmission.MaxVertices.1"` | `"MaxVertices"` |
| KhaozEngine.Render3D/Models/GltfDecodeAdmission.cs | `"GltfDecodeAdmission.MaxVertices.2"` | `"MaxVertices"` |
| KhaozEngine.Render3D/Models/GltfDecodeBudget.cs | `"GltfDecodeBudget.MaxPeakBytes.1"` | `"MaxPeakBytes"` |
