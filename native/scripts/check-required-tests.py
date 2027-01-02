#!/usr/bin/env python3
"""Refuse missing, skipped or failing managed native and CTest cases."""

import argparse
from collections import Counter
import hashlib
import json
from pathlib import Path
import runpy
import struct
import sys
import xml.etree.ElementTree as ET

# Callers load this file with runpy, which leaves this folder off the import path.
sys.path.insert(0, str(Path(__file__).resolve().parent))
from native_gpu_fault_parts import FAULT_PARTS, required_rows_by_part
from native_separate_tests import SEPARATE_TESTS
from native_source import NATIVE
from native_stage import domain_set

RENDER_FAULT_SUITE = "managed-gpu-render-faults"
CTEST_SUITES = {"ctest", "ctest-gpu-abi", "ctest-gpu"}

TILE_FQN = "KhaozEngine.Tests.WorldData.TileTraceTests.TileTraceMatchesGolden"
TILE_CTEST = "worlddata.TilesTrace"
TILE_CONTROL = "40ea63a26253e5a403e07a9e9f2bac171584e76d"
TILE_TREE = "3b4e191b6492f79e6927414efc2c15cbb841d71a"
TILE_FAMILIES = (
    "Protocol", "W0c", "Manifest", "Migration", "Metadata", "Region", "Catalog", "Live", "Identity", "Scope", "Edit",
    "Unload", "Delete", "Reload", "Coordinates", "Ground", "Collision", "Pathfinder", "Placement", "Walk", "Boxes",
    "Water", "Clearance", "Channels", "Cover",
)
TILE_ACTIVE = (1, 3, 4, 5, 6, 7, 9, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25)
TILE_RESIDENCY = (11, 12, 13, 14)
# Opcode, first step, last step, then the executing sides in order.
TILE_COMMON = (
    (1, 1, 2, "managed", "native"),
    (3, 2001, 2042, "managed", "native-header"),
    (4, 3001, 3001, "managed", "native-header"),
    (4, 3005, 3006, "managed", "native-header"),
    (5, 4001, 4069, "managed", "native-metadata"),
    (6, 5001, 5105, "managed", "native-region"),
    (7, 6001, 6127, "managed", "native-schema"),
    (7, 6201, 6255, "managed", "native-catalog"),
    (9, 8001, 8007, "managed", "native-identity"),
    (11, 10001, 10003, "managed", "native-handover"),
    (12, 11001, 11003, "managed", "native-handover"),
    (13, 12001, 12002, "managed", "native-handover"),
    (14, 13001, 13002, "managed", "native-handover"),
)
TILE_PENDING = (
    (2, 1001, 1006, "managed"),
    (4, 3002, 3004, "managed"),
)
TILE_COMMON_DIGEST = "8d0d8ca4eef3e7f42641dc37f0a37afe74c3a1ae5ef5118fbdd1984446fadcab"
TILE_PENDING_DIGEST = "3822eb2b332e3b0668778bf68cc1209866d1e86c180e005254449bd4ca501f07"
TILE_SEGMENTS = (
    14001, 14100, 15001, 15100, 15200, 15300, 16001, 16100, 16200, 16300, 17001, 17100, 18001, 19001, 19100, 20001,
    20100, 20200, 21001, 21100, 22001, 22100, 22200, 22300, 22400, 22500, 23001, 23100, 23200, 23300,
    24001, 24021,
    24100,
)
# First and last step of each landed segment, one per line.
TILE_LANDED = (
    (14001, 14014),
    (14100, 14115),
    (15001, 15015),
    (15100, 15105),
    (15200, 15207),
    (15300, 15309),
    (16001, 16008),
    (16100, 16114),
    (16200, 16209),
    (16300, 16308),
    (17001, 17012),
    (17100, 17106),
    (18001, 18011),
    (19001, 19009),
    (19100, 19111),
    (20001, 20008),
    (20100, 20109),
    (20200, 20209),
    (21001, 21007),
    (21100, 21109),
    (22001, 22008),
    (22100, 22108),
    (22200, 22207),
    (22300, 22310),
    (22400, 22413),
    (22500, 22509),
    (23001, 23019),
    (23100, 23114),
    (23200, 23216),
    (23300, 23317),
    (24001, 24020),
    (24021, 24029),
    (24100, 24116),
)
TILE_COMPANIONS = {
    "managed": {
        "callbacks": "TileTraceTests.TileTraceMatchesGolden",
        "residency": "TileTraceTests.TileTraceMatchesGolden",
        "selection": "TileNativeWorldTests.EqualCatalogsReuseTheVersionAndRememberTheLastSelection",
        "capture": "TileNativeWorldTests.AnUncertainPrepareReturnsToTheShownBasisAndKeepsEarlierHolds(basis: \"shown\")",
        "unchanged": "TileRendererLeaseTests.ARendererCanReadItsVersionWhileTheDocumentPreparesShowsAndAbandons",
        "retirement": "TileRendererLeaseTests.ASecondDisposeLeavesTheNextLeaseAlone",
        "directEdit": "TileNativeWorldTests.IncrementalQuestionsMatchTheManagedWorldAndAFreshNativeTwin",
        "adoption": "TileNativeWorldTests.AnUncertainPublishRecoversTheVersionNativeAlreadyShows(hasShown: True)",
        "repair": "TileNativeWorldCauseTests.AnAbandonedPrepareRetriesTheCurrentCatalogAndKnownRegionEdits(deleteKnown: False)",
        "knownDeletion": "TileNativeWorldCauseTests.AnAbandonedPrepareRetriesTheCurrentCatalogAndKnownRegionEdits(deleteKnown: True)",
        "reload": "TileNativeWorldCauseTests.LoadingAKnownRegionRemovesItsSourceWithResidencyCause",
        "layout": "TileLayoutTests.RecordsMatchC11Layout",
        "refusal": "TileNativeWorldTests.TranslatingAFullVersionFieldsRefusalAlwaysReleasesItsDetail(wrongReason: null)",
        "refusalUnknown": "TileNativeWorldTests.TranslatingAFullVersionFieldsRefusalAlwaysReleasesItsDetail(wrongReason: 4294967295)",
        "lineage": "TileNativeWorldTests.StaleBaseAbandonsHiddenVersionsAndResetsOnlyForAForeignShow(foreignShown: True, duringPublish: False)",
        "missing": "TileFormatParityTests.ReuseAndMissPrecedeFileIoAndFailedLoadKeepsThePublishedBody",
        "owner": "TileFormatParityTests.DuplicateOwnerWinsBeforeBrokenThirdCatalog",
        "canonical": "TileFormatParityTests.CanonicalTreeSurvivesIndependentReconstruction",
        "migrated": "TileFormatParityTests.LegacyTreeRestoresPlaneHeightBeforeReconstruction",
        "normalized": "TileFormatParityTests.NoncanonicalLayersNormalizeOnForcedSave",
        "streaming": "TileFormatParityTests.ComparisonReadsPreserveAuthoredSavesAndRollback",
        "productHold": "TileNativeWorldTests.TwoHoldsOutliveEndAndCopiesOfAHoldEndTogether",
        "rawHandover": "TileNativeWorldTests.RawHeaderAndDuplicateObjectRowsSurviveReadback",
        "productRefresh": "TileProductReadTests.EarlierPairStaysOnItsPublicationAcrossRefreshAndDisposal",
        "productAccess": "TileNativeWorldTests.PlaneCountRefusalPreservesItsFieldsAndThePreviousVersion",
        "productCheckpoint": "TileProductCheckpointTests.OneBorrowKeepsEveryProductOnTheSameEdit",
        "strictOwner": "TileLatticeParityTests.StrictOwnerStopsAtKnownUnloaded",
        "farHeight": "TileLatticeParityTests.HeightsFollowTheLiveReadPastTheLattice",
        "unsuppliedBase": "TileLowestParityTests.FullDomainIncludesTheUnsuppliedBase",
        "liveLowest": "TileLowestParityTests.RangesFollowTheLiveScanAcrossSeamsAndLimits",
        "raisedBox": "TileBoxParityTests.RaisedBoxSkipsGroundLowering",
        "liveBoxes": "TileBoxParityTests.BoxesFollowTheLivePlacementOfEverySlot",
        "limitBoxes": "TileBoxParityTests.SuppliedBoxesFollowTheLiveOnesToTheFloatLimits",
        "heldBoxes": "TileBoxParityTests.HeldBoxesKeepTheirSlotsThroughEdits",
        "deckOrder": "TilePhysicsRowsParityTests.DeckProjectionUsesStablePlacementOrder",
        "heldPhysicsRows": "TilePhysicsRowsParityTests.HeldRowsKeepBothPassesThroughEdits",
        "authoredSplit": "TileCellsParityTests.MissingOverlayKeepsAuthoredDiagonal",
        "liveCells": "TileCellsParityTests.EveryShapeTurnAndSettingByteMatchesTheLiveCell",
        "localMesh": "TileMeshParityTests.MeshKeepsOrderedRegionLocalVertices",
        "liveMesh": "TileMeshParityTests.WholeRegionMeshMatchesTheLiveBuildAcrossItsSeams",
        "drawnSplit": "TileDrawnParityTests.DrawnHeightDoesNotInterpolateAcrossTheSplit",
        "liveDrawn": "TileDrawnParityTests.SamplesFollowTheLiveSurfaceAcrossCutsAndSeams",
        "rayCrossing": "TileGroundRayParityTests.EqualCrossingVisitsZFirst",
        "liveRays": "TileGroundRayParityTests.RaysFollowTheLivePickAcrossCutsAndSeams",
        "mapAdmission": "TileMapParityTests.MapRejectsWorldAndReaderWriterSubstitution",
        "mapCopy": "TileMapParityTests.CopiesKeepTheLiveKeyOrderAndFlagsAfterLaterPatchesAndTeardown",
        "farWall": "TileMovementParityTests.DestinationWallStopsAnOtherwiseOpenStep",
        "everyFlag": "TileMovementParityTests.EachFlagNearABodyAnswersAsTheLiveMap",
        "hiddenGround": "TileBakeParityTests.FullBakeRetainsHiddenGroundAndDropsSpill",
        "liveBake": "TileBakeParityTests.EveryKindAndTurnAlongTheSeamsMatchesTheLiveBake",
        "failedBake": "TileBakeParityTests.FailedBakesNameTheirRegionAndLeaveTheWorldReadable",
        "onePlane": "TileRebakeParityTests.RebakeTouchesOnlyTheRequestedPlaneOfExistingKeys",
        "liveRebake": "TileRebakeParityTests.EveryRebakeAlongTheSeamsMatchesTheLiveOne",
        "freeSlot": "TileRebakeParityTests.ReplayedOperationsGiveTheLiveOrderThroughAnEarlierFreeSlot",
        "failedRebake": "TileRebakeParityTests.FailedRebakesKeepThePriorMapThatTheFrozenOneHasHalfChanged",
        "keptView": "TileBakeBridgeTests.RebakePreservesPreviouslyReturnedRegions",
        "installedSteps": "TileBakeBridgeTests.BothBakesInstallEveryStepAsTheOracle",
        "refusedRebake": "TileBakeBridgeTests.RebakesThatNeverRanStayApartAndChangeNothing",
        "resultRelease": "TileBakeBridgeTests.EveryExitReleasesItsBlocksAndItsEdit",
        "unchangedEdits": "TileBakeBridgeTests.EditsThatChangeNothingKeepAPreparedRebakeAndAllocateNothing",
        "reusedPath": "TilePathWireParityTests.ReusedWorkspaceRejectsTheOldPath",
        "pathStorage": "TilePathWireParityTests.ShortSharedOrDamagedStorageLeavesTheEarlierPathReadable",
        "pathScratch": "TilePathBridgeTests.ScratchKeepsPriorPathsAndCumulativeCounters",
        "pathSteps": "TilePathBridgeTests.PathStepsAnswerAsTheOracleExceptTheLargestWindow",
        "pathRefused": "TilePathBridgeTests.SearchesWithoutAWindowTakeANewIdAndRefusedOnesChangeNothing",
        "pathFailedRead": "TilePathBridgeTests.FailedReadsReleaseTheArraysAndTheNextSearchStartsClean",
        "pathMemory": "TilePathBridgeTests.WarmScratchStopsAllocatingTheSearchArrays",
        "placementMatrix": "TilePlacementParityTests.MatrixKeepsUnsnappedPortableYaw",
        "livePlacements": "TilePlacementParityTests.SuppliedPlacementsFollowTheLiveOnesAtEveryTurnAndOffset",
        "attachedPlacements": "TilePlacementParityTests.AttachedPlacementsFollowTheirSlotThroughCatalogEdits",
        "walkOverhang": "TileWalkRowsParityTests.OverhangBelongsToItsOriginalSlot",
        "liveWalkRows": "TileWalkRowsParityTests.RowsFollowTheLivePlacementOfEverySurfaceSlot",
        "heldWalkRows": "TileWalkRowsParityTests.HeldRowsKeepTheirCatalogThroughEdits",
        "walkLanding": "TileWalkParityTests.WalkRayKeepsTheNearestCoveredPoint",
        "liveWalkQueries": "TileWalkParityTests.QueriesFollowTheLiveSurfacesAcrossTurnsAndSeams",
        "probeForms": "TileProbeParityTests.GenericTurnsAnswerInTheFormsThatThisRuntimeShows",
        "liveMasks": "TileWaterMaskParityTests.MasksFollowTheLiveCutsAcrossShapesAndDensities",
        "liveWater": "TileWaterParityTests.BodiesFollowTheLiveCollectionAcrossSeamsAndPlanes",
        "planFirstUse": "TilePlanParityTests.PlanRetainsFirstUseAcrossCatalogReplacement",
        "liveSchedules": "TilePlanParityTests.SchedulesFollowTheLoadsOfTheLiveCheck",
        "ownedClearance": "TileClearanceParityTests.ResultOutlivesItsPlanAndOwnsEveryIdentifier",
        "farTurns": "TileClearanceParityTests.GenericTurnsFarFromTheOriginMatchTheLiveCheck",
        "preCallback": "TileClearanceBridgeTests.AcquisitionUsesThePreCallbackWorldAndOwnsEachReturn",
        "sourceFailures": "TileClearanceBridgeTests.ArgumentFailuresBecomeFindingsAndOthersLeaveAsTheSameObject",
        "managedOnly": "TileClearanceBridgeTests.WorldsThatOnlyTheManagedCheckTakesThrowATypeOfTheirOwn",
        "noDemand": "TileClearanceBridgeTests.AWorldWithoutRulesNeedsASourceButAsksItNothing",
        "clearanceRelease": "TileClearanceBridgeTests.EveryExitReleasesItsPlanAndItsResult",
    },
    "native": {
        "format": "TilesFormat",
        "restart": "TilesCatalogFailure",
        "layout": "TilesLayout",
        "refusal": "TilesWire",
        "product": "TilesProductRead",
        "lattice": "TilesLattice",
        "lowest": "TilesLowest",
        "boxes": "TilesBoxes",
        "physicsRows": "TilesPhysicsRows",
        "cells": "TilesCells",
        "mesh": "TilesMesh",
        "drawn": "TilesDrawn",
        "groundRay": "TilesGroundRay",
        "map": "TilesMapAbi",
        "movement": "TilesMovement",
        "bake": "TilesBake",
        "rebake": "TilesRebake",
        "path": "TilesPath",
        "pathWire": "TilesPathWire",
        "placement": "TilesPlacement",
        "walkRows": "TilesWalkRows",
        "walk": "TilesWalk",
        "waterMask": "TilesWaterMask",
        "water": "TilesWater",
        "geometry": "TilesGeometry",
        "solid": "TilesSolid",
        "probe": "TilesProbe",
        "plan": "TilesPlan",
        "clearanceRules": "TilesClearanceRules",
        "clearance": "TilesClearance",
        "groundChannels": "TilesGroundChannels",
        "catalogChannels": "TilesCatalogChannels",
        "walkChannels": "TilesWalkChannels",
        "objectChannels": "TilesObjectChannels",
        "cover": "TilesCover",
        "coverChannel": "TilesCoverChannel",
        "interiors": "TilesInteriors",
    },
}
TILE_REPLAY_INPUTS = ("nativeInput",)
TILE_STEP_LIST = "required-product-steps.tsv"
TILE_STEP_FIELDS = ("opcode", "segment", "step", "operation", "case", "pair", "phase")
TILE_FIELD_WIDTHS = {1: 1, 2: 1, 3: 2, 4: 4, 5: 8, 6: 2, 7: 4, 8: 8, 9: 4, 10: 8, 11: None, 12: None, 13: 32, 14: 1,
                     16: None}
LOADER_CLASS = "KhaozEngine.Tests.Native.NativeLoaderTests."
GPU_CLASS = "KhaozEngine.Tests.Gpu.VulkanCandidate.CandidateTests."
COMPUTE_REFUSAL_CLASS = "KhaozEngine.Tests.Gpu.VulkanCandidate.SharedComputeRecordingRefusalTests."
TEXTURED_GOLDEN_IDENTITIES = {
    "vulkan-textured-candidate": ("candidate", "CppVulkanProvider", "CppGpuDevice"),
}
TEXTURED_GOLDEN_CASES = {
    "KhaozEngine.Tests.Gpu.GoldenSnapshotTests.Golden3D_TexturedMesh",
    "KhaozEngine.Tests.Gpu.GoldenSnapshotShaderTraceTests.Golden3D_TexturedMeshUsesOnlyBundledShaders",
}
PAIRED_RENDERER_CASES = {
    f"KhaozEngine.Tests.Gpu.NativeRendererParityTests.{method}({argument}: {value})"
    for method, argument in (
        ("ManagedCaptureControlReachesFullResolutionComparison", "differentMesh"),
        ("PairedCaptureChecksTheRealPacketsBeforeRecordingNative", "changeNativeInput"),
    )
    for value in ("False", "True")
}
P1_NATIVE_RENDERER_ALTERNATES = {
    "Golden_AtmosphereOffMatchesExistingScene",
    "Golden3D_OutlineToggle_DoesNotFlip",
}
P1_NATIVE_RENDERER_SCENES = {
    "DefaultPost_RendersUprightWithoutOutline",
    "Golden_AtmosphereOffMatchesExistingScene",
    "Golden3D_FixedAsymmetricScene",
    "Golden3D_OutlineToggle_DoesNotFlip",
    "Golden3D_PerspectiveOutline",
    "Golden3D_TexturedMesh",
}
P1_PACKED_IMAGE_CASES = {
    'KhaozEngine.Tests.Gpu.NativeRendererPackedImageTests.PreparedImagesMatchManagedUploads'
    f'(name: "{name}", alternate: {alternate})'
    for name in P1_NATIVE_RENDERER_SCENES
    for alternate in (("False", "True") if name in P1_NATIVE_RENDERER_ALTERNATES else ("False",))
}
P1_FRAME_CLASS = "KhaozEngine.Tests.Gpu.NativeRendererFirstFrameTests."
P1_FRAME_CASES = {
    P1_FRAME_CLASS + f'P1SceneMatchesManagedPixels(name: "{name}", alternate: {alternate})'
    for name in P1_NATIVE_RENDERER_SCENES
    for alternate in (("False", "True") if name in P1_NATIVE_RENDERER_ALTERNATES else ("False",))
} | {
    P1_FRAME_CLASS + f'P1SceneMatchesGolden(name: "{name}")'
    for name in P1_NATIVE_RENDERER_SCENES
} | {
    P1_FRAME_CLASS + "HostTargetMismatchRefusesBeforeRecording(format: B8G8R8A8UNorm)",
    P1_FRAME_CLASS + "NativeSnapshotReturnsTheSecondFrameByDefault(width: 32)",
    P1_FRAME_CLASS + "TemporalSizingUpscalesWithAaOff(preset: Performance)",
    P1_FRAME_CLASS + 'TheCloseUpAtRangeKeepsItsPrecision(label: "far_close_up")',
    "KhaozEngine.Tests.Gpu.NativeSceneRecordingScissorTests.ManagedScissorAfterNativeSceneUsesTheReboundTarget(extent: 16)",
} | {
    P1_FRAME_CLASS + f"AnObserverFailureIsReportedOnceTheFrameIsRecorded(renderer: {renderer})"
    for renderer in ("Managed", "Native")
} | {
    P1_FRAME_CLASS + f"OffscreenCasterStaysInUpload(frustumCulling: {enabled})"
    for enabled in ("True", "False")
} | {
    f'KhaozEngine.Tests.Gpu.NativeRendererRosterTests.AssetGapRefusesItsFirstRecord(drawnAs: "{drawn_as}")'
    for drawn_as in ("model", "bounded water", "silhouette", "overlay", "outline", "skinned outline")
}
P1_RIGID_ROW_CASES = {
    'KhaozEngine.Tests.Gpu.NativeRendererPackedImageTests.RigidRowsMatchWhenSubmissionChangesBeforePrepare'
    f'(releasedMesh: {released})'
    for released in ("False", "True")
}
P4_OUTPUT_CLASS = "KhaozEngine.Tests.Gpu.NativeRendererOutputTests."
P4_OUTPUT_CASES = {
    P4_OUTPUT_CLASS + 'MsaaClearOnlyFrameReplacesThePreviousBackground(samples: 4)',
    P4_OUTPUT_CLASS + 'OutputRouteMatchesManagedPixels(fixture: "Golden3D_HdrOff_MatchesLegacyChain", '
    'label: "scene3d_hdr_off", samples: 1)',
    P4_OUTPUT_CLASS + 'OutputRouteMatchesManagedPixels(fixture: "Golden3D_HdrMsaa", label: "scene3d_hdr_msaa", samples: 4)',
    P4_OUTPUT_CLASS + 'DownsampledOutputMatchesManagedPixels(label: "ssaa_hdr_edge", supersample: True, hdr: True, samples: 1)',
    P4_OUTPUT_CLASS + 'DownsampledOutputMatchesManagedPixels(label: "fixed_mips_ldr", supersample: False, hdr: False, samples: 1)',
    P4_OUTPUT_CLASS + 'DownsampledOutputMatchesManagedPixels(label: "fixed_mips_msaa_hdr_edge", supersample: False, '
    'hdr: True, samples: 4)',
} | {
    f'KhaozEngine.Tests.Gpu.NativeRendererWindowFormatTests.ABgraTargetMatchesManagedPixels(route: "{route}")'
    for route in ("hdr_bloom", "ldr_msaa", "upscaled", "split", "fused")
}
P4_POST_CASES = {
    'KhaozEngine.Tests.Gpu.NativeRendererPostTests.PostChainMatchesManaged'
    f'(effect: "{effect}")'
    for effect in ("hdr_bloom", "ldr_bloom", "grade", "palette", "dither", "fxaa", "msaa_fxaa", "msaa_fallback",
                   "combined", "ldr_combined")
} | {
    "KhaozEngine.Tests.Gpu.NativeRendererPostTests."
    "BloomReadsTheCurrentFrameBeforeMipDownsample(internalWidth: 128, internalHeight: 96)",
} | {
    "KhaozEngine.Tests.Gpu.NativeRendererPostTests.PostFiltersMatchWithInternalDownscale"
    f"(fixedInternal: {fixed})"
    for fixed in ("True", "False")
}
P4_MOTION_CASES = {
    f'KhaozEngine.Tests.Gpu.NativeRendererMotionTests.MotionMatchesTheFirstViewAndSubmittedKeys(sceneName: "{scene}")'
    for scene in ("rigid", "camera", "cut", "rebase", "resize", "repeat", "toggle")
} | {
    f'KhaozEngine.Tests.Gpu.NativeRendererMotionTests.PreviousMotionFollowsSubmissionAcrossASkippedView(middle: "{middle}")'
    for middle in ("active", "disabled", "refused", "late")
} | {
    f'KhaozEngine.Tests.Gpu.NativeRendererMotionTests.DroppedSecondViewLeavesTheRecordedGradeLook(dropped: "{dropped}")'
    for dropped in ("hdr-off", "replaced", "restored", "refused")
} | {
    'KhaozEngine.Tests.Gpu.NativeRendererMotionTests.ACutCountsForTheFirstViewThatCarriesIt(request: "failed preparation")',
    'KhaozEngine.Tests.Gpu.NativeRendererMotionTests.ACutCountsForTheFirstViewThatCarriesIt(request: "handed back")',
} | {
    f'KhaozEngine.Tests.Gpu.NativeRendererMotionTests.LaterViewPublishesCameraAspectOnlyWhenRecorded(outcome: "{outcome}")'
    for outcome in ("dropped", "refused", "throwing", "throwing-first", "recorded")
} | {
    f'KhaozEngine.Tests.Gpu.NativeRendererMotionTests.LaterViewPublishesCameraOriginOnlyWhenRecorded(outcome: "{outcome}")'
    for outcome in ("dropped", "refused", "throwing", "dropped-first", "recorded")
}
SKINNED_FRAME_CASES = {
    "KhaozEngine.Tests.Gpu.NativeSkinnedFrameTests.ASkinnedFrameMatchesManagedAndLeavesTheNextOneAsItWas"
    f'(scenario: "{scenario}", kept: {kept})'
    for scenario, kept in (("one skin", 1), ("shared mesh", 2), ("two materials", 2), ("views", 2), ("shadow only", 1),
                           ("grown bounds", 1), ("culled", 1), ("dissolving", 2), ("cpu skinning", 1), ("far origin", 1),
                           ("second view", 1), ("static light", 1), ("dynamic light", 1), ("past the light budget", 0),
                           ("motion turned on", 2))
}
SKIN_CLASS = "KhaozEngine.Tests.Gpu.NativeRendererSkinTests."
OPAQUE_SKIN_CASES = {
    SKIN_CLASS + f'SkinsMatchManagedOnEveryOutput(row: "{row}", cpuSkinning: {cpu})'
    for row in ("hdr", "ldr", "msaa", "supersampled", "occluded", "lights", "cascade", "far_origin", "later_view", "combined")
    for cpu in ("False", "True")
} | {
    SKIN_CLASS + f'SkinsMatchManagedOnEveryOutput(row: "{row}", cpuSkinning: False)'
    for row in ("arm_per_frame", "arm_per_view")
} | {
    SKIN_CLASS + 'ADeformedSnapshotMatchesManagedAndGolden(fixture: "Golden3D_SkinnedNormalRoughness")',
    SKIN_CLASS + 'AFrameNativeDoesNotDrawLeavesTheNextOneToMatchManaged(part: "bone index", cpuSkinning: True)',
} | {
    SKIN_CLASS + f'AFrameNativeDoesNotDrawLeavesTheNextOneToMatchManaged(part: "{part}", cpuSkinning: {cpu})'
    for part in ("refused", "dropped")
    for cpu in ("False", "True")
} | {
    SKIN_CLASS + f'SkinnedFixturesHoldOnNative(fixture: "{fixture}")'
    for fixture in ("LastOfManySkinnedDraws_StillRenders", "SecondMesh_AfterAFirstMeshDraw_StillRenders",
                    "SkinnedWithReflectedBones_StillRasterizes", "SkinnedRendersUnderMatchViewport_LikeRigid",
                    "TwoInstancesOfSameMesh_EachReadsItsOwnBonePalette", "EachDrawReadsItsOwnBoneSlot_NotTheFirst",
                    "Limb_BuildsUpdatesDrawsAndUnloadsOnDispose", "MultiInstance_SameMesh_FlagOn",
                    "CpuVsGpu_BentPose_Parity_AndBonesMatter", "RestPoseIdentity_GpuMatchesCpu",
                    "TexturedSkinned_CpuVsGpu_Parity", "NormalRoughnessSkinned_CpuVsGpu_Parity",
                    "SkinnedTube_Renders_AndBendingDeformsIt",
                    "tube under a ground decal", "tube under a ground decal on the CPU",
                    "opted out under a shadow map", "opted out under a shadow map on the CPU",
                    "complementary garment", "complementary garment on the CPU",
                    "posed garment", "posed garment on the CPU",
                    "moving body", "moving body on the CPU", "moving body and origin", "moving body and origin on the CPU",
                    "key on another mesh", "key on another mesh on the CPU", "moving garment", "moving garment on the CPU")
}
SKIN_MOTION_CLASS = "KhaozEngine.Tests.Gpu.NativeRendererSkinMotionTests."
SKIN_MOTION_CASES = {
    SKIN_MOTION_CLASS + f'SkinsWriteTheMotionManagedWrites(row: "{row}", cpuSkinning: {cpu})'
    for row in ("motion", "vectors", "ldr", "occluded", "shadows", "origin", "later_view", "combined")
    for cpu in ("False", "True")
} | {
    SKIN_MOTION_CLASS + f"EveryPresetResolvesSkinsLikeManaged(preset: {preset}, fine: {fine}, cpuSkinning: {cpu})"
    for preset in ("Native", "Quality", "Balanced", "Performance", "UltraPerformance")
    for fine in ("False", "True")
    for cpu in ("False", "True")
} | {
    SKIN_MOTION_CLASS + f'AFrameReadsTheLastPosesThatManagedReads(path: "{path}", cpuSkinning: {cpu})'
    for path in ("skipped", "dropped", "refused", "drawn after the record", "switched halfway", "off for a frame", "resized",
                 "cut", "mesh unloaded")
    for cpu in ("False", "True")
}
HIGHLIGHT_CLASS = "KhaozEngine.Tests.Gpu.NativeRendererHighlightTests."
HIGHLIGHT_CASES = {
    HIGHLIGHT_CLASS + f'HighlightsMatchManagedOnEveryOutput(row: "{row}")'
    for row in ("ldr", "bloom", "msaa", "supersampled", "pixelated", "fixed", "motion", "resolved", "upscaled", "origin",
                "later view", "debug view", "combined")
} | {
    HIGHLIGHT_CLASS + f'AFrameDrawsTheHighlightsManagedDraws(path: "{path}")'
    for path in ("none for a frame", "mesh unloaded", "every mesh unloaded", "dropped", "refused", "skinned part", "resized",
                 "samples changed")
} | {
    HIGHLIGHT_CLASS + f"AGroupWhoseMeshIsGoneLeavesTheMasksOfTheGroupBefore(samples: {samples})"
    for samples in (1, 4)
} | {
    HIGHLIGHT_CLASS + f'HighlightFixturesHoldOnNative(fixture: "{fixture}")'
    for fixture in ("hull", "hull queue", "grouped parts", "samples", "near wall", "close wall", "widths", "cutout",
                    "two-sided sheet", "sizes and upscale", "dissolved part", "border over a wall", "ring on a covering wall",
                    "two groups", "conifer", "attached parts", "attached parts reused")
} | {
    HIGHLIGHT_CLASS + f'SkinnedOutlinesMatchManagedOnEveryOutput(row: "{row}", cpuSkinning: {cpu})'
    for row in ("ldr", "msaa", "upscaled", "origin", "later view", "combined", "arm per frame")
    for cpu in ("False", "True") if (row, cpu) != ("arm per frame", "True")
} | {
    HIGHLIGHT_CLASS + f'AFrameDrawsTheSkinnedOutlinesManagedDraws(path: "{path}", cpuSkinning: {cpu})'
    for path in ("none for a frame", "skin unloaded", "dropped", "refused", "bone index")
    for cpu in ("False", "True") if (path, cpu) != ("bone index", "False")
} | {
    HIGHLIGHT_CLASS + f'SkinnedOutlineFixturesHoldOnNative(fixture: "{fixture}", gpuSkinning: {gpu})'
    for fixture in ("rigid and skinned parts", "covered body", "wall", "partial dissolve", "dissolve through geometry",
                    "cutout", "cutout metric", "golden", "bent pose", "outline without a body",
                    "rest body in a bent outline", "garment")
    for gpu in ("False", "True")
} | {
    HIGHLIGHT_CLASS + f'SkinnedOutlineFixturesHoldOnNative(fixture: "{fixture}", gpuSkinning: True)'
    for fixture in ("reused scene", "both arms", "reused poses")
}
CHARACTER_CLASS = "KhaozEngine.Tests.Gpu.NativeRendererCharacterTests."
CHARACTER_SCENE_CASES = {
    CHARACTER_CLASS + f'ACharacterSceneMatchesManagedOnEveryFrame(image: "{image}", cpuSkinning: {cpu})'
    for image, cpu in (("resolved", "False"), ("resolved", "True"), ("msaa", "False"))
}
CHARACTER_CASES = CHARACTER_SCENE_CASES | {
    CHARACTER_CLASS + f'AttachmentSetsHoldOnNative(fixture: "{fixture}")'
    for fixture in ("parts at rest", "posed parts", "moving parts", "parts without a shadow", "replaced mesh",
                    "replaced caller", "reused garment")
} | {
    CHARACTER_CLASS + f'ScenesThatWaitedForCharactersHoldOnNative(fixture: "{fixture}")'
    for fixture in ("blob under its caster", "blob after its caster left", "emissive skin", "crowded lamps on a GPU skin",
                    "crowded lamps on a CPU skin", "caster that vanishes", "caster that stays", "moving casters, hard",
                    "moving casters, soft", "caster gone before its row", "casters in an aged scene", "half dissolved prop",
                    "half dissolved prop, fine history")
}
PROP_CLASS = "KhaozEngine.Tests.Gpu.NativeRendererPropTests."
PROP_CASES = {
    PROP_CLASS + f'PropsMatchManagedOnEveryOutput(row: "{row}")'
    for row in ("bloom", "ldr", "msaa", "resolved", "origin", "combined")
} | {
    PROP_CLASS + f'PropFixturesHoldOnNative(fixture: "{fixture}")'
    for fixture in ("glowing panel", "glow that blooms", "welded facets")
} | {
    PROP_CLASS + f"AnAppliedClusterDrawsWhatItsMergedMeshDraws(kind: {kind})" for kind in ("Managed", "Native")
}
INTERIOR_CLASS = "KhaozEngine.Tests.Gpu.NativeRendererInteriorCutTests."
INTERIOR_CASES = {
    INTERIOR_CLASS + f'ACutMatchesManagedOnEveryOutput(row: "{row}")'
    for row in ("bloom", "ldr", "msaa", "resolved", "origin", "orthographic")
} | {
    INTERIOR_CLASS + f'AViewDrawsTheCutItAsksForPastAnotherOne(between: "{between}")'
    for between in ("dropped", "refused", "later view", "handed back", "direction read")
} | {
    INTERIOR_CLASS + f'InteriorFixturesHoldOnNative(fixture: "{fixture}")'
    for fixture in ("colour", "colour and motion", "no opt in", "opted in miss", "reused scene", "rebased boundary",
                    "cascade", "point", "cascade opt out", "point opt out", "reused shadows", "outline coverage",
                    "extruded hull", "highlight opt out", "reused highlights", "hull below the top", "cell boundaries",
                    "height boundaries", "tile world")
}
GROUND_CLASS = "KhaozEngine.Tests.Gpu.NativeRendererGroundTests."
GROUND_CASES = {
    GROUND_CLASS + f'GroundMatchesManagedOnEveryOutput(row: "{row}")'
    for row in ("bloom", "ldr", "msaa", "resolved", "occluded", "origin", "ortho", "combined")
} | {
    GROUND_CLASS + f'EveryLevelOfEveryGroundLayerEqualsManaged(family: "{family}", width: {width}, height: {height}, '
    f"surfaceWidth: {surface_width}, surfaceHeight: {surface_height})"
    for family, width, height, surface_width, surface_height in (
        ("relief", 20, 12, 8, 16), ("relief", 32, 32, 1, 1), ("splat", 20, 12, 20, 12))
} | {
    GROUND_CLASS + "ASplatLevelIsReadFromTheNativeArrayAndRefusedLikeManaged(width: 20, height: 12)"
} | {
    GROUND_CLASS + "GroundReadsTheShadowMapsOfItsOwnFrame(small: 256, large: 512)"
} | {
    GROUND_CLASS + f'TerrainCastsOnlyWhileTheSceneLetsIt(setting: "{setting}", lights: "{lights}")'
    for setting, lights in (("never", "both"), ("always", "both"), ("changing", "key light"), ("changing", "lamp"))
} | {
    GROUND_CLASS + f'GroundFixturesHoldOnNative(fixture: "{fixture}")'
    for fixture in ("tile world from the south east", "tile world from above", "tile world with checkers",
                    "tile world with a river", "steep wall", "slot lanes", "slot lanes of a relief set", "single layer",
                    "feathered overlay", "normal map", "height blend", "relief set without maps", "feather breakup",
                    "hex tiling by offset", "hex tiling by rotation", "overlay cuts", "many lights",
                    "forest over coarse ground", "water over uneven ground", "Golden3D_SplatShadow", "terrain from above",
                    "terrain at a distance", "terrain in its colours", "terrain at a grazing angle",
                    "terrain with its own sampler", "terrain layers before post", "terrain that casts")
} | {
    GROUND_CLASS + f'TerrainFixturesWithoutAPictureHoldOnNative(fixture: "{fixture}")'
    for fixture in ("albedo levels", "chunk sink", "blobs of props", "unload after the scene")
}
FOLIAGE_CLASS = "KhaozEngine.Tests.Gpu.NativeRendererFoliageTests."
FOLIAGE_CASES = {
    FOLIAGE_CLASS + f'FoliageMatchesManagedOnEveryOutput(row: "{row}")'
    for row in ("bloom", "ldr", "msaa", "resolved", "occluded", "combined", "atmosphere", "origin", "orthographic", "cut")
} | {
    FOLIAGE_CLASS + f'FoliageKeepsTheStateOfManagedFromFrameToFrame(path: "{path}")'
    for path in ("submissions", "dropped", "refused", "later view", "released", "late motion", "resized", "first sight", "disposed",
                 "unloaded", "handed back")
} | {
    FOLIAGE_CLASS + f'FoliageFixturesHoldOnNative(fixture: "{fixture}")'
    for fixture in ("repeated frames", "still against rigid", "wind", "interactor", "separate submissions",
                    "origin change", "height fade", "offset root", "late camera", "late zoom", "aged scene",
                    "wind on small blades", "bend on small blades", "empty culled and disposed", "calm profile", "shiver",
                    "capped shrub", "aged profiles", "wind motion", "interactor motion", "zoom motion", "shiver motion",
                    "prepared motion", "prepared cutout motion", "crowded lamps")
}
FOLIAGE_SHADOW_CLASS = "KhaozEngine.Tests.Gpu.NativeRendererFoliageShadowTests."
FOLIAGE_SHADOW_CASES = {
    FOLIAGE_SHADOW_CLASS + f'CastingPlantsMatchManagedMapsAndPixels(row: "{row}")'
    for row in ("sun", "three cascades", "lamps", "origin", "cut", "company", "company on the cpu", "combined")
} | {
    FOLIAGE_SHADOW_CLASS + f'CastingPlantsRedrawTheMapsInTheFramesOfManaged(path: "{path}")'
    for path in ("come and go", "thinned", "disposed", "dropped", "refused", "later view", "released", "unloaded",
                 "resource released", "anchored shade then light", "anchored released", "anchored part released")
} | {
    FOLIAGE_SHADOW_CLASS + f'FoliageShadowFixturesHoldOnNative(fixture: "{fixture}")'
    for fixture in ("displaced", "camera wind fade", "prepared camera wind fade", "prepared cutout wind fade", "without casters",
                    "cutout", "prepared cutout", "prepared lamp at rest", "prepared lamp with a box", "off camera and removed",
                    "ground cover", "lamp at rest", "aged scene")
}
UPLOAD_CLASS = "KhaozEngine.Tests.Gpu.NativeRendererUploadTests."
UPLOAD_CASES = {
    UPLOAD_CLASS + f"AMeshStagedOverManyUpdatesMatchesManaged(plainFirst: {plain_first})"
    for plain_first in ("True", "False")
} | {
    UPLOAD_CLASS + f'AnUploadComesBackOnceWhereverItEnds(payload: "{payload}", end: "{end}", expected: "{expected}")'
    for payload, ends in (("model", (("the same twice", "00 00 11"), ("first owner cancelled", "00 00 11"))), ("ground", ()),
                          ("plants", (("a part is gone", "0 1"),)))
    for end, expected in (("untouched", "0 1"), ("midway", "0 1"), ("submitted", "0 1"), ("published", "0 1"),
                          ("read by a list", "0 1"), ("scene closed", "0000 1111"), *ends)
} | {
    UPLOAD_CLASS + f"ABorrowedMapKeepsItsReservationUntilItsMeshGoes(closeScene: {close})"
    for close in ("False", "True")
} | {
    UPLOAD_CLASS + f'UploadFixturesHoldOnNative(fixture: "{fixture}")'
    for fixture in ("water", "hidden roof", "focus moved", "handles", "foliage focus", "foliage wind")
} | {
    UPLOAD_CLASS + f"DirectTextureUploadPublishesTheRequestedMipChain(oneLevel: {one_level}, levels: {levels})"
    for one_level, levels in ((False, 3), (True, 1))
}
MAP_UPLOAD_CLASS = "KhaozEngine.Tests.Gpu.NativeRendererMapUploadTests."
MAP_UPLOAD_CASES = {
    MAP_UPLOAD_CLASS + f'AMapThatArrivesInSmallUpdatesMatchesManaged(row: "{row}")' for row in ("plain", "combined")
} | {
    MAP_UPLOAD_CLASS + f'MapFamiliesHoldOnNative(variant: "{variant}", aged: {aged})'
    for variant in ("paint", "props", "roofs", "water", "foliage", "origin")
    for aged in ("False", "True")
} | {
    MAP_UPLOAD_CLASS + f'MapFixturesHoldOnNative(fixture: "{fixture}")'
    for fixture in ("two origins", "a lost patch", "a water notch", "roofs beside a proxy", "two focuses", "closed water",
                    "textured paint", "a roof proxy without its shadow", "aged roof proxies")
} | {
    MAP_UPLOAD_CLASS + f'RoofProxiesHoldOnNative(state: "{state}", mode: {mode}, distance: {distance})'
    for state, mode, distance in (("visible", "AlwaysVisible", 40), ("hidden", "AlwaysHidden", 40), ("mixed", "Auto", 40),
                                  ("midpoint", "AlwaysVisible", 30))
}
SKIN_SHADOW_CLASS = "KhaozEngine.Tests.Gpu.NativeRendererSkinnedShadowTests."
SKIN_SHADOW_CASES = {
    SKIN_SHADOW_CLASS + f'CastingSkinsMatchManagedMapsAndPixels(row: "{row}", cpuSkinning: {cpu})'
    for row in ("casters", "static_light", "dynamic_light", "crowded_lights", "received", "far_origin", "later_view",
                "combined")
    for cpu in ("False", "True")
} | {
    SKIN_SHADOW_CLASS + f'CastingSkinsMatchManagedMapsAndPixels(row: "{row}", cpuSkinning: False)'
    for row in ("occluded", "msaa")
} | {
    SKIN_SHADOW_CLASS + f"TheCascadesAreDrawnWhileASkinCastsAndOnceMoreAfterTheLastOneLeft(cpuSkinning: {cpu})"
    for cpu in ("False", "True")
} | {
    SKIN_SHADOW_CLASS + f'CastingFixturesHoldOnNative(fixture: "{fixture}", cpuSkinning: False)'
    for fixture in ("golden", "static light", "aged scene", "both arms")
} | {
    SKIN_SHADOW_CLASS + f'CastingFixturesHoldOnNative(fixture: "{fixture}", cpuSkinning: {cpu})'
    for fixture in ("dynamic light", "second light", "half dissolve", "off camera under a lamp", "near radius",
                    "exclusion box", "large origin", "off camera under the sun", "outside every map",
                    "garment flags under the sun", "garment flags under a lamp",
                    "shadow only garment under the sun", "shadow only garment under a lamp")
    for cpu in ("False", "True")
} | {
    SKIN_SHADOW_CLASS + f'CasterPolicyFixturesHoldOnNative(fixture: "{fixture}", cpuSkinning: {cpu})'
    for fixture, cpu in (("partial shadow", "False"), ("partial shadow", "True"), ("plain arguments", "False"))
}
LATER_VIEW_CLASS = "KhaozEngine.Tests.Gpu.NativeRendererLaterViewTests."
P4_MOTION_CASES |= {
    LATER_VIEW_CLASS + f'FollowCameraAnswersOnlyTheViewsThatAreDrawn(outcome: "{outcome}")'
    for outcome in ("dropped", "recorded")
} | {
    LATER_VIEW_CLASS + f'AThrowingOriginSetterFixesNothingForTheFirstView(phase: "{phase}")'
    for phase in ("prepare", "record")
} | {
    LATER_VIEW_CLASS + f'TwoViewsRecordIntoOneOpenCommandList(sceneName: "{scene}")'
    for scene in ("lit", "motion", "resolve")
} | {
    LATER_VIEW_CLASS + "ALaterDrawNeedsTheNotedViewport(noted: 32, other: 48)",
}
RESOLVE_CLASS = "KhaozEngine.Tests.Gpu.NativeRendererResolveTests."
P4_RESOLVE_CASES = {
    RESOLVE_CLASS + f'EverySizeAndRouteResolvesLikeManaged(preset: {preset}, route: "{route}", ratio: {ratio})'
    for preset, ratio, routes in (("Native", "1", ("split", "fused")), ("Quality", "0.666666687", ("split", "fused")),
                                  ("Performance", "0.5", ("split", "fused", "alternating")),
                                  ("Performance", "0.347222209", ("capped",)),
                                  ("Native", "1", ("fine",)), ("Performance", "0.5", ("fine",)))
    for route in routes
} | {
    RESOLVE_CLASS + f'TheOpaqueCopyHoldsTheBackgroundAndNoGroundDecal(background: "{background}")'
    for background in ("empty", "starfield", "sky", "atmosphere")
} | {
    RESOLVE_CLASS + f'TheDisplayChainFollowsTheResolve(chain: "{chain}")'
    for chain in ("hdr", "ldr", "hdr-outline", "ldr-outline")
} | {
    RESOLVE_CLASS + f'KeyShadowCertificatesFollowTheStoredVisibility(route: "{route}", preset: {preset})'
    for route, preset in (("split", "Quality"), ("fused", "Quality"), ("fine", "Quality"), ("fine", "Native"))
} | {
    RESOLVE_CLASS + f'ALaterViewLeavesTheResolveAsRecorded(outcome: "{outcome}")'
    for outcome in ("recorded", "resized", "resized fine", "camera", "dropped", "refused", "throwing")
} | {
    RESOLVE_CLASS + f'AFirstViewThatNeverRecordsLeavesTheHistory(outcome: "{outcome}")'
    for outcome in ("dropped", "refused", "throwing")
} | {
    RESOLVE_CLASS + f'ResetsReachTheResolveOnTheirOwnFrame(change: "{change}", reason: {reason})'
    for change, reason in (("resize", "Resize"), ("cut", "CameraCutRequested"), ("jump", "CameraCutDetected"),
                           ("hdr", "DeviceReset"), ("rebase", "None"))
} | {
    RESOLVE_CLASS + "AGapInTheResolveDropsItsHistoryWhileMotionContinues(gap: 3)",
} | {
    RESOLVE_CLASS + f'ACrossfadeKeepsTheSourceManagedKeeps(change: "{change}")'
    for change in ("toggled", "stopped", "stopped-after-later-view")
} | {
    RESOLVE_CLASS + f'TemporalGoldensMatchBothRenderers(golden: "{golden}")'
    for golden in ("temporal_upscale_quality_chart", "temporal_mipbias_checker_performance", "temporal_debug_shimmer")
}
FINE_CLASS = "KhaozEngine.Tests.Gpu.NativeRendererFineTests."
P4_FINE_CASES = {
    FINE_CLASS + f'FineHistoryFollowsAStillFenceAndAPan(preset: {preset})' for preset in ("Native", "Quality")
}
FINISH_CLASS = "KhaozEngine.Tests.Gpu.NativeRendererTemporalFinishTests."
P4_FINISH_CASES = {
    FINISH_CLASS + f"DefaultSettingsWithTemporalAntiAliasingDrawNatively(occlusion: {occlusion})"
    for occlusion in ("False", "True")
} | {
    FINISH_CLASS + f"CountsReachTheNextPreparationOfTheFrameTheyWereSampledOn(detail: {detail}, preset: {preset})"
    for detail, preset in (("Display", "Quality"), ("Fine", "Native"), ("Fine", "Quality"))
} | {
    FINISH_CLASS + "ResolveViewsReplaceTheImageOfTheViewThatResolved"
    f"(detail: {detail}, preset: {preset}, shadows: {shadows})"
    for detail in ("Display", "Fine") for preset, shadows in (("Quality", "ShadowMap"), ("Native", "Off"))
}
EFFECTS_CLASS = "KhaozEngine.Tests.Gpu.NativeRendererScreenEffectsTests."
P4_EFFECTS_CASES = {
    EFFECTS_CLASS + 'DistortionMatchesManagedAndGolden(fixture: "Golden3D_Distortion")',
} | {
    EFFECTS_CLASS + f'DistortionFollowsQueueAndPostRoute(route: "{route}")'
    for route in ("field", "ldr", "wave4")
} | {
    EFFECTS_CLASS + f'TransitionCoversDisplayLinesAndRetainsTheOrigin(style: "{style}")'
    for style in ("solid", "frozen", "invalid", "draws when asked")
} | {
    EFFECTS_CLASS + f'CrossfadeRequiresAnUnchangedResolvedSource(change: "{change}")'
    for change in ("bloom", "msaa", "mips", "bloom_after")
} | {
    EFFECTS_CLASS + f'DroppedPreparationEndsTheCrossfadeHistory(change: "{change}", droppedBefore: {frame})'
    for change, frame in (("bloom", 1), ("motion", 1), ("size", 2))
} | {
    EFFECTS_CLASS + f'DroppedLaterViewKeepsTheCrossfadeHistory(change: "{change}", droppedBefore: {frame})'
    for change, frame in (("bloom", 1), ("size", 2))
}
P7_EFFECTS_CLASS = "KhaozEngine.Tests.Gpu.NativeRendererDebugEffectsTests."
P7_EFFECTS_CASES = {
    P7_EFFECTS_CLASS + 'FillsMatchManagedAndGolden(fixture: "Golden3D_FilledOverlay")',
} | {
    P7_EFFECTS_CLASS + f'DebugEffectsMatchManagedOnEveryOutput(route: "{route}")'
    for route in ("ldr", "hdr and ambient occlusion", "msaa", "supersampled", "temporal upscale", "combined")
} | {
    P7_EFFECTS_CLASS + f'DebugQueuesFollowTheViewThatRecords(path: "{path}")'
    for path in ("dropped", "refused", "second view")
} | {
    P7_EFFECTS_CLASS + f'DebugFixturesHoldOnNative(fixture: "{fixture}")'
    for fixture in ("wire occlusion", "fill over grading")
}
P7_VERTEX_FAULT_CASES = {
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
}
P7_VERTEX_EFFECTS_CLASS = "KhaozEngine.Tests.Gpu.NativeRendererVertexEffectsTests."
P7_EFFECTS_CASES |= {
    P7_VERTEX_EFFECTS_CLASS + f'EffectsMatchManagedAndGolden(fixture: "{fixture}", golden: "{golden}")'
    for fixture, golden in (("Golden3D_AlphaOverlap", "scene3d_alpha_overlap"),
                            ("Golden3D_Beam_DepthInterleaved", "scene3d_beam"), ("Golden3D_Bloom", "scene3d_bloom"))
} | {
    P7_VERTEX_EFFECTS_CLASS + f'VertexEffectsMatchManagedOnEveryOutput(route: "{route}")'
    for route in ("ldr", "hdr and ambient occlusion", "msaa", "supersampled", "temporal upscale", "combined")
} | {
    P7_VERTEX_EFFECTS_CLASS + f'EffectsFollowTheViewThatRecords(path: "{path}")'
    for path in ("dropped", "refused", "second view", "alpha basis")
} | {
    P7_VERTEX_EFFECTS_CLASS + f'EffectFixturesHoldOnNative(fixture: "{fixture}")'
    for fixture in ("display fog", "additive fog", "trail fog", "trail rendering", "textured fog",
                    "fog horizon", "beam over temporal sky", "collision overlay", "textured billboards")
} | {
    "KhaozEngine.Tests.Gpu.NativeRendererOverlayMeshTests.OverlaySlotsAndPixelsMatchManagedThroughGrowth"
    f'(route: "{route}")'
    for route in ("base", "msaa", "temporal")
}
P7_PARTICLE_CLASS = "KhaozEngine.Tests.Gpu.NativeRendererParticleTests."
P7_EFFECTS_CASES |= {
    P7_PARTICLE_CLASS + f'ParticlesMatchManagedAndGolden(fixture: "{fixture}", golden: "{golden}")'
    for fixture, golden in (("Golden3D_ParticlesModern", "scene3d_particles_modern"),
                            ("Golden3D_ParticlesFlipbook", "scene3d_particles_flipbook"),
                            ("Golden3D_HdrEmissiveBloom", "scene3d_hdr_bloom"))
} | {
    P7_PARTICLE_CLASS + f'ParticleRunsAndUploadsMatchAcrossFrames(route: "{route}")'
    for route in ("ldr", "msaa", "supersampled", "combined temporal")
} | {
    P7_PARTICLE_CLASS + f'ParticlesUseTheViewThatRecords(path: "{path}")'
    for path in ("dropped", "refused", "second view")
} | {
    P7_PARTICLE_CLASS + f'ParticleFixturesHoldOnNative(fixture: "{fixture}")'
    for fixture in ("reactive", "history", "disocclusion", "far origin", "flipbook", "flat ground fade", "fog",
                    "ghosting")
}
P7_TEXTURE_EFFECTS_CLASS = "KhaozEngine.Tests.Gpu.NativeRendererTextureEffectsTests."
P7_EFFECTS_CASES |= {
    P7_TEXTURE_EFFECTS_CLASS + 'MeshMipPoliciesMatchManaged(sceneName: "mesh atlas and single level")',
    P7_TEXTURE_EFFECTS_CLASS + 'TexturedBillboardsMatchManagedAndGolden(fixture: "Golden3D_TexturedBillboard_DepthInterleaved")',
} | {
    P7_TEXTURE_EFFECTS_CLASS + f'TexturedBillboardRunsMatchManagedAcrossFrames(route: "{route}")'
    for route in ("msaa", "combined temporal")
}
P7_VERTEX_FAULT_CASES |= {
    "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.RefusedTextureUploadLeavesItsSlotAvailableForRetry(fault: 122)",
} | {
    f'KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.UnpublishedBillboardTextureLeavesItsSets(path: "{path}")'
    for path in ("idle", "prepared", "between frames")
}
P7_VERTEX_FAULT_CASES |= {
    "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.RefusedParticleResourceKeepsTheRecordedFrame"
    f"(growth: {growth}, fault: {fault}, creation: {creation})"
    for growth, fault, creations in (
        ("False", 114, (1, 2)), ("False", 112, (1,)), ("False", 111, (1,)),
        ("False", 110, (1, 2)), ("True", 114, (1,)),
    )
    for creation in creations
} | {
    f'KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.IdleParticlePassDropsSetsForRetiredInputs(change: "{change}")'
    for change in ("atlas", "motion", "resize")
} | {
    f"KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.ParticlesOfUnloadedTexturesShareOneSet(motionSheet: {motion})"
    for motion in ("False", "True")
} | {
    "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.LiveBillboardAfterAStaleRunKeepsItsVertexOffset"
    f"(blend: {blend})" for blend in ("Alpha", "Additive")
} | {
    f"KhaozEngine.Tests.Gpu.NativeResidencyFaultTests.BillboardSetLeavesWithTheSharedAlbedoReservation(cancelFirst: {cancel})"
    for cancel in ("False", "True")
} | {
    "KhaozEngine.Tests.Gpu.NativeResidencyFaultTests.RefusedUploadCallLeavesItsOwnerToRepeatIt"
    f'(call: "{call}", closeScene: {close})'
    for call, close in (("advance", "False"), ("dispose", "False"), ("dispose", "True"),
                        ("prepare", "False"), ("prepare", "True"), ("describe", "False"),
                        ("release", "False"), ("release", "True"))
} | {
    "KhaozEngine.Tests.Gpu.NativeResidencyFaultTests.SurfaceMapsRefusedOffTheOwnerThreadTakeNoReference"
    f"(oneMapIsNew: {new})" for new in ("False", "True")
} | {
    f'KhaozEngine.Tests.Gpu.NativeResidencyFaultTests.RefusedUnloadLeavesItsHolderToRepeatIt(holder: "{holder}")'
    for holder in ("shared", "limb", "lease", "skinned lease", "cache")
} | {
    f'KhaozEngine.Tests.Gpu.NativeResidencyFaultTests.ALostDeviceRefusesATextureAndAGroundLoadAlike(load: "{load}")'
    for load in ("texture", "ground")
}
ATMOSPHERE_CLASS = "KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests."
P4_ENVIRONMENT_CASES = {
    ATMOSPHERE_CLASS + f'SkySnapshotMatchesManagedAndGolden(fixture: "{fixture}", label: "{label}")'
    for fixture, label in (("Golden3D_Sky", "scene3d_sky"), ("Golden3D_SkyWorldSun", "scene3d_sky_world_sun"))
} | {
    ATMOSPHERE_CLASS + f'AtmosphereFixtureMatchesManaged(label: "{label}")'
    for label in ("scene3d_sky_world_horizon", "scene3d_atmosphere_noon", "scene3d_atmosphere_sunset",
                  "scene3d_atmosphere_moonlit", "scene3d_atmosphere_sunrise", "scene3d_indirect_directional",
                  "independent_moon", "solar_limb", "fog_key_shadow")
} | {
    ATMOSPHERE_CLASS + f'EnvironmentMatchesManaged(route: "{route}")'
    for route in ("msaa_post", "legacy_ldr")
} | {
    ATMOSPHERE_CLASS + "AtmosphereLutsKeepStaticTransportThroughViewChanges(startAltitude: 2)",
    ATMOSPHERE_CLASS + "DirectionalIrradianceReachesTheRigidFrame(mode: Directional)",
}
MATERIAL_CLASS = "KhaozEngine.Tests.Gpu.NativeRendererMaterialTests."
P2_MATERIAL_CASES = {
    MATERIAL_CLASS + 'NormalRoughnessMatchesManagedAndGolden(fixture: "Golden3D_NormalRoughness")',
    MATERIAL_CLASS + 'GrazingGroundMatchesManaged(anisotropy: 16)',
    MATERIAL_CLASS + 'GrazingGroundMatchesManaged(anisotropy: 1)',
    MATERIAL_CLASS + 'SharedMapsSurviveReleaseAndReload(source: "shared")',
    MATERIAL_CLASS + 'SharedMapsSurviveReleaseAndReload(source: "fill")',
    MATERIAL_CLASS + 'SharedMapsSurviveReleaseAndReload(source: "completed")',
    MATERIAL_CLASS + 'CutoffAboveOneDiscardsOpaqueAlbedoAndItsShadow(cutoff: 1.25)',
    MATERIAL_CLASS + 'IndirectAndEmissiveMatchManaged(label: "indirect_fallback")',
    MATERIAL_CLASS + 'IndirectAndEmissiveMatchManaged(label: "indirect_combined")',
}
P2_DIRECTIONAL_SHADOW_CASES = {
    'KhaozEngine.Tests.Gpu.NativeDirectionalShadowTests.DirectionalShadowsMatchManagedPixelsAndWorkload'
    f'(fixture: "{fixture}")'
    for fixture in (
        "Golden3D_ShadowMap",
        "Golden3D_CascadeWide",
        "Golden3D_CascadeHandoff",
        "Golden3D_LowSunTallCaster_ShadowsTheGround",
        "Golden3D_ShadowMap_ContactConnectsAtFeet_NoAcne",
    )
} | {
    'KhaozEngine.Tests.Gpu.NativeDirectionalShadowTests.FixedCaptureReusesTheAtlasUntilTheBoundaryLayoutChanges'
    '(resolution: 512, cascades: 2)',
    'KhaozEngine.Tests.Gpu.NativeDirectionalShadowTests.RolledOrthographicViewMatchesManagedShadowUploads'
    '(a: 0.0902166888, b: 0.0791261643)',
    'KhaozEngine.Tests.Gpu.NativeDirectionalShadowTests.HeldSunUsesTheLastRecordedDirectionAcrossSmallSteps(texels: 1)',
    'KhaozEngine.Tests.Gpu.NativeShadowAssetAbiTests.MaskedAssetLeavesItsHoleLitAndItsOpaqueBandsShadowed(cutoff: 0.5)',
    'KhaozEngine.Tests.Gpu.NativeShadowAssetAbiTests.RetryingADiscardedRecordWritesTheAtlasAndMatchesACleanRecording'
    '(cutoff: 0.5)',
}
DECAL_CLASS = "KhaozEngine.Tests.Gpu.NativeRendererDecalTests."
P2_DECAL_CASES = {
    DECAL_CLASS + f'DecalSnapshotMatchesManagedAndGolden(fixture: "{fixture}", label: "{label}")'
    for fixture, label in (("Golden3D_GroundDecals", "telegraph_ground"), ("Golden3D_ShadowBlob", "scene3d_shadow_blob"),
                           ("Golden3D_TelegraphModern", "telegraph_modern"),
                           ("Golden3D_TelegraphGroundVoid", "telegraph_ground_void"))
} | {
    DECAL_CLASS + f'BlobsAndDecalsFollowTheirQueuesOnEveryRoute(route: "{route}")'
    for route in ("hdr", "ldr", "msaa", "msaa_ldr", "fog", "msaa_fog", "motion")
} | {
    DECAL_CLASS + f'ALaterViewDrawsItsOwnDecalsAtAnotherSize(route: "{route}")'
    for route in ("msaa_fog", "ldr")
} | {
    DECAL_CLASS + "DistantSparklingDecalKeepsItsPhaseWhenTheRenderOriginMoves(shift: 3.125)",
}
DRAW_COUNT_CASES = {
    f"KhaozEngine.Tests.Gpu.NativeRendererDrawCountTests.CausticAndCascadeDrawsCountOnce(shadows: {shadows})"
    for shadows in ("Off", "ShadowMap")
}
WATER_CLASS = "KhaozEngine.Tests.Gpu.NativeRendererWaterTests."
WATER_REFUSAL_CLASS = "KhaozEngine.Tests.Gpu.NativeRendererWaterRefusalTests."
WATER_BOUNDED_CLASS = "KhaozEngine.Tests.Gpu.NativeRendererBoundedWaterTests."
WATER_CLIPMAP_CLASS = "KhaozEngine.Tests.Gpu.NativeRendererWaterClipmapTests."
WATER_COLUMN_CLASS = "KhaozEngine.Tests.Gpu.NativeRendererWaterColumnTests."
WATER_FIELD_CLASS = "KhaozEngine.Tests.Gpu.NativeRendererWaterFieldTests."
WATER_VOLUME_CLASS = "KhaozEngine.Tests.Gpu.NativeRendererWaterVolumeTests."
WATER_IMAGE_CLASS = "KhaozEngine.Tests.Gpu.NativeWaterVolumeImageTests."
WATER_CAUSTIC_CLASS = "KhaozEngine.Tests.Gpu.NativeRendererWaterCausticTests."
WATER_CAUSTIC_IMAGE_CLASS = "KhaozEngine.Tests.Gpu.NativeWaterCausticImageTests."
OCEAN_CLASS = "KhaozEngine.Tests.Gpu.NativeRendererOceanTests."
OCEAN_FIXTURE_CLASS = "KhaozEngine.Tests.Gpu.NativeRendererOceanFixtureTests."
P5_WATER_CASES = {
    WATER_CLASS + f'WaterGoldenMatchesManagedAndGolden(label: "{label}")'
    for label in ("scene3d_water", "scene3d_sky_two_discs", "scene3d_water_grid_focus", "scene3d_fftocean")
} | {
    WATER_CLASS + f'PlanesMatchManagedOnEveryRoute(route: "{route}")'
    for route in ("palette", "atmosphere", "msaa_atmosphere", "hdr_bloom", "ldr_msaa", "supersampled", "below",
                  "far_origin")
} | {
    WATER_CLASS + f"MovingWaterResolvesLikeManaged(preset: {preset}, detail: {detail})"
    for preset, detail in (("Native", "Display"), ("Quality", "Fine"), ("Balanced", "Display"), ("Performance", "Fine"))
} | {
    WATER_CLASS + f"WaterCoversLitShadowedAndDecalledGround(temporal: {temporal})" for temporal in ("True", "False")
} | {
    WATER_CLASS + f'AViewOfWaterThatNeverDrawsLeavesTheNextFrameAlone(unrecorded: "{view}")'
    for view in ("dropped", "later view")
} | {
    WATER_BOUNDED_CLASS + f'BoundedSurfacesMatchManagedOnEveryRoute(route: "{route}")'
    for route in ("hdr_bloom", "ldr", "hdr_msaa", "temporal", "far_origin", "combined")
} | {
    WATER_BOUNDED_CLASS + f'SurfacesComeAndGoPastAViewThatNeverDraws(unrecorded: "{view}")'
    for view in ("dropped", "refused", "later view")
} | {
    WATER_REFUSAL_CLASS + f'WaterQueuedAfterThePreparationIsRefusedAndTheFrameStillRecords(surface: "{surface}")'
    for surface in ("plane", "bounded")
} | {
    WATER_CLIPMAP_CLASS + f'AMovingClipmapMatchesManagedOnEveryRoute(route: "{route}")'
    for route in ("hdr_bloom", "ldr_msaa", "far_origin", "temporal", "combined")
} | {
    WATER_CLIPMAP_CLASS + f'AViewThatNeverDrawsBuildsNoGrid(unrecorded: "{view}")' for view in ("dropped", "refused")
} | {
    WATER_CLIPMAP_CLASS + f'TheSwellOnACoarseRingMatchesManaged(subject: "{subject}")'
    for subject in ("shading", "whitecaps")
} | {
    WATER_COLUMN_CLASS + f'ColumnLightMatchesManagedOnEveryRoute(route: "{route}")'
    for route in ("hdr_bloom", "ldr", "hdr_msaa", "ldr_msaa", "supersampled", "orthographic", "far_origin", "fog",
                  "temporal", "combined")
} | {
    WATER_COLUMN_CLASS + f'TheCopyFollowsOptInsSizesAndSamplesPastAViewThatNeverDraws(unrecorded: "{view}")'
    for view in ("dropped", "refused")
} | {
    WATER_FIELD_CLASS + f'BoundFieldsMatchManagedOnEveryRoute(route: "{route}")'
    for route in ("hdr_bloom", "ldr", "hdr_msaa", "temporal", "orthographic", "far_origin", "combined")
} | {
    WATER_FIELD_CLASS + f'FieldsFollowLoadsEditsAndSwitchesPastAViewThatNeverDraws(unrecorded: "{view}")'
    for view in ("dropped", "refused")
} | {
    WATER_FIELD_CLASS + f'TheTriangleFieldFixtureHoldsOnNativePixels(fact: "{fact}")'
    for fact in ("affine control", "aged scene", "mixed kinds")
} | {
    WATER_VOLUME_CLASS + f'ReceiversUnderWaterMatchManagedOnEveryRoute(route: "{route}")'
    for route in ("hdr_bloom", "ldr", "hdr_msaa", "temporal", "orthographic", "far_origin", "combined")
} | {
    WATER_VOLUME_CLASS + f'TheGridAndItsBodiesFollowEachFramePastAViewThatNeverDraws(unrecorded: "{view}")'
    for view in ("dropped", "refused")
} | {
    WATER_VOLUME_CLASS + f'TheManagedFixturesMatchOnNative(fixture: "{fixture}")'
    for fixture in ("sunlight", "roof under two cascades", "river")
} | {
    WATER_VOLUME_CLASS + "TheResolvedColumnNoiseStaysSmall(warmup: 8, frames: 16)",
} | {
    WATER_IMAGE_CLASS + f'TheImageEqualsTheManagedBuildersWordForWord(set: "{name}")'
    for name in ("rivers", "oceans", "capacity", "edges", "camera sweep")
} | {
    WATER_CAUSTIC_CLASS + f'ReceiversBelowTheBandsMatchManagedOnEveryRoute(route: "{route}")'
    for route in ("hdr_bloom", "ldr", "hdr_msaa", "temporal", "orthographic", "far_origin", "combined")
} | {
    WATER_CAUSTIC_CLASS + f'TheAtlasesFollowTheBodiesPastAViewThatNeverDraws(unrecorded: "{view}")'
    for view in ("dropped", "refused")
} | {
    WATER_CAUSTIC_CLASS + "TheManagedFixturesMatchOnNative(extent: 512)",
    WATER_CAUSTIC_CLASS + "MovingBandsMatchThroughTheResolve(frames: 24)",
    WATER_CAUSTIC_CLASS + "TheWindowFollowsTheViewAndFadesAtItsEdge(width: 176, height: 120)",
} | {
    WATER_CAUSTIC_IMAGE_CLASS + f'ThePlanEqualsTheManagedOneWordForWord(set: "{name}")'
    for name in ("arrangements", "camera sweep")
} | {
    OCEAN_CLASS + f'AnOceanBesideALakeMatchesManagedOnEveryRoute(route: "{route}")'
    for route in ("hdr_bloom", "ldr", "hdr_msaa", "temporal", "orthographic", "far_origin", "combined")
} | {
    OCEAN_CLASS + f"EachShapeBuildsTheFoamOfManagedOnBothGrids(resolution: {side}, cascades: {cascades}, depth: {depth})"
    for side, cascades, depth in ((32, 1, "60"), (32, 3, "1.5"), (64, 2, "60"), (64, 3, "60"), (128, 1, "1.5"),
                                  (128, 3, "60"), (256, 1, "60"), (256, 3, "1.5"))
} | {
    OCEAN_CLASS + f"{method}(grid: {grid})"
    for method in ("AnUnevenStepDrawsTheSeaOfItsOwnTime", "TheShoreShowsInThePixelsAndFollowsItsField")
    for grid in ("CameraFocused", "Clipmap")
} | {
    OCEAN_CLASS + f'TheSeaFollowsItsSettingsPastAViewThatNeverDraws(unrecorded: "{view}")'
    for view in ("dropped", "refused", "later view")
} | {
    OCEAN_CLASS + f'AViewDrawsTheWaterItAsksForPastWhatItsCameraSets(change: "{change}")'
    for change in ("another shore", "no shore", "another sea")
} | {
    OCEAN_FIXTURE_CLASS + f'OceanFixturesHoldOnNative(fixture: "{fixture}")'
    for fixture in (
        "focus without strength", "warp without amplitude", "sectors without focus", "onshore focus",
        "sector counts", "partial focus", "rotated cascades", "domain warp", "focus, rotation and warp",
        "aged and fresh scene", "shoaling and surf", "surf under whitecaps", "travelling surf", "swapped bathymetry",
        "beach without bathymetry", "beach", "beach without surf", "beach without shoaling", "later beach",
        "eye height", "elevated eye", "tight glint", "distant whitecaps", "both grids", "lake beside a sea",
        "two seas")
} | {
    WATER_REFUSAL_CLASS + f"{method}(renderer: {renderer})"
    for method in ("AnInvalidLookIsRefusedAtThePreparationAndTheNextFrameRecords",
                   "AnOpticsFieldThatIsGoneIsRefusedAndTheNextFrameRecords",
                   "ASurfaceWhoseMeshIsGoneIsRefusedAndTheNextFrameRecords", "ADomainGoesToOneFlatLiveMeshOnce")
    for renderer in ("Managed", "Native")
}
OCCLUSION_CLASS = "KhaozEngine.Tests.Gpu.NativeRendererAmbientOcclusionTests."
P2_OCCLUSION_CASES = {
    OCCLUSION_CLASS + f'OcclusionMatchesManaged(sceneName: "{scene}")'
    for scene in ("contact", "contact_ortho", "lit", "blobs", "sizes", "singular")
} | {
    OCCLUSION_CLASS + f'MotionFramesCompareTheEffectiveRequest(view: "{view}")' for view in ("vectors", "lit")
} | {
    OCCLUSION_CLASS + f'AnUnservedRequestDrawsTheOrdinaryFrame(request: "{request}", unserved: {status})'
    for request, status in (("ldr", "RequiresHdr"), ("msaa", "RequiresSingleSample"), ("zero", "Disabled"),
                            ("attachments", "InsufficientColorAttachments"))
} | {
    OCCLUSION_CLASS + f'OnlyARecordedLaterViewMovesTheOcclusionStatus(outcome: "{outcome}")'
    for outcome in ("dropped", "refused", "throwing", "recorded")
} | {
    OCCLUSION_CLASS + "ToggledOcclusionKeepsTheCrossfadeSource(extent: 32)",
    OCCLUSION_CLASS + "TwoViewsOccludeIntoOneOpenCommandList(width: 160, wide: 224)",
}
WAVE6_RENDERER_CASES = {
    'KhaozEngine.Tests.Gpu.NativeRendererWave6Tests.OccludedFramesResolveLikeManaged'
    f'(preset: {preset}, entry: "{entry}", outline: {outline})'
    for preset, entry, outline in (("Native", "split", "False"), ("Native", "fused", "True"),
                                   ("Quality", "split", "True"), ("Performance", "fused", "False"),
                                   ("Native", "fine", "True"), ("Quality", "fine", "False"))
}
COMBINED_RENDERER_CASES = WAVE6_RENDERER_CASES | {
    'KhaozEngine.Tests.Gpu.NativeDirectionalShadowTests.MsaaPreservesDirectionalShadows(samples: 4)',
} | {
    'KhaozEngine.Tests.Gpu.NativeRendererPostTests.ClusteredLightsAndShadowedMsaaMatchWithPostFilters'
    f'(hdr: {hdr})'
    for hdr in ("True", "False")
} | {
    'KhaozEngine.Tests.Gpu.NativeRendererWave3Tests.PointShadowsAndSkyMatchManagedWithPostFilters'
    f'(hdr: {hdr})'
    for hdr in ("True", "False")
} | {
    'KhaozEngine.Tests.Gpu.NativeRendererWave5Tests.DecalsAndMotionMatchManagedThroughTheImagePipeline'
    f'(row: "{row}")'
    for row in ("lit", "motion")
}
P2_POINT_LIGHT_CASES = {
    f"KhaozEngine.Tests.Gpu.NativePointLightTests.{case}(hdr: {hdr})"
    for case in (
        "SmallQueuesMatchManagedLightingAndClearOnBegin",
        "RigidClustersMatchAcrossGrowthOrbitOverflowAndFallback",
    )
    for hdr in ("True", "False")
} | {
    "KhaozEngine.Tests.Gpu.NativePointLightTests.AnchoredLocalLightsMatchTheManagedUploadAtLargeOrigins"
    "(coordinate: 16777216)",
    "KhaozEngine.Tests.Gpu.NativePointLightTests.APointLightAtAPerspectiveSplitMatchesTheManagedUpload(near: 1, far: 2)",
    "KhaozEngine.Tests.Gpu.NativePointLightTests.ClusteredLightsMatchWithSupersampleDownscale(factor: 2)",
    "KhaozEngine.Tests.Gpu.NativeRendererRosterTests.PointShadowsWithLitVisibilityStillRefuse"
    "(mode: Dynamic)",
}
P2_POINT_SHADOW_CASES = {
    "KhaozEngine.Tests.Gpu.NativePointShadowTests.PointShadowsMatchManagedPixelsAtlasesAndUploads"
    f'(scenario: "{scenario}")'
    for scenario in (
        "static_hdr", "static_ldr", "slot_budget", "soft_face_boundary", "clearances",
        "anchored_origin", "banded_zero_ndl", "combined", "moving_rigid", "ring_resize",
        "dissolve_static", "dissolve_dynamic", "dissolve_moving", "dissolve_steps",
    )
}
DISSOLVE_CLASS = "KhaozEngine.Tests.Gpu.NativeRendererDissolveTests."
P3_DISSOLVE_CASES = {
    DISSOLVE_CLASS + f'DissolveFixturesHoldOnNative(fixture: "{fixture}", cascade: {cascade})'
    for fixture, cascade in (("holes", 0), ("zero", 0), ("partial shadow", 0), ("partial shadow", 2),
                             ("partial shadow", 3), ("inverted cutout", 0))
} | {
    DISSOLVE_CLASS + "EveryCastKindKeepsItsProgramInEveryCascade(resolution: 512)",
} | {
    DISSOLVE_CLASS + f'AMovingDissolveMatchesManagedOnEveryOutput(row: "{row}")'
    for row in ("hdr", "ldr", "msaa", "motion", "occluded", "occluded_motion", "resolved", "combined")
} | {
    "KhaozEngine.Tests.Gpu.NativeRendererRosterTests.ADissolveStillRefusesWithLitVisibility(feature: LitVisibility)",
}

# Growth on first use or later, the kind of creation the Vulkan fixture refuses, and how many of them a record makes.
CAUSTIC_FAULTS = (
    ("False", 110, 2), ("False", 114, 3), ("False", 111, 4), ("False", 112, 3),
    ("True", 110, 2), ("True", 114, 3), ("True", 111, 4),
)
OCEAN_FAULTS = ((110, 2), (114, 3), (111, 4), (112, 2))
METAL_WINDOW_CLASS = "KhaozEngine.Tests.Gpu.MetalCandidateWindowFrameGpuTests."
METAL_WINDOW_CAPTURE_CLASS = "KhaozEngine.Tests.Gpu.MetalWindowCaptureGpuTests."
NATIVE_WINDOW_CASES = {
    METAL_WINDOW_CLASS + f'ANativeSceneInAWindowMatchesTheManagedOne(scenario: "{scenario}", host: "{host}")'
    for scenario in ("frames", "uncleared", "resize", "suppressed", "preview", "lifetime", "close")
    for host in ("layer", "silk", "native")
} | {
    METAL_WINDOW_CLASS + "AGameWithoutASystemWindowDrawsNativeLikeManaged",
} | {
    METAL_WINDOW_CLASS + f'AGameInAVisibleWindowDrawsNativeLikeManaged(host: "{host}")' for host in ("silk", "native")
}
REQUIRED = {
    "managed-metal-window-qualification": NATIVE_WINDOW_CASES | {
        "KhaozEngine.Tests.Gpu.QualificationStartupTests.PinnedCandidateStartsOnTheBorrowedCocoaWindow",
    } | {
        METAL_WINDOW_CLASS + case for case in (
            "PublicCandidateOpensABorrowedCocoaWindow",
            "AppWindowResizeForwardsTheFramebufferExtent",
            "SdlAppWindowResizeForwardsTheFramebufferExtent",
            "SdlAppWindowKeepsItsWindowUntilNativeCloseFinishes",
            "AppWindowOfALostDeviceReportsOnlyItsCleanupFailure",
            "AppWindowRetainsTheHostUntilNativeCloseFinishes",
            "CandidateConfiguresBothDrawablePoolDepthsAndVsyncModes",
            "CanvasCanMakeTheFirstWindowWriteAcrossSplitFrames",
            "CanvasKeepsBothCallsWhenTheFirstWindowWriteSplitsTheList",
            "CloseDrainCanRetryAWindowedDevice",
            "CountersFollowTheFramesAndTheDeferredWrites",
            "DeviceLossIsQuietAndSaysWhyOnce",
            "FirstWriteAcquiresAndPresentKeepsTheBorrowedFramebuffer",
            "PresentingASteadyTemporalFrameAllocatesNothing",
            "PresentingASteadyTemporalFrameWithBloomAllocatesNothing",
            "TheFrameRecorderKeepsTheClipAndTheScreenshot",
            "HeadlessCloseDrainCanRetry",
            "PresentReceiptsFollowTheLastWriterAndRejectAnEarlierFrame",
            "ResizeAndVsyncCoalesceAfterThePreviousPresentIsScheduled",
            "SplitAndUnsplitDrawableBytesAgreeWithTheSharedRingProtected",
            "VsyncReenableAppliesAtTheOwnerBoundary",
            "WindowedDeviceLossIsQuietAndLetsTheWindowClose",
            "WorkerDisposeCannotWithdrawTheOwnersWindow",
        )
    } | {
        METAL_WINDOW_CAPTURE_CLASS + case for case in (
            "CandidateCopiesThePresentedFrame",
            "CandidateObservesRecycledDrawableUsageAcrossCaptureRequests",
            "CandidateRejectsThePreviousRecordingWhenTheNextDrawableIsCopyable",
            "CandidateRetainsAnUnpresentedCaptureThroughClose",
            "CandidateTraceAllowsOffscreenRecordingWithoutAnArm",
            "CandidateTraceConsumesAnArmSetDuringPresent",
            "CandidateTraceRejectsAMalformedArmBeforePresent",
            "CandidateTraceStartsAndStopsAfterPresent",
        )
    },
    "managed-metal-window-capture": {
        METAL_WINDOW_CAPTURE_CLASS + case for case in (
            "CandidateTraceAdmitsAWorkerBufferAfterCaptureStarts",
            "CandidateTraceConsumesAnArmSetDuringPresent",
            "CandidateTraceDefersAnArmWhileAnEncodedBufferIsUnsubmitted",
            "CandidateTraceIncludesTheSplitRecordingBegunDuringPresent",
            "CandidateTraceStartsAndStopsAfterPresent",
        )
    },
    "vulkan-textured-candidate": TEXTURED_GOLDEN_CASES,
    "vulkan-paired-renderer": PAIRED_RENDERER_CASES | WAVE6_RENDERER_CASES | CHARACTER_SCENE_CASES | {
        case for case in P2_POINT_SHADOW_CASES if case.endswith('(scenario: "combined")')
    } | {
        case for case in SKIN_SHADOW_CASES if '(row: "combined", ' in case
    },
    "loader": {
        LOADER_CLASS + case for case in (
            "LoaderRefusesUninstalledLibrary",
            "LoaderRefusesWhenHostResolutionFails",
            "LoaderRefusesStaleAbi",
            "LoaderRefusesMissingDiagnosticExport", "LoaderRefusesMissingAbiExport",
            "LastErrorIsThreadLocal",
            "GpuBindingsMatchNativeLayout", "RenderBindingsMatchNativeLayout", "AssetsBindingsMatchNativeLayout",
            "ProducersBindingsMatchNativeLayout",
            "LastErrorIsValidUtf8",
            "ChildResolvesStagedLibraryFromTestOutput",
            'NativeGateHonorsOptIn(value: "0")',
            'NativeGateHonorsOptIn(value: "1")',
            "NativeGateHonorsOptIn(value: null)",
            'DeferredNativeTheoryReportsFailure(source: "empty", installed: True)',
            'DeferredNativeTheoryReportsFailure(source: "empty", installed: False)',
            'DeferredNativeTheoryReportsFailure(source: "null", installed: True)',
            'DeferredNativeTheoryReportsFailure(source: "throw", installed: False)',
            "LoaderAcceptsCurrentAbi(flattened: True)",
            "LoaderAcceptsCurrentAbi(flattened: False)",
            "LayoutComparisonUsesNativeSizeAndOffsets(fixture: 0, matches: True)",
            "LayoutComparisonUsesNativeSizeAndOffsets(fixture: 1, matches: False)",
        )
    },
    "managed": set(),
    "managed-tileworld": {
        *(f'KhaozEngine.Tests.TileWorld.Saves.SavedWorldJudgeTests.Every_save_leaves_the_files_that_the_frozen_engine_leaves(group: "{group}")'
          for group in ("base", "edits", "saving", "order", "rare", "editing", "walks", "prefabs", "refused", "stopped")),
        "KhaozEngine.Tests.TileWorld.GroundMaterialSteepTests.The_validator_reports_when_a_steep_bands_portable_cosines_collapse",
        "KhaozEngine.Tests.TileWorld.TileCollisionBoxPlacementTests.A_non_cardinal_box_centre_uses_the_correctly_rounded_sine",
        "KhaozEngine.Tests.TileWorld.TileCollisionBoxPlacementTests.A_non_cardinal_box_orientation_uses_the_correctly_rounded_half_angle",
        "KhaozEngine.Tests.TileWorld.TileObjectPlacementTests.Local_to_world_uses_the_correctly_rounded_yaw_basis",
    },
    "managed-tileworld-physics": {
        "KhaozEngine.Tests.TileWorld.Physics.TileAuthoredProjectionTests.AuthoredRowsMatchPinnedPosesAndShapes",
        "KhaozEngine.Tests.TileWorld.Physics.WaterKernelFloatingPointTests.ConfiguredHostedArchitecturesHaveANativeControlToken",
    },
    "managed-physics-jolt": {
        "KhaozEngine.Tests.Physics.Jolt.RigidMotionTuningTests.InitialVelocitySurvivesTheFirstStepWithoutForces",
    },
    "managed-render-steep": {
        "KhaozEngine.Tests.Render3D.TileGroundSteepShadingTests.A_band_collapsed_by_portable_cosine_is_refused",
        "KhaozEngine.Tests.Render3D.TileGroundSteepShadingTests.Triplanar_and_steep_band_pack_portable_cosines",
        "KhaozEngine.Tests.TileWorld.TileGroundSteepCompanionsTests.An_adjacent_degree_companion_packs_distinct_portable_cosines",
    },
    "managed-worlddata": {
        TILE_FQN,
        "KhaozEngine.Tests.WorldData.MathTraceTests.MathTraceMatchesGolden",
        "KhaozEngine.Tests.WorldData.PortableMathTests.PortableMathMatchesNativeExports",
        "KhaozEngine.Tests.WorldData.TerrainTraceTests.TerrainTraceMatchesGolden",
    },
    "showcase-physics": {
        "KhaozEngine.Tests.Showcase.ShowcaseBackendSelectionTests.DefaultSelectionConstructsAJoltWorld",
    },
    "managed-gpu": {
        GPU_CLASS + case for case in (
            "HeadlessCreationUsesTheCandidate",
            "CandidateWindowedRefusalIdentifiesTheCocoaRouteAndMalformedPair",
            "WindowAdmissionReturnsTheLeaseWithoutADevice(idleFails: False)",
            "WindowAdmissionReturnsTheLeaseWithoutADevice(idleFails: True)",
            "ManagedWindowAdmissionKeepsEachAdapterRefusal",
            "ManagedWindowCreationNamesTheMissingDriver(driverWithoutDevice: False)",
            "ManagedWindowCreationNamesTheMissingDriver(driverWithoutDevice: True)",
            'ManagedMixedSoftwareAdapterSelection(request: "llvmpipe", expectedAdapter: "llvmpipe")',
            'ManagedMixedSoftwareAdapterSelection(request: "0", expectedAdapter: "SwiftShader")',
            "ManagedWindowPresentRoutesTheBorrowedFramebufferAndRejectsStaleRecordings",
            "ManagedWindowClosePreservesTheDeviceForContextRetry",
            "ManagedWindowDetachAllocationFailureRetainsDeviceForRetry",
            "ManagedWindowCaptureSeparatesRequestedSupportAndCurrentImage",
            "ManagedWindowCopyReportsTheRefusingRuleAndIdentifiers",
            "ManagedWindowWithoutPresentFencesWarnsOnceAndReportsItsRoute",
            "MemoryTotalsFollowEachResource",
            'ManagedWindowLossSaysWhyOnceAndLetsTheWindowClose(scenario: "window-surface-loss-fixture")',
            'ManagedWindowLossSaysWhyOnceAndLetsTheWindowClose(scenario: "window-device-loss-fixture")',
            "PipelineCacheStartsTheNextDeviceWarm(compute: False, frozen: False)",
            "PipelineCacheStartsTheNextDeviceWarm(compute: True, frozen: False)",
            "PipelineCacheStartsTheNextDeviceWarm(compute: True, frozen: True)",
            'PipelineCacheReplacesAFileFromElsewhere(defect: "corrupt")',
            'PipelineCacheReplacesAFileFromElsewhere(defect: "foreign")',
            "PipelineCacheTurnedOffOpensNoFile",
            "PipelineCacheOfAWindowIsWrittenOnlyOnceItsWorkFinished",
            "ContextPreparesTheWin32PairOutsideTheCreationGate",
            "ResourceSetCreatesGraphicsDescriptors",
            'GraphicsLayoutAdmitsWritableDescriptors(kind: StructuredBufferReadWrite)',
            'GraphicsLayoutAdmitsWritableDescriptors(kind: TextureReadWrite)',
            "ResourceSetRefusesAWindowOutsideItsBuffer",
            "ResourceSetReportsMissingBufferUsage",
            "UniformLayoutRefusesNonUniformBufferWithControlReason",
            "StorageLayoutRefusesUniformOnlyBufferWithControlReason",
            "DynamicOffsetOutsideAUniformBufferIsRefused(kind: TextureReadWrite)",
            "DynamicOffsetOutsideAUniformBufferIsRefused(kind: StructuredBufferReadOnly)",
            "DynamicOffsetOutsideAUniformBufferIsRefused(kind: StructuredBufferReadWrite)",
            "ResourceLayoutAdmitsComputeVisibility",
            "CompiledGraphicsProgramCreatesShaderSet",
            "InvalidCompiledComputeEntryRemainsObservable",
            "CompiledComputeReportsMalformedSpirv(length: 4)",
            "CompiledComputeReportsMalformedSpirv(length: 21)",
            "CompiledComputeReportsInvalidWorkgroupAxis(x: 8, y: 0, z: 2, axis: 1, value: 0)",
            "CompiledComputeReportsInvalidWorkgroupAxis(x: 65536, y: 65535, z: 2, axis: 2, value: 2)",
            "CompiledComputeReportsDuplicateLogicalBinding",
            "ComputeUniformRotationUsesFrozenFrameDepth",
            "ComputeDispatchRequiresRecordingAndABoundPipeline",
            "ComputePipelineBindPreservesReleasedPipelineIdentifiers",
            "ComputeBindReportsTheSlotAndCallerOffset",
            "ComputePipelineChecksBindingsBeforeNativeDispatch",
            "TypedGraphicsReportsInvalidEntryOnItsStage(stage: Vertex, entryLength: 0)",
            "TypedGraphicsReportsInvalidEntryOnItsStage(stage: Fragment, entryLength: 256)",
            "WellFormedTypedGraphicsReachesCandidateRefusal",
            "TypedGraphicsReportsStageRecordIdentifiers(reason: ProgramStageMismatch)",
            "TypedGraphicsReportsStageRecordIdentifiers(reason: ShaderPrecisionFlagInvalid)",
            "TypedGraphicsReportsStageRecordIdentifiers(reason: ShaderPayloadKindsMismatch)",
            "TypedComputeReportsInvalidPayload(unknownKind: True, reason: ShaderPayloadKindUnknown)",
            "TypedComputeReportsInvalidPayload(unknownKind: False, reason: MslSourceInvalid)",
            "TypedComputeReportsBindingIdentifiers(reason: ShaderBindingKindInvalid)",
            "TypedComputeReportsBindingIdentifiers(reason: ShaderBindingVisibilityInvalid)",
            "TypedComputeReportsBindingIdentifiers(reason: MetalBindingNamespaceMismatch)",
            "TypedComputeReportsBindingIdentifiers(reason: MetalBindingIndexDuplicate)",
            'CompiledGraphicsRejectsMalformedStage(length: 4, stage: "vertex")',
            'CompiledGraphicsRejectsMalformedStage(length: 21, stage: "fragment")',
            "BufferUploadAndReadbackUseTheCompletionFence",
            "SampledTextureUploadReachesRgbaReadback",
            "CheckerMipChainCanBeReadBack",
            "GenerateMipmapsRequiresAnImageMipChain(usage: Sampled, levels: 1, staging: False)",
            "GenerateMipmapsRequiresAnImageMipChain(usage: Staging, levels: 3, staging: True)",
            "GenerateMipmapsRequiresAnOpenRecording",
            "MipGenerationKeepsEveryLayerDistinct(usage: Sampled | GenerateMipmaps, cubesOrLayers: 1, array: True, layers: 1)",
            "MipGenerationKeepsEveryLayerDistinct(usage: Sampled | GenerateMipmaps, cubesOrLayers: 2, array: False, layers: 2)",
            "MipGenerationKeepsEveryLayerDistinct(usage: Sampled | Cubemap | GenerateMipmaps, cubesOrLayers: 1, array: False, layers: 6)",
            "MipGenerationKeepsEveryLayerDistinct(usage: Sampled | Cubemap | GenerateMipmaps, cubesOrLayers: 2, array: False, layers: 12)",
            "DepthTransfersUseTheMappedRowPitch(format: R32Float, uploadFromStaging: False)",
            "DepthTransfersUseTheMappedRowPitch(format: D32FloatS8UInt, uploadFromStaging: False)",
            "DepthTransfersUseTheMappedRowPitch(format: D32FloatS8UInt, uploadFromStaging: True)",
            "CubeArrayShaderSamplesTheSecondCube",
            "AOneLayerArrayShaderSamplesTheArrayTexture",
            "AConsumerDisposingTheSharedSamplersLeavesTheDeviceTheOwner",
            'AnotherProvidersResourceIsRefusedAsForeign(operation: "map-buffer", parameter: "staging")',
            'AnotherProvidersResourceIsRefusedAsForeign(operation: "unmap-buffer", parameter: "staging")',
            'AnotherProvidersResourceIsRefusedAsForeign(operation: "update-buffer", parameter: "b")',
            'AnotherProvidersResourceIsRefusedAsForeign(operation: "read-buffer", parameter: "staging")',
            'AnotherProvidersResourceIsRefusedAsForeign(operation: "read-fence", parameter: "completion")',
            "AnotherProvidersResourceOfTheDeclaredKindIsRefusedFromASet(kind: UniformBuffer)",
            "AnotherProvidersResourceOfTheDeclaredKindIsRefusedFromASet(kind: TextureReadOnly)",
            "AnotherProvidersResourceOfTheDeclaredKindIsRefusedFromASet(kind: Sampler)",
            'AnotherProvidersTextureIsRefusedAsForeign(operation: "map")',
            'AnotherProvidersTextureIsRefusedAsForeign(operation: "fenced-map")',
            'AnotherProvidersTextureIsRefusedAsForeign(operation: "unmap")',
            'AnotherProvidersTextureIsRefusedAsForeign(operation: "update")',
            "APipelineWithAMissingLayoutSlotIsRefused",
            'ARecordingRefusesAnotherProvidersBinding(operation: "framebuffer", parameter: "framebuffer", kind: "framebuffer", context: "a native Vulkan framebuffer bind")',
            'ARecordingRefusesAnotherProvidersBinding(operation: "vertex", parameter: "buffer", kind: "buffer", context: "a native Vulkan vertex buffer bind")',
            'ARecordingRefusesAnotherProvidersBinding(operation: "index", parameter: "buffer", kind: "buffer", context: "a native Vulkan index buffer bind")',
            'ARecordingRefusesAnotherProvidersBinding(operation: "set", parameter: "set", kind: "resource set", context: "a native Vulkan bind")',
            'ARecordingRefusesAnotherProvidersBinding(operation: "graphics", parameter: "pipeline", kind: "graphics pipeline", context: "a native Vulkan graphics pipeline bind")',
            'ARecordingRefusesAnotherProvidersBinding(operation: "compute", parameter: "pipeline", kind: "compute pipeline", context: "a native Vulkan compute pipeline bind")',
            'ARecordingRefusesAnotherProvidersBinding(operation: "copy-source", parameter: "src", kind: null, context: "CopyBuffer")',
            'ARecordingRefusesAnotherProvidersBinding(operation: "copy-destination", parameter: "dst", kind: null, context: "CopyBuffer")',
            "TimestampTailRefusalsLeaveTheRecordingAdmitted",
            "DisposingAnArmedRecordingLeavesItsPoolUnresolved",
            "CubeAttachmentWritesTheFirstFaceOnly",
            "StorageAndSampledUsageCanShareATexture",
            "MipCreationRejectsCombinedStagingUsage",
            "MipGenerationAcceptsControlProfiles(usage: GenerateMipmaps, levels: 7)",
            "MipGenerationAcceptsControlProfiles(usage: Sampled | GenerateMipmaps, levels: 4)",
            "MipGenerationAcceptsControlProfiles(usage: Sampled | RenderTarget | GenerateMipmaps, levels: 7)",
            "MipGenerationAcceptsControlProfiles(usage: Sampled, levels: 7)",
            "SamplerFactoryReportsInvalidEnumValues",
            "CompiledGraphicsProgramCreatesPipeline",
            "ClearOnlyFramebufferProducesReadbackPixels",
            "NewColorAttachmentReadsAsTransparentBlack",
            "FramebufferBindChecksRecordingAndDisposalBeforeTheArgument",
            "FullscreenDrawUsesFramebufferViewportAndScissor",
            "GraphicsDrawRefusesMissingRecordingPipelineAndFramebufferInOrder",
            "ScissorIndexRefusalCarriesTheIndex",
            "ADrawWithUnchangedBindingsStillFollowsItsTexture",
            "AManagedBindReplacesTheSetThatNativeCodeBound",
            "DrawChecksFramebufferOutputsAndAcceptsEitherBindOrder",
            "FullscreenDrawRestoresDynamicStateAcrossSwitches",
            'DrawRefusesInvalidBoundResources(mode: "on", scenario: "missing", indexed: False)',
            'DrawRefusesInvalidBoundResources(mode: "on", scenario: "missing", indexed: True)',
            'DrawRefusesInvalidBoundResources(mode: "off", scenario: "missing", indexed: True)',
            'DrawRefusesInvalidBoundResources(mode: "on", scenario: "layout", indexed: True)',
            'DrawRefusesInvalidBoundResources(mode: "off", scenario: "layout", indexed: True)',
            'DrawRefusesInvalidBoundResources(mode: "on", scenario: "attachment", indexed: True)',
            'DrawRefusesInvalidBoundResources(mode: "off", scenario: "attachment", indexed: True)',
            "CandidateVertexInputRefusesUnsupportedInstanceDivisors",
            "BoundGeometryBuffersKeepTheMappedSubmitRefusal(role: VertexBuffer)",
            "BoundGeometryBuffersKeepTheMappedSubmitRefusal(role: IndexBuffer)",
            "VertexLayoutMatchesCompiledInputLocations(integer: False, reason: VertexInputMissing)",
            "VertexLayoutMatchesCompiledInputLocations(integer: True, reason: VertexInputTypeMismatch)",
            "IndexedDrawRefusesAnInstanceWindowPastItsStream",
            "DrawRefusesAVertexWindowPastItsStream",
            "IndexedInstancesReadTheirVertexAndIndexWindows(format: UInt16)",
            "IndexedInstancesReadTheirVertexAndIndexWindows(format: UInt32)",
            'IndexedDrawRefusesMissingGeometry(missing: "index")',
            'IndexedDrawRefusesMissingGeometry(missing: "vertex")',
            "GeometryDepthTestKeepsTheNearTriangle(nearFirst: False)",
            "GeometryDepthTestKeepsTheNearTriangle(nearFirst: True)",
            'DrawRefusesInvalidBoundResources(mode: "on", scenario: "layout", indexed: False)',
            'DrawRefusesInvalidBoundResources(mode: "on", scenario: "attachment", indexed: False)',
            'DrawRefusesInvalidBoundResources(mode: "off", scenario: "missing", indexed: False)',
            'DrawRefusesInvalidBoundResources(mode: "off", scenario: "layout", indexed: False)',
            'DrawRefusesInvalidBoundResources(mode: "off", scenario: "attachment", indexed: False)',
            'DynamicOffsetRefusalAllowsACorrectedDraw(scenario: "missing")',
            'DynamicOffsetRefusalAllowsACorrectedDraw(scenario: "alignment")',
            'DynamicOffsetRefusalAllowsACorrectedDraw(scenario: "range")',
            "FramebufferDuplicateIdentifiesSlotAndTextureToken",
            "FramebufferShapeRefusalIdentifiesTheMismatchedAttachment",
            "GraphicsPipelineRefusesMismatchedCompiledBindings",
            "MappedBufferReadbackRefusesWithBothModes",
            "MappedBufferCopyAndUpdatesReportTheUsingCommand",
            "FencedTextureReadMapRefusesUnsignaledFence",
            "MappedTextureRefusalsBelongToTheCopyAndSubmitOperations",
            "CopyRejectsAResourceOwnedByAnotherCandidateDevice",
            "RecordedResourcesSurviveWrapperDisposal",
            "HeadlessPresentRefusesDisposal",
            "HeadlessResizeIsIgnoredEvenAfterDisposal",
            "RefusedPinnedAdapterCarriesItsKey",
            "CapabilitiesFollowWhatThePinnedAdapterReports",
            "PinnedAdapterResolvesCompletedFrameTimestamps",
            "PipelineDiagnosticReadReportsCaptureWasNotRequested",
            "AvailableCompilerReportReadsWithoutReflectionSerialization",
            "FrozenCompilerCaptureFollowsThePinnedAdapter",
            "GraphicsPipelineIdentityHashesItsProgram(precise: False)",
            "GraphicsPipelineIdentityHashesItsProgram(precise: True)",
            "GraphicsPipelineIdentityFollowsItsDescription(changed: VertexCode)",
            "GraphicsPipelineIdentityFollowsItsDescription(changed: FragmentCode)",
            "GraphicsPipelineIdentityFollowsItsDescription(changed: PreciseVertex)",
            "GraphicsPipelineIdentityFollowsItsDescription(changed: LayoutName)",
            "GraphicsPipelineIdentityFollowsItsDescription(changed: LayoutKind)",
            "GraphicsPipelineIdentityFollowsItsDescription(changed: LayoutStages)",
            "GraphicsPipelineIdentityFollowsItsDescription(changed: LayoutDynamic)",
            "GraphicsPipelineIdentityFollowsItsDescription(changed: SecondLayoutElement)",
            "GraphicsPipelineIdentityFollowsItsDescription(changed: SecondLayoutSet)",
            "GraphicsPipelineIdentityFollowsItsDescription(changed: Topology)",
            "GraphicsPipelineIdentityFollowsItsDescription(changed: Cull)",
            "GraphicsPipelineIdentityFollowsItsDescription(changed: Fill)",
            "GraphicsPipelineIdentityFollowsItsDescription(changed: FrontFace)",
            "GraphicsPipelineIdentityFollowsItsDescription(changed: DepthClip)",
            "GraphicsPipelineIdentityFollowsItsDescription(changed: Scissor)",
            "GraphicsPipelineIdentityFollowsItsDescription(changed: DepthTest)",
            "GraphicsPipelineIdentityFollowsItsDescription(changed: DepthWrite)",
            "GraphicsPipelineIdentityFollowsItsDescription(changed: DepthComparison)",
            "GraphicsPipelineIdentityFollowsItsDescription(changed: BlendEnabled)",
            "GraphicsPipelineIdentityFollowsItsDescription(changed: BlendSourceColor)",
            "GraphicsPipelineIdentityFollowsItsDescription(changed: BlendDestinationColor)",
            "GraphicsPipelineIdentityFollowsItsDescription(changed: BlendColorFunction)",
            "GraphicsPipelineIdentityFollowsItsDescription(changed: BlendSourceAlpha)",
            "GraphicsPipelineIdentityFollowsItsDescription(changed: BlendDestinationAlpha)",
            "GraphicsPipelineIdentityFollowsItsDescription(changed: BlendAlphaFunction)",
            "GraphicsPipelineIdentityFollowsItsDescription(changed: SecondBlend)",
            "GraphicsPipelineIdentityFollowsItsDescription(changed: BlendConstantRed)",
            "GraphicsPipelineIdentityFollowsItsDescription(changed: BlendConstantGreen)",
            "GraphicsPipelineIdentityFollowsItsDescription(changed: BlendConstantBlue)",
            "GraphicsPipelineIdentityFollowsItsDescription(changed: BlendConstantAlpha)",
            "GraphicsPipelineIdentityFollowsItsDescription(changed: VertexStride)",
            "GraphicsPipelineIdentityFollowsItsDescription(changed: VertexStep)",
            "GraphicsPipelineIdentityFollowsItsDescription(changed: VertexFormat)",
            "GraphicsPipelineIdentityFollowsItsDescription(changed: SecondVertexElement)",
            "GraphicsPipelineIdentityFollowsItsDescription(changed: SecondVertexStream)",
            "GraphicsPipelineIdentityFollowsItsDescription(changed: ColorFormat)",
            "GraphicsPipelineIdentityFollowsItsDescription(changed: SecondColorFormat)",
            "GraphicsPipelineIdentityFollowsItsDescription(changed: DepthFormat)",
            "GraphicsPipelineIdentityFollowsItsDescription(changed: SampleCount)",
            'RefusedBudgetedReadReportsItsErrorAndNoCounts(scenario: "capture-off")',
            'RefusedBudgetedReadReportsItsErrorAndNoCounts(scenario: "attempts-1")',
            'RefusedBudgetedReadReportsItsErrorAndNoCounts(scenario: "attempts-2")',
            'RefusedBudgetedReadReportsItsErrorAndNoCounts(scenario: "attempts-3")',
            'RefusedBudgetedReadReportsItsErrorAndNoCounts(scenario: "cancelled")',
            'RefusedBudgetedReadReportsItsErrorAndNoCounts(scenario: "cancel-in-check")',
            'RefusedBudgetedReadReportsItsErrorAndNoCounts(scenario: "throwing-check")',
            'RefusedBudgetedReadReportsItsErrorAndNoCounts(scenario: "compiler-flags")',
            "ForeignCandidateTimestampPoolIdentifiesItsOwnerAndType",
            'FrozenDiagnosticRefusalIdentifiesRuntimeInvocations(compilerMetadata: False)',
            'FrozenDiagnosticRefusalIdentifiesRuntimeInvocations(compilerMetadata: True)',
            "ComputePipelineDiagnosticRefusalIdentifiesTheRead",
            "PipelineConstructionWitnessSurvivesDisposalWithoutCapture(compute: False)",
            "PipelineConstructionWitnessSurvivesDisposalWithoutCapture(compute: True)",
            "PipelineWitnessReflectsEffectiveConfiguration(compute: False, validationArmed: False)",
            "PipelineWitnessReflectsEffectiveConfiguration(compute: False, validationArmed: True)",
            "PipelineWitnessReflectsEffectiveConfiguration(compute: True, validationArmed: False)",
            "PipelineWitnessReflectsEffectiveConfiguration(compute: True, validationArmed: True)",
            "ResolveRefusesASingleSampleSourceWithTheTransferShape(preserveSource: False)",
            "ResolveRefusesASingleSampleSourceWithTheTransferShape(preserveSource: True)",
            'CrossDeviceRefusalIdentifiesTheOffendingArgument(operation: "command-list", parameter: "cl")',
            'CrossDeviceRefusalIdentifiesTheOffendingArgument(operation: "single-fence", parameter: "fence")',
            'CrossDeviceRefusalIdentifiesTheOffendingArgument(operation: "fence-span", parameter: "completions")',
            'CrossDeviceRefusalIdentifiesTheOffendingArgument(operation: "readback", parameter: "completion")',
            'CrossDeviceRefusalIdentifiesTheOffendingArgument(operation: "readback-staging", parameter: "staging")',
            'CrossDeviceRefusalIdentifiesTheOffendingArgument(operation: "copy-source", parameter: "src")',
            'CrossDeviceRefusalIdentifiesTheOffendingArgument(operation: "copy-destination", parameter: "dst")',
            'CrossDeviceRefusalIdentifiesTheOffendingArgument(operation: "subresource-source", parameter: "src")',
            'CrossDeviceRefusalIdentifiesTheOffendingArgument(operation: "resolve-source", parameter: "src")',
            'CrossDeviceRefusalIdentifiesTheOffendingArgument(operation: "mip-texture", parameter: "texture")',
            'CrossDeviceRefusalIdentifiesTheOffendingArgument(operation: "map-texture", parameter: "staging")',
            'CrossDeviceRefusalIdentifiesTheOffendingArgument(operation: "unmap-texture", parameter: "staging")',
            'CrossDeviceRefusalIdentifiesTheOffendingArgument(operation: "fenced-map-texture", parameter: "staging")',
            'CrossDeviceRefusalIdentifiesTheOffendingArgument(operation: "fenced-map-fence", parameter: "fence")',
            'CrossDeviceRefusalIdentifiesTheOffendingArgument(operation: "update-texture", parameter: "texture")',
            'CandidateAcceptsTheSharedAdapterSelector(selector: "0")',
            'CandidateAcceptsTheSharedAdapterSelector(selector: "discrete")',
            'CandidateAcceptsTheSharedAdapterSelector(selector: "integrated")',
            'CandidateAcceptsTheSharedAdapterSelector(selector: "cpu")',
            'CandidateNativeAssetRefusalsCarryTheirIdentifiers(scenario: "missing")',
            'CandidateNativeAssetRefusalsCarryTheirIdentifiers(scenario: "stale")',
            'CandidateNativeAssetRefusalsCarryTheirIdentifiers(scenario: "missing-pipeline-export")',
            'CandidateNativeAssetRefusalsCarryTheirIdentifiers(scenario: "missing-driver-loader")',
            'CandidateNativeAssetRefusalsCarryTheirIdentifiers(scenario: "missing-loader-bootstrap")',
            'PinnedStartupReportsLibraryAndDriverRefusals(scenario: "missing")',
            'PinnedStartupReportsLibraryAndDriverRefusals(scenario: "stale")',
            'PinnedStartupReportsLibraryAndDriverRefusals(scenario: "missing-pipeline-export")',
            'PinnedStartupReportsLibraryAndDriverRefusals(scenario: "missing-driver-loader")',
            'PinnedStartupReportsLibraryAndDriverRefusals(scenario: "no-compatible-driver")',
            'PinnedVulkanHeadlessStartupReportsTheAdapter(validation: "on")',
            'PinnedVulkanHeadlessStartupReportsTheAdapter(validation: "off")',
            "OnlyCiRefusesAMissingValidationLayer(ci: True)",
            "OnlyCiRefusesAMissingValidationLayer(ci: False)",
            "AnInstalledValidationLayerThatFailsIsStillRefused",
            'AnUnusableSettingWarnsOnceWhereItIsRead(variable: "KE_VULKAN_FRAMES_IN_FLIGHT", value: "2", headless: 0, windowed: 0)',
            'AnUnusableSettingWarnsOnceWhereItIsRead(variable: "KE_VULKAN_FRAMES_IN_FLIGHT", value: "99", headless: 1, windowed: 1)',
            'AnUnusableSettingWarnsOnceWhereItIsRead(variable: "KE_VULKAN_ACQUIRE", value: "stall", headless: 0, windowed: 1)',
            'AnUnusableSettingWarnsOnceWhereItIsRead(variable: "KE_VULKAN_ACQUIRE", value: "blocking", headless: 0, windowed: 1)',
            'OrdinaryCreationReportsItsDepthAndItsArmedValidation(mode: "off", lines: 1)',
            'OrdinaryCreationReportsItsDepthAndItsArmedValidation(mode: "on", lines: 2)',
            "OrdinaryCreationHonoursTheStatisticsVariable(value: null, requested: False)",
            'OrdinaryCreationHonoursTheStatisticsVariable(value: "1", requested: True)',
            "PipelineCompilerReportPreservesNativeAvailability(status: Unsupported, reason: NotRequested)",
            "PipelineCompilerReportPreservesNativeAvailability(status: Invalid, reason: QueryFailed)",
            "TimestampLossRefusalUsesTheTimestampFamily",
            "CandidateWireUsesHostDrawableReadiness(ready: False)",
            "CandidateWireUsesHostDrawableReadiness(ready: True)",
            "CandidateLeasesAPlatformWindowInsteadOfPreparingItsHandles(platformWindow: 0)",
            "CandidateLeasesAPlatformWindowInsteadOfPreparingItsHandles(platformWindow: 41)",
            "CandidatePlatformWindowRefusalNamesTheRealWindowKind"
            "(reason: 132, expected: PlatformWindowLeaseUnavailable)",
            "CandidatePlatformWindowRefusalNamesTheRealWindowKind"
            "(reason: 128, expected: WindowOwnerThreadRequired)",
            "CandidatePlatformWindowRefusalNamesTheRealWindowKind"
            "(reason: 126, expected: InvalidWindowHandles)",
            'CandidateMissingWindowExtensionIdentifiesTheRequiredExtension(missing: 1, extension: "VK_KHR_surface")',
            'CandidateMissingWindowExtensionIdentifiesTheRequiredExtension(missing: 2, extension: "VK_KHR_wayland_surface")',
            'CandidateUnavailableSurfaceNamesTheCommandTheDriverLacks(command: "vkCreateXlibSurfaceKHR")',
            "CandidateUnavailableSurfaceNamesTheCommandTheDriverLacks(command: null)",
            "CandidateRefusalIdentifiesTheWindowAdapterRule"
            '(reason: 134, expected: WindowSwapchainExtensionMissing, extension: "VK_KHR_swapchain")',
            "CandidateRefusalIdentifiesTheWindowAdapterRule"
            "(reason: 135, expected: WindowPresentQueueMissing, extension: null)",
            "CandidateRefusalIdentifiesTheWindowAdapterRule"
            "(reason: 136, expected: WindowSurfaceProfileUnsupported, extension: null)",
            "CandidateWindowRefusalTellsAMissingDriverFromATooOldOne"
            "(reason: 5, newestMinor: 2, expected: DriverMissing)",
            "CandidateWindowRefusalTellsAMissingDriverFromATooOldOne"
            "(reason: 6, newestMinor: 2, expected: DriverMissing)",
            "CandidateWindowRefusalTellsAMissingDriverFromATooOldOne"
            "(reason: 24, newestMinor: 2, expected: DriverMissing)",
            "CandidateWindowRefusalTellsAMissingDriverFromATooOldOne"
            "(reason: 26, newestMinor: 2, expected: DriverTooOld)",
            "CandidateWindowRefusalTellsAMissingDriverFromATooOldOne"
            "(reason: 89, newestMinor: 2, expected: DriverTooOld)",
            "CandidateWindowRefusalTellsAMissingDriverFromATooOldOne"
            "(reason: 25, newestMinor: 2, expected: MachineUnsupported)",
            "CandidateWindowRefusalTellsAMissingDriverFromATooOldOne"
            "(reason: 7, newestMinor: 2, expected: DriverTooOld)",
            "CandidateWindowRefusalTellsAMissingDriverFromATooOldOne"
            "(reason: 7, newestMinor: 3, expected: EligibleDeviceMissing)",
            "CandidateWindowRefusalTellsAMissingDriverFromATooOldOne"
            "(reason: 137, newestMinor: 2, expected: DriverTooOld)",
            "CandidateWindowRefusalTellsAMissingDriverFromATooOldOne"
            "(reason: 137, newestMinor: 3, expected: WindowAdaptersRejected)",
        )
    } | {
        COMPUTE_REFUSAL_CLASS + case for case in (
            'DispatchLimitKeepsTheRejectedAxisAndCount(axis: 0, parameter: "groupCountX", count: 33)',
            'DispatchLimitKeepsTheRejectedAxisAndCount(axis: 1, parameter: "groupCountY", count: 17)',
            'DispatchLimitKeepsTheRejectedAxisAndCount(axis: 2, parameter: "groupCountZ", count: 9)',
            "DynamicBindingRefusalKeepsDrawDiagnostics(backend: VulkanNative, outside: False)",
            "DynamicBindingRefusalKeepsDrawDiagnostics(backend: VulkanNative, outside: True)",
            "DynamicBindingRefusalKeepsDrawDiagnostics(backend: MetalNative, outside: False)",
            "DynamicBindingRefusalKeepsDrawDiagnostics(backend: MetalNative, outside: True)",
            "MissingComputePipelineKeepsBackendAndCommand",
        )
    },
    "managed-gpu-wait": {
        GPU_CLASS + case for case in (
            "ComputePipelineReportsTheDynamicUniformLimit",
            "InconclusiveWaitPreservesWorkForTheNextDrain",
            "PipelineCacheDiscardsASeedTheDriverRefuses",
            "PipelineCacheOfALostDeviceIsNeverWritten(lostWhileClosing: False)",
            "PipelineCacheOfALostDeviceIsNeverWritten(lostWhileClosing: True)",
            "InterleavedRecordingsKeepTheirDataAcrossListAndFenceReuse",
            "ResetPendingFenceTracksOnlyReplacementSubmission",
            "PresentRetainsABufferUntilItsSubmissionCompletes",
            "PresentReclaimsDisposedBuffersEveryCompletedFrame",
            "PresentDoesNotSubmitQueuedAttachmentSetup",
            "GraphicsPipelineReportsStageResourceLimit",
            "GraphicsPipelineReportsColorAttachmentBlendFormat",
            "UnusedVertexLayoutStreamDoesNotRequireABuffer(sameStream: False)",
            "UnusedVertexLayoutStreamDoesNotRequireABuffer(sameStream: True)",
            'VertexLayoutRefusalNamesThePortabilityRule(stride: 36, feature: "minVertexInputBindingStrideAlignment")',
            'VertexLayoutRefusalNamesThePortabilityRule(stride: 16, feature: "vertexAttributeAccessBeyondStride")',
            "GraphicsPipelineUsesSupportedMultisampling",
            "AttachmentSampleMaskFallsBackToTheCommonCount",
            "GraphicsPipelineRequiresSameDepthAttachmentUsageAsTextures",
            "AttachmentUsageProfileDistinguishesSamplingAndUnreportedSupport",
            "FramebufferBoundsIdentifyRequestedCountAndExtent",
            "PreciseVertexProgramRefusesMissingFloatControls",
            "PreciseComputeRefusesMissingFloatControlsBeforeCreatingAModule",
            "ComputePrecisionUsesSeparateDriverModulesAndReportsTheirBytes",
            "ComputeModuleCacheSeparatesPoliciesEvenWithIdenticalEffectiveBytes",
            "ShaderCompilationDoesNotBlockFencePolling",
            "ParkedDescriptorAllocationLeavesQueueOperationsAvailable",
            "PreciseGraphicsProgramDeclaresModeOnlyInVertexModule",
            "ASecondShaderSetOfOneProgramCreatesNoModule",
            "ModuleCreationFailureReportsDriverResultAndAllowsRetry",
            "LatchedDeviceLossWinsOverModuleCreationFailure",
            "ChildDisposalSurvivesFailedDeviceTeardown",
            "OrdinaryTextureReadMapDrainsSubmittedWork",
            "IdleTextureWriteMapDoesNotDrainUnrelatedWork",
            "InUseTextureWriteMapWaitsOnlyForItsLastSubmission",
            "SignaledFenceAllowsReadbackWhileAnotherDrainWaits(texture: True)",
            "SignaledFenceAllowsReadbackWhileAnotherDrainWaits(texture: False)",
            "TextureRemapReportsBothModesWhileSubmissionOwnsDevice",
            'ReadbackRefusesInvalidArgumentsDuringSubmission(invalid: "foreign")',
            'ReadbackRefusesInvalidArgumentsDuringSubmission(invalid: "stale")',
            'ReadbackRefusesInvalidArgumentsDuringSubmission(invalid: "unaligned")',
            "ZeroEnumeratedDevicesCarryTheCount",
            "DeviceCreationFailureReportsTheDriverCallAndResult",
            'InstanceVersionRefusalsNameTheMissingRequirement(scenario: "version-select-negative")',
            'InstanceVersionRefusalsNameTheMissingRequirement(scenario: "version-select-missing")',
            'InstanceVersionRefusalsNameTheMissingRequirement(scenario: "version-select-low")',
            'InstanceVersionRefusalsNameTheMissingRequirement(scenario: "version-fallback-negative")',
            'InstanceVersionRefusalsNameTheMissingRequirement(scenario: "version-diagnostic-negative")',
            'InstanceVersionRefusalsNameTheMissingRequirement(scenario: "version-diagnostic-missing")',
            'InstanceVersionRefusalsNameTheMissingRequirement(scenario: "version-diagnostic-low")',
            'InstanceVersionRefusalsNameTheMissingRequirement(scenario: "version-select-missing-create")',
            'InstanceVersionRefusalsNameTheMissingRequirement(scenario: "version-select-missing-extensions")',
            'InstanceVersionRefusalsNameTheMissingRequirement(scenario: "version-diagnostic-missing-create")',
            'InstanceVersionRefusalsNameTheMissingRequirement(scenario: "version-diagnostic-missing-extensions")',
            'InstanceVersionRefusalsNameTheMissingRequirement(scenario: "version-globals-create-failure")',
            'InstanceVersionRefusalsNameTheMissingRequirement(scenario: "version-omit-layers")',
            'InstanceVersionRefusalsNameTheMissingRequirement(scenario: "version-adapters-none")',
            'InstanceVersionRefusalsNameTheMissingRequirement(scenario: "version-adapters-zero")',
            'InstanceVersionRefusalsNameTheMissingRequirement(scenario: "version-adapters-rejected")',
            'InstanceVersionRefusalsNameTheMissingRequirement(scenario: "version-adapters-low")',
            "IneligibleDevicesCarryTheCandidateDiagnostics",
            'PinnedStartupReportsAdapterAndVersionRefusals(scenario: "no-physical-devices")',
            'PinnedStartupReportsAdapterAndVersionRefusals(scenario: "all-devices-rejected")',
            'PinnedStartupReportsAdapterAndVersionRefusals(scenario: "all-devices-too-old")',
            'PinnedStartupReportsAdapterAndVersionRefusals(scenario: "old-loader-api")',
            "FixtureReportsTheBelowThreeFragmentStorageLimit",
            "FinishedTailReportsTimestampDeviceLossWithoutPublishingTicks",
            'ACopyIntoStagingIsOrderedBeforeHostReads(source: "image")',
            'ACopyIntoStagingIsOrderedBeforeHostReads(source: "subresource")',
            'ACopyIntoStagingIsOrderedBeforeHostReads(source: "staging")',
            "ANonCoherentStagingTextureIsInvalidatedBeforeItIsRead",
            'ExecutableMetadataRequiresTheFeatureAndKeepsItsWitness(feature: False)',
            'ExecutableMetadataRequiresTheFeatureAndKeepsItsWitness(feature: True)',
            "EnumeratedExecutablesSurviveAnEmptyStatisticSet",
            "MalformedStatisticTagRefusesWithoutPublishingOutput",
            'CandidateWireBoundaryPreservesTheReportPrefix(delta: -1)',
            'CandidateWireBoundaryPreservesTheReportPrefix(delta: 0)',
            'CandidateWireBoundaryPreservesTheReportPrefix(delta: 1)',
            'CompilerReportKeepsWhatTheDriverAnswered(scenario: "cancel-after-snapshot", lossStep: 0)',
            'CompilerReportKeepsWhatTheDriverAnswered(scenario: "cancel-at-count", lossStep: 0)',
            'CompilerReportKeepsWhatTheDriverAnswered(scenario: "empty-executables", lossStep: 0)',
            'CompilerReportKeepsWhatTheDriverAnswered(scenario: "empty-statistics", lossStep: 0)',
            'CompilerReportKeepsWhatTheDriverAnswered(scenario: "excess-fill", lossStep: 0)',
            'CompilerReportKeepsWhatTheDriverAnswered(scenario: "excess-fill-and-limit", lossStep: 0)',
            'CompilerReportKeepsWhatTheDriverAnswered(scenario: "excess-statistic-fill", lossStep: 0)',
            'CompilerReportKeepsWhatTheDriverAnswered(scenario: "executables-above", lossStep: 0)',
            'CompilerReportKeepsWhatTheDriverAnswered(scenario: "executables-below", lossStep: 0)',
            'CompilerReportKeepsWhatTheDriverAnswered(scenario: "executables-fit", lossStep: 0)',
            'CompilerReportKeepsWhatTheDriverAnswered(scenario: "flags-above", lossStep: 0)',
            'CompilerReportKeepsWhatTheDriverAnswered(scenario: "flags-below", lossStep: 0)',
            'CompilerReportKeepsWhatTheDriverAnswered(scenario: "flags-fit", lossStep: 0)',
            'CompilerReportKeepsWhatTheDriverAnswered(scenario: "loss-first-count", lossStep: 3)',
            'CompilerReportKeepsWhatTheDriverAnswered(scenario: "loss-first-fill", lossStep: 4)',
            'CompilerReportKeepsWhatTheDriverAnswered(scenario: "loss-properties-count", lossStep: 1)',
            'CompilerReportKeepsWhatTheDriverAnswered(scenario: "loss-properties-fill", lossStep: 2)',
            'CompilerReportKeepsWhatTheDriverAnswered(scenario: "loss-second-count", lossStep: 5)',
            'CompilerReportKeepsWhatTheDriverAnswered(scenario: "loss-second-fill", lossStep: 6)',
            'CompilerReportKeepsWhatTheDriverAnswered(scenario: "limit-before-terminal-check", lossStep: 0)',
            'CompilerReportKeepsWhatTheDriverAnswered(scenario: "malformed", lossStep: 0)',
            'CompilerReportKeepsWhatTheDriverAnswered(scenario: "nan", lossStep: 0)',
            'CompilerReportKeepsWhatTheDriverAnswered(scenario: "negative-infinity", lossStep: 0)',
            'CompilerReportKeepsWhatTheDriverAnswered(scenario: "per-executable-above", lossStep: 0)',
            'CompilerReportKeepsWhatTheDriverAnswered(scenario: "per-executable-below", lossStep: 0)',
            'CompilerReportKeepsWhatTheDriverAnswered(scenario: "per-executable-fit", lossStep: 0)',
            'CompilerReportKeepsWhatTheDriverAnswered(scenario: "positive-infinity", lossStep: 0)',
            'CompilerReportKeepsWhatTheDriverAnswered(scenario: "pre-cancelled", lossStep: 0)',
            'CompilerReportKeepsWhatTheDriverAnswered(scenario: "retry-loss", lossStep: 0)',
            'CompilerReportKeepsWhatTheDriverAnswered(scenario: "retry-statistic-loss", lossStep: 0)',
            'CompilerReportKeepsWhatTheDriverAnswered(scenario: "text-above", lossStep: 0)',
            'CompilerReportKeepsWhatTheDriverAnswered(scenario: "text-below", lossStep: 0)',
            'CompilerReportKeepsWhatTheDriverAnswered(scenario: "text-fit", lossStep: 0)',
            'CompilerReportKeepsWhatTheDriverAnswered(scenario: "throw-after-snapshot", lossStep: 0)',
            'CompilerReportKeepsWhatTheDriverAnswered(scenario: "throw-at-count", lossStep: 0)',
            'CompilerReportKeepsWhatTheDriverAnswered(scenario: "total-above", lossStep: 0)',
            'CompilerReportKeepsWhatTheDriverAnswered(scenario: "total-below", lossStep: 0)',
            'CompilerReportKeepsWhatTheDriverAnswered(scenario: "total-fit", lossStep: 0)',
            'CompilerOwnerPrecedesCallerChecks(state: "dispose-at-start", supported: True, throwAt: "vkGetPipelineExecutablePropertiesKHR/count-before")',
            'CompilerOwnerPrecedesCallerChecks(state: "disposed", supported: False, throwAt: null)',
            'CompilerOwnerPrecedesCallerChecks(state: "disposed", supported: True, throwAt: "read-start")',
            'CompilerOwnerPrecedesCallerChecks(state: "disposed", supported: True, throwAt: "vkGetPipelineExecutablePropertiesKHR/count-before")',
            'CompilerOwnerPrecedesCallerChecks(state: "fault-at-start", supported: True, throwAt: "vkGetPipelineExecutablePropertiesKHR/count-before")',
            'CompilerOwnerPrecedesCallerChecks(state: "faulted", supported: False, throwAt: null)',
            'CompilerOwnerPrecedesCallerChecks(state: "faulted", supported: True, throwAt: "read-start")',
            'CompilerOwnerPrecedesCallerChecks(state: "faulted", supported: True, throwAt: "vkGetPipelineExecutablePropertiesKHR/count-before")',
            'CompilerOwnerPrecedesCallerChecks(state: "faulted-disposed", supported: False, throwAt: null)',
            'CompilerOwnerPrecedesCallerChecks(state: "live", supported: False, throwAt: null)',
            'CompilerOwnerPrecedesCallerChecks(state: "live", supported: True, throwAt: "vkGetPipelineExecutablePropertiesKHR/count-before")',
            'CompilerOwnerPrecedesCallerChecks(state: "live", supported: True, throwAt: null)',
            'CompilerOwnerPrecedesCallerChecks(state: "pipeline-disposed", supported: False, throwAt: null)',
            "FrozenDiagnosticsKeepSyncValidationAfterTheEnvironmentChanges",
            "UnsupportedTimestampQueueRefusesBeforePoolOwnership",
            'TimestampRefusalIdentifiesTheOperationAndBackend(operation: "CreateTimestampPool")',
            'TimestampRefusalIdentifiesTheOperationAndBackend(operation: "BeginTimestamps")',
            'TimestampRefusalIdentifiesTheOperationAndBackend(operation: "WriteTimestamp")',
            'TimestampRefusalIdentifiesTheOperationAndBackend(operation: "EndTimestamps")',
            'TimestampRefusalIdentifiesTheOperationAndBackend(operation: "FinishTimestampsOnEnd")',
            "PortabilitySamplerLodBiasFollowsTheAdvertisedFeature(supported: True)",
            "PortabilitySamplerLodBiasFollowsTheAdvertisedFeature(supported: False)",
            "GenerateMipmapsRefusesPlainSampledImageWithoutLinearBlits",
            'TextureAdmissionRefusalsCarryTheirReason(scenario: "texture-probe-cube")',
            'TextureAdmissionRefusalsCarryTheirReason(scenario: "texture-probe-usage")',
            'TextureAdmissionRefusalsCarryTheirReason(scenario: "texture-probe-mips")',
            'TextureAdmissionRefusalsCarryTheirReason(scenario: "texture-probe-mips-cube")',
            'TextureAdmissionRefusalsCarryTheirReason(scenario: "texture-probe-matrix")',
            'TextureAdmissionRefusalsCarryTheirReason(scenario: "texture-probe-msaa-copy")',
            "ALostDeviceRefusesMapsAheadOfUsageAndTakesUploadsQuietly",
            "ASubmitLossIsQuietAndEveryLaterReadReportsIt",
            'ALostDeviceClosesWithItsPipelineAndNoOtherBackend(backend: "cpp")',
            'ALostDeviceClosesWithItsPipelineAndNoOtherBackend(backend: "managed")',
            "MemoryTotalsOfALostDeviceAreInvalidWithAReason",
            'TextureAdmissionRefusalsCarryTheirReason(scenario: "texture-probe-transfer")',
            "MipCreationRefusesMultisampling",
            "MipCreationRefusesUnavailableAdapterFeatures(feature: 35)",
            "MipCreationRefusesUnavailableAdapterFeatures(feature: 36)",
            "MipCreationRefusesUnavailableAdapterFeatures(feature: 38)",
            "MipCreationRefusesUnavailableAdapterFeatures(feature: 39)",
            'ValidationModesControlLayerFeaturesAndStrictDiagnostics(mode: "off")',
            'ValidationModesControlLayerFeaturesAndStrictDiagnostics(mode: "on")',
            'ValidationModesControlLayerFeaturesAndStrictDiagnostics(mode: "sync")',
            'ValidationModesControlLayerFeaturesAndStrictDiagnostics(mode: "strict")',
        )
    },
    "managed-gpu-render": {
        "KhaozEngine.Tests.Render3D.CandidateScenePreflightTests.SceneRefusesTheCandidatesFixtureLimitedFragmentStorage",
        "KhaozEngine.Tests.Gpu.CandidateFrameBoundaryParityTests.IdlePresentLatchesCounterLoss",
    },
    "managed-gpu-render-faults": {
        *(
            "KhaozEngine.Tests.Gpu.Render3DSnapshotBackendGpuTests.CaptureReportsOptInGpuTimeWhenTheDeviceCanSupplyIt"
            f"(renderer: {renderer}, disableTimestamps: {disabled})"
            for renderer in ("Managed", "Native") for disabled in (False, True)
        ),
        "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests."
        "RefusedTargetReplacementKeepsTheGenerationAndEndsTheCaptureSource(extent: 32)",
        "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.FailedFieldReplacementKeepsFullQuality(fault: 75)",
        "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.FailedFieldReplacementKeepsFullQuality(fault: 106)",
        "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.RefusedDecalGrowthKeepsTheRecordedStream(fault: 76)",
        "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.RefusedDecalGrowthKeepsTheRecordedStream(fault: 106)",
        "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests."
        "RefusedQueueWithdrawalKeepsTheRecordedBindings(withdrawalFault: 109)",
        "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.FailedFirstCaptureReleasesItsSnapshot(extent: 32)",
        "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.ARefusedResolveKeepsTheRecordedHistory(preset: Native)",
        "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.ARefusedResolveKeepsTheRecordedHistory(preset: Performance)",
        "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.AFourAttachmentDeviceResolvesLikeManaged(preset: Native)",
        "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.AFourAttachmentDeviceResolvesLikeManaged(preset: Performance)",
        *(
            f'KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.ResolveSetsLeaveWithTheImagesTheyName(change: "{change}")'
            for change in ("outline", "fine scene format", "outlined resolve", "scene format", "distortion", "distortion quality", "later view", "fine later view")
        ),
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
            f"ARefusedCausticGrowthKeepsTheRecordedAtlasesAndTheRetryDraws(later: {later}, fault: {fault}, "
            f"creations: {creations})" for later, fault, creations in CAUSTIC_FAULTS
        ),
        "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests.AReplacedCausticAtlasLeavesWithAViewThatDrawsNone(extent: 48)",
        *(
            "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests."
            f"ASubmittedRefusalLeavesNoCausticAtlasThatNoRecordDrew(bodies: {bodies})" for bodies in (1, 6)
        ),
        *(
            "KhaozEngine.Tests.Gpu.NativeScreenEffectsFaultTests."
            f"ARefusedOceanShapeKeepsTheRecordedSeaAndTheRetryMatchesManaged(later: {later}, fault: {fault}, "
            f"creations: {creations})" for later in ("False", "True") for fault, creations in OCEAN_FAULTS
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
        *P7_VERTEX_FAULT_CASES,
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
        "RefusedMaterialSamplerKeepsBothReceiverSetsUntilRequestChanges(requested: 4)",
        *(
            "KhaozEngine.Tests.Gpu.NativeShadowAtlasFaultTests."
            f"DisablingShadowsReleasesMaskedAlbedoAfterCompletion(discardRecord: {discard})"
            for discard in ("False", "True")
        ),
        *(
            "KhaozEngine.Tests.Gpu.NativeShadowAtlasFaultTests."
            f"ARefusedDissolvingRouteLeavesTheCascadesForTheRetry(fault: {fault}, creation: {creation})"
            for fault, creations in ((112, 3), (111, 5))
            for creation in range(1, creations + 1)
        ),
        *(
            "KhaozEngine.Tests.Gpu.NativeShadowAtlasFaultTests.ARefusedDissolvingPointCasterLeavesNoAtlasUntilTheRequestChanges"
            f"(fault: {fault}, creation: {creation}, managedCreation: {managed})"
            for fault, creation, managed in ((112, 3, 2), (112, 4, 3), (112, 5, 5), (112, 6, 6), (112, 7, 7), (111, 1, 1),
                                             (111, 2, 2), (111, 3, 3), (114, 1, 1), (114, 2, 2))
        ),
        *(
            f'KhaozEngine.Tests.Gpu.NativeShadowAtlasFaultTests.ARefusedLoadLeavesNothingBehindAndLoadsOnARetry'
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
        *(
            "KhaozEngine.Tests.Gpu.NativeAtmosphereFaultTests."
            f"LutCopiesKeepDeviceRefusalsAndLeaveMetadataAvailable(loseDevice: {lose_device})"
            for lose_device in ("False", "True")
        ),
        *(
            f'KhaozEngine.Tests.Gpu.NativeDeviceLossFaultTests.ALostDeviceSkipsTheNativeFrame(moment: "{moment}")'
            for moment in ("before the frame", "before preparation", "before recording", "during recording",
                           "before a later view", "released instead",
                           "released after the loss")
        ),
        "KhaozEngine.Tests.Gpu.NativeGradeFaultTests.GradeSetRefusalKeepsPlainToneUntilTheLookChanges(extent: 64)",
        *(
            f'KhaozEngine.Tests.Gpu.NativeGradeFaultTests.AnUnrecordedGradeFailureLeavesLaterLooksGraded(failure: "{failure}")'
            for failure in ("build", "record")
        ),
        *(
            f'KhaozEngine.Tests.Gpu.NativeGradeFaultTests.AGradeFailureThatCannotBeLoggedKeepsTheView(failure: "{failure}")'
            for failure in ("build", "record")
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
    },
    "managed-gpu-render-packet": {
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanCanvasDrawsAPictureAndAListThatAreGone",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanCanvasPaintsPremultipliedPictureMixes",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanThemeDrawsLightInsideAFadingWindow",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanThemeDrawsTheLayersInOrder",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanThemeFramesRetainTheirEndsAndRepeatPeriod",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanCanvasOrdersThemedWidgetsWithSpriteRuns",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanCanvasClipsScrollLightAndLayersWindows",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanCanvasOverlayWidgetsUseThemeGeometryAndState",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanCanvasOverlayWidgetsRefreshOnReload",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanThemedButtonUsesThePointerAndFrameClock",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanCanvasSpriteFontFollowsPassClipAndEditWidth",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanCanvasInterleavesSpriteRunsAndLayers",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanCanvasKeepsInlineScissorPixels",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanCanvasMovesTheWholeWindow",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanCanvasClosingWindowsDrawWithoutCoveringInput",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanCanvasPreservesKeyedNoticeEntrance",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanCanvasRibbonsUseOnlyUpdateTime",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanCanvasTooltipRepeatsEntranceAfterMissingAFrame",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanCanvasMotionSettingsKeepControlTransitions",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanCanvasBatchKeepsItsWarmStorage",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanCanvasMatchesTheTransformedSpritePass",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanCanvasPiecesMatchExact",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanCanvasKeepsClipBoundariesAndRecoversFromRefusal",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanCanvasDisposalCanBeRetriedOnTheRecordingThread",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanCanvasDrawsZoomedThemeTextBesideSprites",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanCanvasKeepsEverythingUnderAnUnevenZoom",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanCanvasRepeatsARefusedUpload",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanCanvasKeepsTextBlendUnderARoundedClip",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanThemeTextClipsAtTheCssBaseline",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanThemeIconsUseTheirOutlineAndStatePaint",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanThemeFillsMixBeforeApplyingCoverage",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanThemeReloadKeepsItsLastGoodImage",
        "KhaozEngine.Tests.Render3D.NativeFramePacketTests.WriterRoundTripsThroughNativePrepare",
        *(
            f"KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanCanvasPreservesBoxCoverageAndOrder(scale: {scale})"
            for scale in (1, 1.25, 1.5, 2)
        ),
        *(
            f'KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanCanvasShapesMatchCpuReference(shape: "{shape}")'
            for shape in ("corners", "rounded-fractional-edges", "samplers", "frames", "arc", "triangle", "fills", "clips", "unsnapped-clip-edges", "transforms", "snapping", "snapped-shadow-clip", "arc-modes",
                          "shadow-outer", "shadow-inset", "shadow-cutout", "shadow-solid", "layers", "mask", "inline-layer",
                          "fill-modes", "picture-corners")
        ),
        *(
            f'KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanCanvasMatchesTheSpriteBatchContract(item: "{item}")'
            for item in ("box", "picture", "tinted", "rounded", "clip", "additive")
        ),
        *(
            f"KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanCanvasLettersMatchTheirOutlines(scale: {scale})"
            for scale in (1, 1.25, 1.5, 2)
        ),
        *(
            f"KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanCanvasNamesTheRowWithAnInvalidTexture(foreign: {foreign})"
            for foreign in ("False", "True")
        ),
        *(
            f"KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanCanvasLayerMatchesInlineDevicePixels(scale: {scale})"
            for scale in (1.25, 1.5)
        ),
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanCanvasLayerAtRestIsOnePictureUnderItsMotion",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanCanvasLayerClampsAdditiveColorLikeTheTarget",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanCanvasLayerPoolReusesAndReleasesResizedTargets",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanCanvasReusesManagedStorageAtWarmCounts",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanFramePreparesAndRecordsAnAnchoredPacket",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanSceneResolvesItsRegisteredProgram",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanSceneMirrorsSupportedAssetsAndKeepsGapLoads",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.VulkanSceneMirrorsSkinnedMeshesAndTheirViews",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.WarmVulkanBackHalfAllocatesNoManagedBytes",
    },
    "managed-metal-render-packet": {
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalCanvasPaintsPremultipliedPictureMixes",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalThemeDrawsLightInsideAFadingWindow",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalThemeDrawsTheLayersInOrder",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalThemeFramesRetainTheirEndsAndRepeatPeriod",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalCanvasOrdersThemedWidgetsWithSpriteRuns",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalCanvasClipsScrollLightAndLayersWindows",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalCanvasOverlayWidgetsUseThemeGeometryAndState",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalCanvasOverlayWidgetsRefreshOnReload",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalThemedButtonUsesThePointerAndFrameClock",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalCanvasSpriteFontFollowsPassClipAndEditWidth",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalCanvasInterleavesSpriteRunsAndLayers",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalCanvasKeepsInlineScissorPixels",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalCanvasMovesTheWholeWindow",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalCanvasClosingWindowsDrawWithoutCoveringInput",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalCanvasPreservesKeyedNoticeEntrance",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalCanvasRibbonsUseOnlyUpdateTime",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalCanvasTooltipRepeatsEntranceAfterMissingAFrame",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalCanvasMotionSettingsKeepControlTransitions",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalCanvasBatchKeepsItsWarmStorage",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalCanvasMatchesTheTransformedSpritePass",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalCanvasPiecesMatchExact",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalCanvasKeepsClipBoundariesAndRecoversFromRefusal",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalCanvasDisposalCanBeRetriedOnTheRecordingThread",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalCanvasDrawsZoomedThemeTextBesideSprites",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalCanvasDrawsAPictureAndAListThatAreGone",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalCanvasKeepsEverythingUnderAnUnevenZoom",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalCanvasRepeatsARefusedUpload",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalCanvasKeepsTextBlendUnderARoundedClip",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalThemeTextClipsAtTheCssBaseline",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalThemeIconsUseTheirOutlineAndStatePaint",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalThemeFillsMixBeforeApplyingCoverage",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalThemeReloadKeepsItsLastGoodImage",
        *(
            f"KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalCanvasPreservesBoxCoverageAndOrder(scale: {scale})"
            for scale in (1, 1.25, 1.5, 2)
        ),
        *(
            f'KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalCanvasShapesMatchCpuReference(shape: "{shape}")'
            for shape in ("corners", "rounded-fractional-edges", "samplers", "frames", "arc", "triangle", "fills", "clips", "unsnapped-clip-edges", "transforms", "snapping", "snapped-shadow-clip", "arc-modes",
                          "shadow-outer", "shadow-inset", "shadow-cutout", "shadow-solid", "layers", "mask", "inline-layer",
                          "fill-modes", "picture-corners")
        ),
        *(
            f'KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalCanvasMatchesTheSpriteBatchContract(item: "{item}")'
            for item in ("box", "picture", "tinted", "rounded", "clip", "additive")
        ),
        *(
            f"KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalCanvasLettersMatchTheirOutlines(scale: {scale})"
            for scale in (1, 1.25, 1.5, 2)
        ),
        *(
            f"KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalCanvasNamesTheRowWithAnInvalidTexture(foreign: {foreign})"
            for foreign in ("False", "True")
        ),
        *(
            f"KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalCanvasLayerMatchesInlineDevicePixels(scale: {scale})"
            for scale in (1.25, 1.5)
        ),
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalCanvasLayerAtRestIsOnePictureUnderItsMotion",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalCanvasLayerClampsAdditiveColorLikeTheTarget",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalCanvasLayerPoolReusesAndReleasesResizedTargets",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalCanvasReusesManagedStorageAtWarmCounts",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalFramePreparesAndRecordsAnAnchoredPacket",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalSceneResolvesItsRegisteredProgram",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalSceneMirrorsSupportedAssetsAndKeepsGapLoads",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalSceneMirrorsSkinnedMeshesAndTheirViews",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.MetalPacketDigestIsAvailableOnlyAfterTheCurrentPacketPrepares",
        "KhaozEngine.Tests.Render3D.NativeSceneRendererTests.WarmMetalBackHalfAllocatesNoManagedBytes",
    },
    "managed-gpu-render-programs": {
        "KhaozEngine.Tests.Render3D.NativeBundleProgramTests.RealBundleWarmsRigidAndPrecisePrograms",
    },
    "ctest-gpu-abi": set(),
    "ctest-gpu": set(),
    "ctest": {"abi.AbiHeaderIsC11", "khaoz_native_abi"},
}

# Registered for x64 alone, outside every domain.
LINUX_X64_TESTS = {"abi.GuardClearsTheUpperRegisterHalves"}

COCOA_TESTS = {
    "gpu.Abi.CocoaMetalAdmissionRequiresTheProcessMainThread",
    "gpu.Abi.CocoaCustodyPreservesHostMetalLayers",
    "gpu.Abi.CocoaCustodyReplacesAppKitsLayerAndReturnsTheView",
    "gpu.Abi.CocoaCustodyRetiresOnlyItsAttachmentBeforeReturningTheHost",
    "gpu.Abi.CocoaCustodyCanRecreateAfterAnAttachmentRefusal",
    "gpu.Abi.CocoaAdmissionRequiresReversibleLayerAttachment",
    "gpu.Abi.CocoaWindowedExportAdmitsLiveWindowsAndReportsTypedRefusals",
    "gpu.Abi.CocoaWindowedExportCreatesAndRecreatesADeviceOnTheSameHost",
    "gpu.Abi.CocoaCloseRetriesMandatoryCleanupWithoutReleasingTheLease",
    "gpu.Metal.MetalCocoaFrameConfiguresAndReturnsTheOwnedView",
    "gpu.Metal.MetalNilDrawableRendersAnOrphanAndRecoversTheNextFrame",
    "gpu.Metal.MetalCocoaNonzeroHiddenExtentRendersAndSameSizeRestoreAcquires",
    "gpu.Metal.MetalCocoaFullScreenEntrySkipsDrawablesUntilTheHostRecovers",
    "gpu.Metal.MetalCocoaBackingScaleChangeRenewsTheDrawableAndKeepsTheExtent",
    "gpu.Metal.MetalCocoaHostResizeChangesTheExtentOnlyWhenRequested",
    "gpu.Metal.MetalCocoaInterruptedOpenTakesTheExtentFromTheFirstStableSample",
    "gpu.Metal.MetalCocoaInterruptedOpenStaysGatedUntilAnOwnerBoundaryAppliesTheHost",
    "gpu.Metal.MetalCocoaInterruptedOpenRecoversFromAnOversizedHostSample",
    "gpu.Metal.MetalCocoaNestedNotificationsInvalidateAnAcquireInProgress",
    "gpu.Metal.MetalCocoaNestedResizeInvalidatesTheAcquireAndKeepsTheExtent",
    "gpu.Metal.MetalCocoaPolledScaleChangeKeepsTheExtent",
    "gpu.Metal.MetalCocoaColorSpaceNotificationOnlyInvalidatesTheDrawable",
    "gpu.Metal.MetalCocoaKeepsAppliedGeometryWhileBoundsAndScaleAreUnstable",
    "gpu.Metal.MetalCocoaInvalidatedMetricsRetryAtTheNextFrameBoundary",
    "gpu.Metal.MetalRejectsAnActualDrawableTextureOfTheWrongSize",
    "gpu.Metal.MetalPresentationBindingDefersAcquisitionUntilAWrite",
    "gpu.Metal.MetalSplitRetryProtectsEachSubmittedPrefix",
    "gpu.Metal.MetalRepeatedDrawAfterASplitIsListedForItsOwnSubmit",
    "gpu.Metal.MetalUniformWriteReachesAnOlderOpenList",
    "gpu.Metal.MetalUniformWriteRefusesBytesAnOlderPrefixHasRead",
    "gpu.Metal.MetalListsOfOneWindowFrameSubmitWithoutAWait",
    "gpu.Metal.MetalSplitKeepsTheLogicalRecordingLifetime",
    "gpu.Metal.MetalSplitWindowFrameKeepsItsUniformWritesInOrder",
    "gpu.Metal.MetalSplitWindowFrameKeepsItsUniformWriteFromADeviceWrite",
    "gpu.Metal.MetalSplitWindowFrameKeepsItsUniformWriteWhenTheFirstPartIsRefused",
    "gpu.Metal.MetalCocoaCloseRefusesWhileAWorkerIsInTheLayer",
    "gpu.Metal.MetalCocoaCloseRefusesFromAPresentCallback",
    "gpu.Metal.MetalCocoaCloseRetiresTheLeaseWithNoHostCall",
    "gpu.Metal.MetalCocoaCloseRetainsTheDeviceWhileTheUnpresentedWriterIsInFlight",
    "gpu.Metal.MetalCocoaCloseRetiresTheMatchingDrawableAcrossResize",
    "gpu.Metal.MetalLayerPresentsGoOnWhileTheSystemKeepsTheirDrawables",
    "gpu.Metal.MetalCocoaPresentCompletesBeforeTheNextFrameWriter",
    "gpu.Metal.MetalCocoaClosePreventsAWaitingWriterFromEnteringTheLayer",
    "gpu.Metal.MetalCocoaCloseRefusesFromANotificationGetter",
    "gpu.Metal.MetalWorkerBindsTheBorrowedFramebufferDuringResize",
    "gpu.Metal.MetalCocoaPendingResizeExcludesTheNextAcquireUntilApplied",
    "gpu.Metal.MetalCocoaCaptureRequestDuringPresentGatesTheNextAcquire",
    "gpu.Metal.MetalCocoaCaptureRefusesTheOrphanAndCopiesAfterRestore",
    "platform.CocoaGestureNormalization",
    "platform.CocoaPlatformWindowServesDevicesOpenedBeforeItsFirstPump",
    "platform.CocoaPlatformWindowServesDevicesOpenedAfterAPump",
}

METAL_RENDER_TESTS = {"render.Metal.Assets", "render.Metal.Gfx", "render.Metal.RecordingMeshes"}
UNIX_PHYSICS_TESTS = {"physics.AllocationFailure.deferred-cancel"}
MAC_PHYSICS_TESTS = {"physics.AllocationFailure.first-touch"}
# They skip on a GPU without timestamp counters.
TIMESTAMP_CTESTS = {
    "gpu.Metal.MetalTimestampPollSurvivesAnOccupiedReadbackGate",
    "gpu.Metal.MetalTimestampTailResolvesAndRejectsCompletionLoss",
    "gpu.Metal.MetalTimestampLossDuringClockSamplingSkipsTheCounterRead",
    "gpu.Metal.MetalTimestampTailUsesThePoolsPreparedStageDescriptor",
    "gpu.Metal.MetalTimestampInvalidSampleRemainsTerminal",
    "gpu.Metal.MetalTimestampSubmissionRetainsARevokedPoolThroughCompletion",
}

P9_RENDERER_CASES = {
    *(f"KhaozEngine.Tests.Gpu.NativeRendererSettingsTests.SettingsDrawNativelyWithinThePairedPixelBar(row: {row})"
      for row in range(56)),
    "KhaozEngine.Tests.Gpu.NativeRendererTileWorldEditTests.AnEditOfALoadedWorldReachesTheNativeImage"
    "(width: 80, height: 56)",
    *("KhaozEngine.Tests.Gpu.NativeRendererTimingTests."
      f"NativeTimingMeasuresActiveGroupsAndPublishesOnlySuccessfulTimedViews(shadows: {shadows})"
      for shadows in (False, True)),
}

READBACK_FIXTURE_CASES = {
    f'KhaozEngine.Tests.Gpu.NativeRendererReadbackFixtureTests.ReadbackFixturesHoldOnNative(fixture: "{fixture}")'
    for fixture in ("cascade skinned casters", "frustum culled caster", "hlod crossfade shadows", "prop crossfade shadows",
                    "early culled casters", "compacted refit", "temporal counts", "cut shimmer", "cascade cut")
}

COMBINED_SCENE_CLASS = "KhaozEngine.Tests.Gpu.NativeRendererCombinedSceneTests."
COMBINED_SCENE_CASES = {
    COMBINED_SCENE_CLASS + f'EveryEffectOverWaterInFogMatchesManaged(route: "{route}")'
    for route in ("ldr", "hdr", "msaa", "temporal", "far origin", "switching")
} | {
    COMBINED_SCENE_CLASS + f'TheVillageMatchesManagedAsItsCameraMoves(route: "{route}")'
    for route in ("temporal", "msaa")
}

def rows(method, *arguments):
    return {f"KhaozEngine.Tests.{method}({row})" for row in arguments}


# What holds the paired rows up: the contracts of the renderer, its choice and the comparison itself.
RENDERER_CONTRACT_CASES = (
    rows("Gpu.NativeRendererConstructionTests.AColdMippedLoadRefusesBeforeCreatingAnythingAndCanRetry",
         *(f'kind: "{kind}", attempted: "Scene3D.{call}"' for kind, call in (
             ("splat", "LoadSplatMaterial"), ("texture", "LoadTexture"), ("tile", "LoadTileGroundMaterial"))))
    | rows("Gpu.NativeRendererConstructionTests.NativeConstructionCreatesOnlyHostResources", "preview: False", "preview: True")
    | rows("Gpu.NativeRendererConstructionTests.NativeSceneLoadsDrawsAndUnloadsWithOnlyRetirementObjects", "extent: 48")
    | rows("Gpu.NativeRendererCoverageTests.CoverageRefusesBeforeTheUncoveredHostDraws", "tileWorld: False", "tileWorld: True")
    | rows("Gpu.NativeRendererSettingsTests.SettingsProduceDistinctManagedSignals",
           *(f'signal: "debug view", view: {view}' for view in ("Disocclusion", "History", "MotionVectors", "Reactive", "Shimmer")),
           'signal: "detail", view: None', 'signal: "irradiance", view: None')
    | rows("Gpu.PairedPixelComparisonTests.OneChangedPixelIsLocatedAndJudgedAgainstBothLimits",
           "width: 333, height: 3, delta: 2, aboveBar: 0, passes: False",
           "width: 500, height: 2, delta: 2, aboveBar: 0, passes: True",
           "width: 500, height: 2, delta: 3, aboveBar: 1, passes: False")
    | rows("Render3D.NativeRendererRefusalTests.AssetRefusalsKeepTheirStructuredIdentifiers",
           *(f"reason: {reason}, expected: {name}, hasValues: {values}" for reason, name, values in (
               (57, "AssetIncomplete", True), (58, "AssetSubmitted", False), (64, "AssetDescriptorSize", True),
               (65, "AssetDescriptorVersion", True), (66, "AssetDescriptorField", True), (67, "AssetTokenStale", True),
               (68, "AssetTokenKind", True), (69, "AssetInUse", True), (70, "AssetProgramRequired", False),
               (71, "AssetProgramLayout", False), (72, "AssetGpuFailure", False), (73, "AssetHostAllocation", False),
               (74, "AssetDuplicateCallerKey", False))))
    | rows("Render3D.NativeRendererRefusalTests.MalformedEffectRowsKeepTheirPacketIdentifiers",
           *(f"reason: {reason}, kind: {kind}" for reason, kind in ((80, 43), (81, 45), (82, 45), (83, 48))))
    | rows("Render3D.NativeRendererRefusalTests.MapsRendererRefusalAndItsIdentifiers",
           *(f"reason: {reason}, expected: {name}, descriptorValue: {value}" for reason, name, value in (
               (17, "PacketMalformed", "null"), (31, "ResourceRetirement", "null"), (32, "DescriptorBackend", 77),
               (46, "PacketMalformed", 77), (47, "PacketMalformed", 77), (52, "PacketMalformed", 77),
               (53, "PacketMalformed", 77))))
    | rows("Render3D.NativeRendererRefusalTests.RecordedDiagnosticsRefusalsKeepTheirStructuredIdentifiers",
           "reason: 40, status: 1, expected: RecordedDiagnosticsKind, kind: 0, hasByteCounts: False",
           "reason: 41, status: 6, expected: RecordedDiagnosticsCapacity, kind: 101, hasByteCounts: True",
           "reason: 42, status: 1, expected: FrameNotRecorded, kind: 0, hasByteCounts: False")
    | rows("Render3D.SceneRendererSelectionTests.ADeviceWithoutANativeTokenRecordsAManagedFrame",
           'environment: "MaNaGeD", option: null', 'environment: "native", option: Managed',
           'environment: "unknown", option: null', "environment: null, option: Managed",
           "environment: null, option: null")
    | rows("Render3D.SceneRendererSelectionTests.ADeviceWithANativeTokenTakesTheNativeRendererUnlessAskedForManaged",
           'environment: "MaNaGeD", option: null, expected: Managed',
           'environment: "native", option: Managed, expected: Managed',
           'environment: "unknown", option: null, expected: Native',
           "environment: null, option: Managed, expected: Managed",
           "environment: null, option: null, expected: Native")
    | rows("Render3D.SceneRendererSelectionTests.NativeSelectionRefusesAManagedProvider",
           'environment: "NaTiVe", option: null', 'environment: "managed", option: Native')
    | {"KhaozEngine.Tests." + name for name in (
        "Gpu.NativeRendererGoldenFamilyTests.ReadOnlyComparisonUsesTheRequestedFamilyEvenDuringABake",
        "Gpu.NativeRendererRosterTests.EveryGoldenSnapshot3DSceneHasANativeRow",
        "Gpu.PairedPixelComparisonTests.EqualRgbaFramesHaveNoDifference",
        "Gpu.PairedPixelComparisonTests.PacketMismatchIsReportedBeforeExaminingTheImages",
        "Gpu.PairedPixelComparisonTests.PixelFailureWritesFullResolutionEvidence",
        "Render3D.NativeFramePacketTests.WarmWriterAllocatesNoManagedBytes",
        "Render3D.NativeRendererRefusalTests.ASkinThatLeavesItsPaletteNamesTheVertexAndTheMesh",
        "Render3D.NativeRendererRefusalTests.EveryNativeAssetKindAndFieldHasAPublicName",
        "Render3D.NativeRendererRefusalTests.GradeAtlasSizeRefusalKeepsItsPublicAssetKindAndIdentifiers",
        "Render3D.NativeRendererRefusalTests.StatusOnlyRegistrationFailureHasNoProgramIdentity")}
)
NATIVE_RENDERER_DISPATCH_CASES = (PAIRED_RENDERER_CASES | P1_PACKED_IMAGE_CASES
                                  | P1_RIGID_ROW_CASES | P1_FRAME_CASES | P2_DIRECTIONAL_SHADOW_CASES | P4_OUTPUT_CASES | P4_POST_CASES
                                  | P2_POINT_LIGHT_CASES | P2_POINT_SHADOW_CASES | P3_DISSOLVE_CASES | COMBINED_RENDERER_CASES
                                  | P4_ENVIRONMENT_CASES | P2_MATERIAL_CASES | P2_DECAL_CASES | P2_OCCLUSION_CASES | P5_WATER_CASES
                                  | P4_EFFECTS_CASES | P7_EFFECTS_CASES | P4_MOTION_CASES | SKINNED_FRAME_CASES | OPAQUE_SKIN_CASES | SKIN_MOTION_CASES | SKIN_SHADOW_CASES
                                  | HIGHLIGHT_CASES | CHARACTER_CASES | PROP_CASES | GROUND_CASES | DRAW_COUNT_CASES | INTERIOR_CASES
                                  | FOLIAGE_CASES | FOLIAGE_SHADOW_CASES | UPLOAD_CASES | MAP_UPLOAD_CASES
                                  | P4_RESOLVE_CASES | P4_FINE_CASES | P4_FINISH_CASES | P9_RENDERER_CASES | COMBINED_SCENE_CASES | READBACK_FIXTURE_CASES
                                  | RENDERER_CONTRACT_CASES | REQUIRED["managed-gpu-render-programs"])
WINDOW_LIFE_CASES = {
    "KhaozEngine.Tests.Windowing.AppWindowDisposalTests.VulkanNative_follows_an_SDL_window_through_its_life": "vulkan-native",
}
WINDOW_LIFE_STEPS = ("show", "resize", "borderless", "windowed after borderless",
                     "exclusive", "windowed after exclusive", "minimize", "restore")
REQUIRED["managed-render-windows-window-life"] = set(WINDOW_LIFE_CASES)
REQUIRED["managed-render-windows"] = REQUIRED["managed-render-steep"] | REQUIRED["managed-render-windows-window-life"]
REQUIRED["metal-native-renderer"] = NATIVE_RENDERER_DISPATCH_CASES | REQUIRED["managed-metal-render-packet"]
REQUIRED["vulkan-native-renderer"] = NATIVE_RENDERER_DISPATCH_CASES | REQUIRED["managed-gpu-render-packet"]
REQUIRED["windows-vulkan-native-renderer"] = REQUIRED["vulkan-native-renderer"]
# These suites run whatever carries the trait, so a case that ran without an entry could later vanish unseen.
CLOSED_SUITES = {"metal-native-renderer", "vulkan-native-renderer", "windows-vulkan-native-renderer"}


DRIVER_CTEST_PREFIXES = {
    "gpu": ("gpu.Device.", "gpu.Wait."),
    "render": ("render.Device.",),
}


def domain_ctest_names(domain, native):
    declaration = native / "ci" / "required-ctest" / f"{domain}.txt"
    names = [line.strip() for line in declaration.read_text(encoding="utf-8").splitlines()]
    if domain == "worlddata" and names.count(TILE_CTEST) != 1:
        raise ValueError("Expected exactly one worlddata.TilesTrace declaration")
    return {name for name in names if name and not name.startswith("#")}


def ctest_groups(domain, native):
    names = domain_ctest_names(domain, native)
    abi = {name for name in names if name.startswith((f"{domain}.Abi.", f"{domain}.Cpu."))}
    driver = {name for name in names if name.startswith(DRIVER_CTEST_PREFIXES[domain])}
    if not abi or not driver:
        raise ValueError(f"{domain} required CTest roster needs both driver-free and driver cases")
    if len(abi) + len(driver) != len(names):
        raise ValueError(f"{domain} required CTest roster contains an unrecognised case group")
    return abi, driver


def check_window_life_proof(root):
    pin = json.loads((NATIVE.parent / "scripts/windows-vulkan-leg-driver.json").read_text(encoding="utf-8"))
    prefix = "KE_WINDOW_LIFE "
    for item in root.findall(".//{*}UnitTestResult"):
        name = item.attrib["testName"]
        if name not in WINDOW_LIFE_CASES:
            continue
        stdout = item.findtext(".//{*}StdOut", "")
        records = [line.strip().removeprefix(prefix) for line in stdout.splitlines() if line.strip().startswith(prefix)]
        if len(records) != 1:
            raise ValueError(f"Expected one window life completion record for {name}")
        try:
            receipt = json.loads(records[0])
        except json.JSONDecodeError as error:
            raise ValueError(f"Invalid window life completion record for {name}") from error
        backend = WINDOW_LIFE_CASES[name]
        if not isinstance(receipt, dict) or receipt.get("Backend") != backend:
            raise ValueError(f"Unexpected window life backend for {name}")
        adapter, driver = receipt.get("Adapter"), receipt.get("DriverVersion")
        if not all(isinstance(value, str) and value.strip() for value in (adapter, driver)):
            raise ValueError(f"Missing active adapter or driver for {name}")
        steps = receipt.get("Steps")
        if not isinstance(steps, list) or len(steps) != len(WINDOW_LIFE_STEPS) or any(
                not isinstance(step, dict) or step.get("Name") != expected
                or type(step.get("Presents")) is not int or step["Presents"] < 0
                or (step["Presents"] > 0) != (expected != "minimize")
                for step, expected in zip(steps, WINDOW_LIFE_STEPS)):
            raise ValueError(f"Invalid window life steps for {name}")
        if (driver != str(pin["driver_version"]) or "llvmpipe" not in adapter.casefold()
                or pin["compiler"] not in adapter):
            raise ValueError(f"Unexpected active Vulkan driver {driver} on {adapter} for {name}")


def check_textured_golden_proof(root, identity):
    prefix = "KE_TEXTURED_GOLDEN_PROOF "
    for result in root.findall(".//{*}UnitTestResult"):
        name = result.attrib["testName"]
        if name not in TEXTURED_GOLDEN_CASES:
            raise ValueError(f"Unexpected textured golden result: {name}")
        stdout = result.findtext(".//{*}StdOut", "")
        proofs = [line.strip().removeprefix(prefix) for line in stdout.splitlines() if line.strip().startswith(prefix)]
        if len(proofs) != 1:
            raise ValueError(f"Expected one Vulkan device proof for {name}")
        proof = json.loads(proofs[0])
        if not isinstance(proof, dict) or tuple(proof.get(key) for key in ("mode", "provider", "device")) != identity:
            raise ValueError(f"Unexpected Vulkan provider or device for {name}")
        adapter = proof.get("adapter")
        if not isinstance(adapter, str) or "llvmpipe" not in adapter.casefold() or proof.get("software_adapter") is not True:
            raise ValueError(f"Expected the pinned llvmpipe adapter for {name}")
        errors = proof.get("validation_errors")
        if (proof.get("validation_armed") is not True or proof.get("disposed") is not True
                or type(errors) is not int or errors != 0):
            raise ValueError(f"Expected armed validation with a clean teardown for {name}")


def distinct_keys(pairs):
    result = dict(pairs)
    if len(result) != len(pairs):
        raise ValueError("Duplicate TileWorld receipt key")
    return result


def tile_digest(frames):
    return {"count": len(frames), "digest": hashlib.sha256(b"".join(frames)).hexdigest()}


def tile_landed_steps(landed):
    """Expand the landed segments to (segment, step) rows in registered order."""
    last_steps = dict(landed)
    if len(last_steps) != len(landed) or any(
            first not in TILE_SEGMENTS or last < first or last // 100 != first // 100 for first, last in landed):
        raise ValueError("Invalid TileWorld landed segment")
    return [(first, step) for first in TILE_SEGMENTS if first in last_steps
            for step in range(first, last_steps[first] + 1)]


def tile_products(text, landed=TILE_LANDED):
    """Read the reviewed product steps, refusing a list that differs from the landed segments."""
    header, *lines = text.split("\n")
    if header != "\t".join(TILE_STEP_FIELDS) or not lines or lines.pop():
        raise ValueError("Invalid TileWorld product step header or final line")
    steps = tile_landed_steps(landed)
    if len(lines) != len(steps):
        raise ValueError(f"TileWorld product list has {len(lines)} records for {len(steps)} landed steps")
    products = []
    pairs = set()
    before = None
    for line, (segment, step) in zip(lines, steps):
        fields = line.split("\t")
        if len(fields) != len(TILE_STEP_FIELDS) or any(
                not field or any(not "!" <= unit <= "~" for unit in field) for field in fields):
            raise ValueError(f"Invalid TileWorld product step record: {line}")
        if fields[:3] != [str(number) for number in (step // 1000 + 1, segment, step)]:
            raise ValueError(f"TileWorld product step differs from landed step {step}: {line}")
        operation, case, pair, phase = fields[3:]
        edit = (segment, operation, pair)
        if before:
            valid = phase == "after" and edit == before
            before = None
        elif phase == "before":
            valid = pair != "-" and pair not in pairs
            pairs.add(pair)
            before = edit
        else:
            valid = phase == "control" and pair == "-"
        if not valid:
            raise ValueError(f"TileWorld product step breaks its edit pair: {line}")
        products.append((step, step // 1000 + 1, operation, case, pair, phase))
    if before:
        raise ValueError("TileWorld product steps end inside an edit pair")
    return products


def tile_word(data, offset):
    if offset + 4 > len(data):
        raise ValueError("Truncated TileWorld frame")
    return int.from_bytes(data[offset:offset + 4], "little")


def tile_frame(data, start=0):
    """Decode one result frame into its step, encoded fields and end offset."""
    step, count = tile_word(data, start), tile_word(data, start + 4)
    if not count:
        raise ValueError("Missing TileWorld fields")
    fields = []
    end = start + 8
    for _ in range(count):
        size = tile_word(data, end + 6)
        kind, presence = data[end + 4:end + 6]
        value = data[end + 10:end + 10 + size]
        if kind not in TILE_FIELD_WIDTHS or presence > 1 or len(value) != size:
            raise ValueError(f"Malformed TileWorld field at step {step}")
        width = TILE_FIELD_WIDTHS[kind] if presence else 0
        if width not in (None, size) or presence and (kind == 1 and value[0] > 1 or kind == 16 and size % 2):
            raise ValueError(f"Malformed TileWorld value at step {step}")
        if kind == 11:
            value.decode("utf-8")
        fields.append(data[end:end + 10 + size])
        end += 10 + size
    return step, fields, end


def tile_portable(entry):
    """Decode a declared frame and return the bytes that both runners share."""
    data = bytes.fromhex(entry["expected"])
    step, fields, end = tile_frame(data)
    if end != len(data) or step != entry["step"]:
        raise ValueError(f"TileWorld expected frame differs from step {entry['step']}")
    if entry["opcode"] not in TILE_RESIDENCY:
        return data
    shared = [field for field in fields if tile_word(field, 0) in (2, 4, 5, 6)]
    return struct.pack("<II", step, len(shared)) + b"".join(shared)


def tile_block(data):
    return struct.pack("<I", len(data)) + data


def tile_record(entry):
    """Encode one retained identity with its unprojected frame and native replay inputs."""
    record = struct.pack("<II", entry["step"], entry["opcode"])
    record += tile_block(bytes.fromhex(entry["input"])) + tile_block(bytes.fromhex(entry["expected"]))
    for name in TILE_REPLAY_INPUTS:
        text = entry.get(name)
        record += bytes([text is not None]) + tile_block((text or "").encode("utf-8"))
    return record


def tile_steps(runs):
    return [[step, opcode, sides] for opcode, first, last, *sides in runs for step in range(first, last + 1)]


def check_tile_declarations(inventory, products):
    """Compare every declaration with the registry above before any stream is read."""
    retained, pending = tile_steps(TILE_COMMON), tile_steps(TILE_PENDING)
    common = retained + [[step, opcode, ["managed", "native-" + TILE_FAMILIES[opcode - 1].lower()]]
                         for step, opcode, *_ in products]
    paired, held = (Counter(opcode for _, opcode, _ in steps) for steps in (common, pending))
    if tuple(paired) != TILE_ACTIVE:
        raise ValueError("TileWorld product steps differ from the active families")
    declared = {key: inventory[key] for key in (
        "control", "tree", "schema", "opcodeVersion", "families", "commonCount", "companions")}
    for group in ("common", "pending"):
        declared[group] = [[entry["step"], entry["opcode"], entry["executingSides"]] for entry in inventory[group]]
    expected = {
        "control": TILE_CONTROL, "tree": TILE_TREE, "schema": 1, "opcodeVersion": 1, "commonCount": len(common),
        "families": [{"name": name, "opcode": opcode, "first": max(1, (opcode - 1) * 1000), "last": opcode * 1000 - 1,
                      "commonCount": paired[opcode], "pendingCount": held[opcode]}
                     for opcode, name in enumerate(TILE_FAMILIES, 1)],
        "common": common, "pending": pending, "companions": TILE_COMPANIONS,
    }
    for key, value in expected.items():
        if json.dumps(declared[key], sort_keys=True) != json.dumps(value, sort_keys=True):
            raise ValueError(f"TileWorld {key} differs from its registration")
    for entry, (_, _, *reviewed) in zip(inventory["common"][len(retained):], products):
        if [entry.get(key) for key in TILE_STEP_FIELDS[3:]] != reviewed or len(entry) != 9 or "nativeInput" in entry:
            raise ValueError(f"TileWorld step {entry['step']} differs from its reviewed record")
    records = b"".join(map(tile_record, inventory["common"][:len(retained)]))
    records += b"".join(tile_block(text.encode("utf-8")) for text in inventory["residencyCanonical"])
    held_records = b"".join(map(tile_record, inventory["pending"]))
    if (hashlib.sha256(records).hexdigest() != TILE_COMMON_DIGEST
            or hashlib.sha256(held_records).hexdigest() != TILE_PENDING_DIGEST):
        raise ValueError("Retained TileWorld records differ from their reviewed bytes")


def tile_families(directory, inventory):
    check_tile_declarations(inventory, tile_products((directory / TILE_STEP_LIST).read_bytes().decode("ascii")))
    common = inventory["common"]
    header = b"KETT" + struct.pack("<I", 1) + bytes.fromhex(TILE_CONTROL) + struct.pack("<I", len(common))
    trace = (directory / "tiles.trace").read_bytes()
    golden = (directory / "tiles.expected").read_bytes()
    if not trace.startswith(header) or not golden.startswith(header):
        raise ValueError("TileWorld stream headers differ from the registration")
    start = offset = len(header)
    families = {}
    digests = []
    for entry in common:
        step, opcode = entry["step"], entry["opcode"]
        payload = bytes.fromhex(entry["input"])
        command = struct.pack("<III", step, opcode, len(payload)) + payload
        if not trace.startswith(command, offset):
            raise ValueError("TileWorld trace order or input differs from the inventory")
        offset += len(command)
        _, _, end = tile_frame(golden, start)
        frame = golden[start:end]
        if frame != tile_portable(entry):
            raise ValueError(f"TileWorld golden frame differs from the inventory at step {step}")
        digests.append(f"step {step} {hashlib.sha256(frame).hexdigest()}")
        families.setdefault(str(opcode), []).append(frame)
        start = end
    if start != len(golden) or offset != len(trace):
        raise ValueError("Trailing TileWorld stream data")
    summary = {name: tile_digest(rows) for name, rows in families.items()}
    digest = hashlib.sha256(golden[len(header):]).hexdigest()
    digests.extend(f"family {name} {stats['digest']}" for name, stats in summary.items())
    digests.append(f"all {digest}")
    if (directory / "tiles.sha256").read_text(encoding="ascii").splitlines() != digests:
        raise ValueError("TileWorld digest inventory differs from its committed rows")
    return summary, digest


def tile_witness_companions(inventory):
    steps = (witness["step"] for witness in inventory["pending"] if witness["opcode"] == 2)
    return {f"w0c{step}": f"TileOracleTests.W0cWitnessMatchesFrozenRows(step: {step})" for step in steps}


def check_tile_trace(root, side, counts, native):
    managed = side == "managed"
    name = TILE_FQN if managed else TILE_CTEST
    if counts[name] != 1 or any(case.startswith(name + "(") for case in counts):
        raise ValueError(f"Expected exactly one unsuffixed TileWorld trace case {name}")
    result_tag, key = ("{*}UnitTestResult", "testName") if managed else ("testcase", "name")
    output = "{*}Output/{*}StdOut" if managed else "system-out"
    records = [(case.get(key), line.strip()[5:]) for case in root.findall(".//" + result_tag)
               for node in case.findall(output) for line in (node.text or "").splitlines()
               if line.strip().startswith("KETT ")]
    if len(records) != 1 or records[0][0] != name:
        raise ValueError(f"Expected one TileWorld receipt from {name}")
    record = json.loads(records[0][1], object_pairs_hook=distinct_keys)
    directory = native / "tests/fixtures/tiles"
    raw = (directory / "inventory.json").read_bytes()
    inventory = json.loads(raw, object_pairs_hook=distinct_keys)
    families, digest = tile_families(directory, inventory)
    expected = {"schema": 1, "case": name, "side": side, "inventory": hashlib.sha256(raw).hexdigest(),
                "all": digest, "families": families,
                "companions": {"callbacks": "passed", "residency": "passed"} if managed else {}}
    if json.dumps(record, sort_keys=True) != json.dumps(expected, sort_keys=True):
        raise ValueError(f"Invalid TileWorld receipt from {name}")
    prefix = "KhaozEngine.Tests.WorldData." if managed else "worlddata."
    companions = dict(TILE_COMPANIONS[side])
    if managed:
        companions.update(tile_witness_companions(inventory))
    if any(counts[prefix + case] != 1 for case in companions.values()):
        raise ValueError(f"Missing or duplicated TileWorld companion for {name}")
    for role in companions:
        record["companions"][role] = "passed"
    print("KETT " + json.dumps(record, separators=(",", ":")), flush=True)


def native_renderer_planner():
    """The matrix planner, which owns the parts of the Vulkan native renderer suite."""
    return runpy.run_path(str(NATIVE.parent / "scripts/gpu-test-shards.py"))


def ctest_passed(case, require_save_kills=False):
    """Whether a case ran without a fault, or is one of those that may exit with their own skip code."""
    if any(case.find(fault) is not None for fault in ("failure", "error")):
        return False
    if (skipped := case.find("skipped")) is not None:
        if skipped.get("message") != "SKIP_RETURN_CODE=77":
            return False
        name = case.attrib["name"]
        if name in TIMESTAMP_CTESTS:
            return True
        return name == "worlddata.TilesSaveKills" and not require_save_kills and (
            case.findtext("system-out", "").strip() == "Hosted save process stops are disabled"
        )
    return case.get("status") == "run"


def check_results(root, suite, domains="", native=NATIVE, *, rid="", require_cocoa=False,
                  require_save_kills=False, fault_part=None,
                  native_part=None, without_tests=()):
    if suite not in CTEST_SUITES:
        counters = root.find(".//{*}Counters")
        results = [(result.attrib["testName"], result.get("outcome") == "Passed")
                   for result in root.findall(".//{*}UnitTestResult")]
        if counters is None or len(results) != int(counters.attrib["total"]):
            raise ValueError("TRX total does not match the recorded results")
    else:
        results = [(case.attrib["name"], ctest_passed(case, require_save_kills)) for case in root.findall(".//testcase")]

    if not results:
        raise ValueError("No native test cases executed")

    required = set(REQUIRED[suite])
    if fault_part is not None:
        required = required_rows_by_part(required)[fault_part]
    if native_part is not None:
        part_of = native_renderer_planner()["native_renderer_part"]
        required = {case for case in required if part_of(case) == native_part}
    trace_side = "managed" if suite == "managed-worlddata" else None
    if suite in CTEST_SUITES:
        selected = [domain for domain in domain_set(domains) if domain not in without_tests]
        if twice := sorted(name for name, _ in results if name.split(".", 1)[0] in without_tests):
            raise ValueError(f"Cases of a domain whose tests belong to another job: {twice}")
        if suite != "ctest" and "gpu" not in selected:
            selected.append("gpu")
        if suite == "ctest" and rid.startswith("osx-") and "render" in selected:
            required.update(METAL_RENDER_TESTS)
        if suite == "ctest" and rid.startswith("osx-") and "gpu" in selected:
            required.update(domain_ctest_names("gpu-metal", native))
        if suite == "ctest" and rid == "linux-x64":
            required.update(LINUX_X64_TESTS)
        if suite == "ctest" and "physics" in selected:
            required.update(UNIX_PHYSICS_TESTS if rid.startswith(("linux-", "osx-")) else ())
            required.update(MAC_PHYSICS_TESTS if rid.startswith("osx-") else ())
        if suite == "ctest" and "worlddata" in selected:
            required.add(TILE_CTEST)
            trace_side = "native"
        for domain in selected:
            if domain in DRIVER_CTEST_PREFIXES:
                abi, driver = ctest_groups(domain, native)
                required.update(driver if suite == "ctest-gpu" else abi)
            elif suite == "ctest":
                required.update(domain_ctest_names(domain, native))
        if suite == "ctest" and "gpu" in selected and require_cocoa:
            required.update(COCOA_TESTS)
    counts = Counter(name for name, _ in results)
    missing = sorted(name for name in required if counts[name] != 1)
    failed = sorted(name for name, passed in results if not passed)
    unexpected = sorted(counts.keys() - required) if fault_part is not None else []
    if unexpected:
        raise ValueError(f"Unexpected cases in renderer fault part {fault_part}: {unexpected}")
    foreign = sorted(name for name in counts if part_of(name) != native_part) if native_part is not None else []
    if foreign:
        raise ValueError(f"Cases of another part in native renderer part {native_part}: {foreign}")
    unlisted = sorted(counts.keys() - set(REQUIRED[suite])) if suite in CLOSED_SUITES else []
    if unlisted:
        raise ValueError(f"Cases that ran without an entry in {suite}: {unlisted}")
    if missing or failed or len(results) < len(required):
        raise ValueError(f"Missing or duplicated required cases: {missing}. Failed or skipped cases: {failed}")
    if suite in ("managed-render-windows", "managed-render-windows-window-life"):
        check_window_life_proof(root)
    if trace_side:
        check_tile_trace(root, trace_side, counts, native)
    if suite in TEXTURED_GOLDEN_IDENTITIES:
        check_textured_golden_proof(root, TEXTURED_GOLDEN_IDENTITIES[suite])
    return len(results)


def check_fault_artifacts(directory):
    return sum(
        check_results(ET.parse(Path(directory) / f"vulkan-render-faults-{part}" / "render-faults.trx").getroot(),
                      RENDER_FAULT_SUITE, fault_part=part)
        for part in FAULT_PARTS
    )


def check_native_artifacts(directory, suite):
    leg = suite.removesuffix("-renderer")
    return sum(
        check_results(ET.parse(Path(directory) / f"native-renderer-tests-{leg}-{part}" /
                               "native-renderer-vulkan-native.trx").getroot(), suite, native_part=part)
        for part, _ in native_renderer_planner()["NATIVE_RENDERER_PARTS"]
    )


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("results")
    parser.add_argument("--suite", choices=REQUIRED, required=True)
    parser.add_argument("--domains", default="", help="semicolon-separated selected CTest domains")
    parser.add_argument("--require-cocoa", action="store_true", help="require Cocoa cases when GPU tests run")
    parser.add_argument("--require-save-kills", action="store_true",
                        help="refuse a skip of worlddata.TilesSaveKills")
    parser.add_argument("--without-tests", action="append", default=[], choices=SEPARATE_TESTS,
                        help="domain whose cases another job runs")
    parser.add_argument("--rid", default="", help="runtime identifier that produced the CTest receipt")
    parser.add_argument("--fault-part", choices=(*FAULT_PARTS, "all"),
                        help="renderer fault part, or all when results is the artifact directory")
    parser.add_argument("--native-part", help="Vulkan native renderer part, or all when results is the artifact directory")
    args = parser.parse_args()
    if args.fault_part and args.suite != RENDER_FAULT_SUITE:
        parser.error(f"--fault-part requires the {RENDER_FAULT_SUITE} suite")
    if args.native_part:
        if not args.suite.endswith("vulkan-native-renderer"):
            parser.error("--native-part requires a Vulkan native renderer suite")
        parts = [name for name, _ in native_renderer_planner()["NATIVE_RENDERER_PARTS"]]
        if args.native_part not in (*parts, "all"):
            parser.error(f"--native-part takes {', '.join(parts)} or all")
    if args.domains and args.suite not in ("ctest", "ctest-gpu"):
        parser.error("--domains requires the ctest or ctest-gpu suite")
    if args.rid and args.suite != "ctest":
        parser.error("--rid requires the ctest suite")
    if args.require_cocoa and args.suite != "ctest":
        parser.error("--require-cocoa requires the ctest suite")
    if args.require_save_kills and args.suite != "ctest":
        parser.error("--require-save-kills requires the ctest suite")
    if args.without_tests and args.suite != "ctest":
        parser.error("--without-tests requires the ctest suite")
    if args.require_save_kills and "worlddata" in args.without_tests:
        parser.error("--require-save-kills needs the tests of the worlddata domain")
    try:
        if args.fault_part == "all":
            count = check_fault_artifacts(args.results)
        elif args.native_part == "all":
            count = check_native_artifacts(args.results, args.suite)
        else:
            count = check_results(ET.parse(args.results).getroot(), args.suite, args.domains, rid=args.rid,
                                  require_cocoa=args.require_cocoa, fault_part=args.fault_part,
                                  native_part=args.native_part, require_save_kills=args.require_save_kills,
                                  without_tests=args.without_tests)
    except (OSError, ET.ParseError, KeyError, ValueError) as error:
        parser.exit(1, f"Native test gate refused: {error}\n")
    print(f"Verified {count} passing {args.suite} cases, including all required cases")


if __name__ == "__main__":
    main()
