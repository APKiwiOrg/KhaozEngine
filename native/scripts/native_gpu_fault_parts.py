"""Partition Product CI's renderer fault tests by fully qualified method name."""

GPU = "KhaozEngine.Tests.Gpu."
EFFECTS = GPU + "NativeScreenEffectsFaultTests."
SHADOW = GPU + "NativeShadowAtlasFaultTests."
FAULT_CLASSES = (EFFECTS, SHADOW, GPU + "NativeAtmosphereFaultTests.",
                 GPU + "NativeGradeFaultTests.", GPU + "NativeResidencyFaultTests.", GPU + "NativeDeviceLossFaultTests.",
                 GPU + "Render3DSnapshotBackendGpuTests.CaptureReportsOptInGpuTimeWhenTheDeviceCanSupplyIt")
FAULT_PARTS = {
    "1": (
        EFFECTS + "ARefusedFineCreationKeepsDisplayUntilItsHoldEnds",
        EFFECTS + "RefusedOcclusionDrawsTheOrdinaryFrameUntilAResize",
        EFFECTS + "ARefusedColumnResourceLeavesTheRecordedFrameAndTheRetryDraws",
        EFFECTS + "ARefusedOceanShapeKeepsTheRecordedSeaAndTheRetryMatchesManaged",
        EFFECTS + "ARefusedSurfaceResourceKeepsTheRecordedFrameAndTheRetryMatchesManaged",
    ),
    "2": (
        EFFECTS + "ARefusedCausticGrowthKeepsTheRecordedAtlasesAndTheRetryDraws",
        EFFECTS + "ARefusedSkinMotionLeavesTheLastPosesForTheRetry",
        EFFECTS + "ARefusedSkinnedFrameLeavesTheRecordedOneAndDrawsOnARetry",
        EFFECTS + "ARefusedWaterResourceIsReleasedAndTheRetryDraws",
        EFFECTS + "ARefusedInteriorSetKeepsTheRecordedCutAndTheRetryDraws",
        EFFECTS + "OnlyCreationsOfADisplayFrameRefuseAFineRecord",
        EFFECTS + "ARefusedFieldBindingLeavesTheRecordedFrameAndTheRetryDraws",
        EFFECTS + "ARefusedSkinnedCasterLeavesTheMapsForTheRetry",
        SHADOW + "RefusedPointShadowBoundariesMatchManaged",
        SHADOW + "ARefusedDissolvingRouteLeavesTheCascadesForTheRetry",
    ),
    "3": (),
}


def required_rows_by_part(rows):
    required = {part: set() for part in FAULT_PARTS}
    for row in rows:
        method = row.split("(", 1)[0]
        if not method.startswith(FAULT_CLASSES):
            raise ValueError(f"Required renderer fault row has no part: {row}")
        part = next(part for part, methods in FAULT_PARTS.items() if not methods or method in methods)
        required[part].add(row)
    return required


def fault_filter(part):
    terms = ["(" + "|".join(f"FullyQualifiedName~{test_class}" for test_class in FAULT_CLASSES) + ")"]
    for current, methods in FAULT_PARTS.items():
        if current == part:
            if methods:
                terms.append("(" + "|".join(f"FullyQualifiedName={method}" for method in methods) + ")")
            return "&".join(terms)
        terms.extend(f"FullyQualifiedName!={method}" for method in methods)
    raise ValueError(f"Unknown renderer fault part: {part}")
