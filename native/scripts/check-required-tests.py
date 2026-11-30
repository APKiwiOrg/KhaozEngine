#!/usr/bin/env python3
"""Refuse missing, skipped or failing managed native and CTest cases."""

import argparse
from collections import Counter
import xml.etree.ElementTree as ET

from native_source import NATIVE
from native_stage import domain_set

LOADER_CLASS = "KhaozEngine.Tests.Native.NativeLoaderTests."
GPU_CLASS = "KhaozEngine.Tests.Gpu.VulkanCandidate.CandidateTests."
REQUIRED = {
    "loader": {
        LOADER_CLASS + case for case in (
            "LoaderRefusesUninstalledLibrary",
            "LoaderRefusesWhenHostResolutionFails",
            "LoaderRefusesStaleAbi",
            "LoaderRefusesMissingDiagnosticExport", "LoaderRefusesMissingAbiExport",
            "LastErrorIsThreadLocal",
            "GpuBindingsMatchNativeLayout",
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
    "managed-gpu": {
        GPU_CLASS + case for case in (
            "HeadlessCreationUsesTheCandidate",
            "ResourceSetCreatesGraphicsDescriptors",
            'GraphicsLayoutRefusesWritableDescriptors(kind: StructuredBufferReadWrite)',
            'GraphicsLayoutRefusesWritableDescriptors(kind: TextureReadWrite)',
            "ResourceSetRefusesAWindowOutsideItsBuffer",
            "ResourceSetReportsMissingBufferUsage",
            "UniformLayoutRefusesNonUniformBufferWithControlReason",
            "StorageLayoutRefusesUniformOnlyBufferWithControlReason",
            "DynamicWritableLayoutReportsUniformOnlyOptionFirst",
            "GraphicsLayoutRefusesComputeVisibility",
            "CompiledGraphicsProgramCreatesShaderSet",
            'CompiledGraphicsRejectsMalformedStage(length: 4, stage: "vertex")',
            'CompiledGraphicsRejectsMalformedStage(length: 21, stage: "fragment")',
            "BufferUploadAndReadbackUseTheCompletionFence",
            "SampledTextureUploadReachesRgbaReadback",
            "CheckerMipChainCanBeReadBack",
            "MipCreationRejectsCombinedStagingUsage",
            "GenerateMipmapsChecksRecordingAndTheAdmittedProfile",
            "GenerateMipmapsRequiresAnImageMipChain(usage: Sampled, levels: 1, staging: False)",
            "GenerateMipmapsRequiresAnImageMipChain(usage: Staging, levels: 3, staging: True)",
            "UnsupportedMipCreationProfilesRefuseWithFeature(format: B8G8R8A8UNorm, usage: Sampled | GenerateMipmaps, levels: 7, layers: 1, array: False)",
            "UnsupportedMipCreationProfilesRefuseWithFeature(format: R8G8B8A8UNorm, usage: GenerateMipmaps, levels: 7, layers: 1, array: False)",
            "UnsupportedMipCreationProfilesRefuseWithFeature(format: R8G8B8A8UNorm, usage: Sampled | GenerateMipmaps, levels: 6, layers: 1, array: False)",
            "UnsupportedMipCreationProfilesRefuseWithFeature(format: R8G8B8A8UNorm, usage: Sampled | GenerateMipmaps, levels: 7, layers: 1, array: True)",
            "UnsupportedMipCreationProfilesRefuseWithFeature(format: R8G8B8A8UNorm, usage: Sampled | GenerateMipmaps, levels: 7, layers: 2, array: True)",
            "UnsupportedMipCreationProfilesRefuseWithFeature(format: R8G8B8A8UNorm, usage: Sampled | RenderTarget | GenerateMipmaps, levels: 7, layers: 1, array: False)",
            "SamplerFactoryReportsInvalidEnumValues",
            "CompiledGraphicsProgramCreatesPipeline",
            "ClearOnlyFramebufferProducesReadbackPixels",
            "NewColorAttachmentReadsAsTransparentBlack",
            "FramebufferBindChecksRecordingAndDisposalBeforeTheArgument",
            "FullscreenDrawUsesFramebufferViewportAndScissor",
            "GraphicsDrawRefusesMissingRecordingPipelineAndFramebufferInOrder",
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
            "SingleSampleAttachmentProfileRejectsMultisampling",
            "FramebufferShapeRefusalIdentifiesTheMismatchedAttachment",
            "GraphicsPipelineRefusesMismatchedCompiledBindings",
            "MappedBufferReadbackRefusesWithBothModes",
            "MappedBufferCopyAndUpdatesReportTheUsingCommand",
            "FencedTextureReadMapRefusesUnsignaledFence",
            "MappedTextureRefusalsBelongToTheCopyAndSubmitOperations",
            "CopyRejectsAResourceOwnedByAnotherCandidateDevice",
            "RecordedResourcesSurviveWrapperDisposal",
            "UnsupportedFeatureRefusesWithTheFeatureName",
            "RefusedPinnedAdapterCarriesItsKey",
            "FragmentStorageLimitMatchesTheControlOnThePinnedAdapter",
            'CrossDeviceRefusalIdentifiesTheOffendingArgument(operation: "command-list", parameter: "cl")',
            'CrossDeviceRefusalIdentifiesTheOffendingArgument(operation: "single-fence", parameter: "fence")',
            'CrossDeviceRefusalIdentifiesTheOffendingArgument(operation: "fence-span", parameter: "completions")',
            'CrossDeviceRefusalIdentifiesTheOffendingArgument(operation: "readback", parameter: "completion")',
            'CandidateAcceptsTheSharedAdapterSelector(selector: "0")',
            'CandidateAcceptsTheSharedAdapterSelector(selector: "discrete")',
            'CandidateAcceptsTheSharedAdapterSelector(selector: "integrated")',
            'CandidateAcceptsTheSharedAdapterSelector(selector: "cpu")',
            'CandidateNativeAssetRefusalsCarryTheirIdentifiers(scenario: "missing")',
            'CandidateNativeAssetRefusalsCarryTheirIdentifiers(scenario: "stale")',
            'CandidateNativeAssetRefusalsCarryTheirIdentifiers(scenario: "missing-pipeline-export")',
            'CandidateNativeAssetRefusalsCarryTheirIdentifiers(scenario: "missing-driver-loader")',
        )
    },
    "managed-gpu-wait": {
        GPU_CLASS + case for case in (
            "InconclusiveWaitPreservesWorkForTheNextDrain",
            "GraphicsPipelineReportsStageResourceLimit",
            "GraphicsPipelineReportsColorAttachmentBlendFormat",
            "UnusedVertexLayoutStreamDoesNotRequireABuffer(sameStream: False)",
            "UnusedVertexLayoutStreamDoesNotRequireABuffer(sameStream: True)",
            'VertexLayoutRefusalNamesThePortabilityRule(stride: 36, feature: "minVertexInputBindingStrideAlignment")',
            'VertexLayoutRefusalNamesThePortabilityRule(stride: 16, feature: "vertexAttributeAccessBeyondStride")',
            "GraphicsPipelineRefusesMultisamplingOnCapableAdapter",
            "GraphicsPipelineRequiresSameDepthAttachmentUsageAsTextures",
            "AttachmentUsageProfileDistinguishesSamplingAndUnreportedSupport",
            "FramebufferBoundsIdentifyRequestedCountAndExtent",
            "PreciseVertexProgramRefusesMissingFloatControls",
            "ShaderCompilationDoesNotBlockFencePolling",
            "ParkedDescriptorAllocationLeavesQueueOperationsAvailable",
            "PreciseGraphicsProgramDeclaresModeOnlyInVertexModule",
            "ModuleCreationFailureReportsDriverResultAndAllowsRetry",
            "LatchedDeviceLossWinsOverModuleCreationFailure",
            "ChildDisposalSurvivesFailedDeviceTeardown",
            "OrdinaryTextureReadMapDrainsSubmittedWork",
            "IdleTextureWriteMapDoesNotDrainUnrelatedWork",
            "InUseTextureWriteMapWaitsOnlyForItsLastSubmission",
            "SignaledTextureFenceMapsWhileAnotherDrainWaits",
            "TextureRemapReportsBothModesWhileSubmissionOwnsDevice",
            'ReadbackRefusesInvalidArgumentsDuringSubmission(invalid: "foreign")',
            'ReadbackRefusesInvalidArgumentsDuringSubmission(invalid: "stale")',
            'ReadbackRefusesInvalidArgumentsDuringSubmission(invalid: "unaligned")',
            "ZeroEnumeratedDevicesCarryTheCount",
            "IneligibleDevicesCarryTheCandidateDiagnostics",
            "FixtureReportsTheBelowThreeFragmentStorageLimit",
            "MipCapabilityMatchesTheAdapterProfile(feature: 35)",
            "MipCapabilityMatchesTheAdapterProfile(feature: 36)",
            "MipCapabilityMatchesTheAdapterProfile(feature: 38)",
            "MipCapabilityMatchesTheAdapterProfile(feature: 39)",
            'ValidationModesControlLayerFeaturesAndStrictDiagnostics(mode: "off")',
            'ValidationModesControlLayerFeaturesAndStrictDiagnostics(mode: "on")',
            'ValidationModesControlLayerFeaturesAndStrictDiagnostics(mode: "sync")',
            'ValidationModesControlLayerFeaturesAndStrictDiagnostics(mode: "strict")',
        )
    },
    "ctest-gpu-abi": set(),
    "ctest-gpu": set(),
    "ctest": {"abi.AbiHeaderIsC11", "khaoz_native_abi"},
}


def domain_ctest_names(domains, native):
    required = set()
    for domain in domain_set(domains):
        declaration = native / "ci" / "required-ctest" / f"{domain}.txt"
        names = (line.strip() for line in declaration.read_text(encoding="utf-8").splitlines())
        required.update(name for name in names if name and not name.startswith("#"))
    return required


def gpu_ctest_groups(native):
    names = domain_ctest_names("gpu", native)
    abi = {name for name in names if name.startswith("gpu.Abi.")}
    driver = {name for name in names if name.startswith(("gpu.Device.", "gpu.Wait."))}
    if not abi or not driver:
        raise ValueError("GPU required CTest roster needs both ABI and driver cases")
    if len(abi) + len(driver) != len(names):
        raise ValueError("GPU required CTest roster contains an unrecognised case group")
    return abi, driver


def check_results(root, suite, domains="", native=NATIVE):
    if suite not in ("ctest", "ctest-gpu-abi", "ctest-gpu"):
        counters = root.find(".//{*}Counters")
        results = [(result.attrib["testName"], result.get("outcome") == "Passed")
                   for result in root.findall(".//{*}UnitTestResult")]
        if counters is None or len(results) != int(counters.attrib["total"]):
            raise ValueError("TRX total does not match the recorded results")
    else:
        results = [(case.attrib["name"], case.get("status") == "run"
                    and not any(case.find(outcome) is not None for outcome in ("failure", "skipped", "error")))
                   for case in root.findall(".//testcase")]

    if not results:
        raise ValueError("No native test cases executed")

    required = REQUIRED[suite]
    if suite == "ctest":
        selected = domain_set(domains)
        required = required | domain_ctest_names(";".join(name for name in selected if name != "gpu"), native)
        if "gpu" in selected:
            abi, _ = gpu_ctest_groups(native)
            required = required | abi
    elif suite in ("ctest-gpu-abi", "ctest-gpu"):
        abi, driver = gpu_ctest_groups(native)
        required = abi if suite == "ctest-gpu-abi" else driver
    counts = Counter(name for name, _ in results)
    missing = sorted(name for name in required if counts[name] != 1)
    failed = sorted(name for name, passed in results if not passed)
    if missing or failed or len(results) < len(required):
        raise ValueError(f"Missing or duplicated required cases: {missing}. Failed or skipped cases: {failed}")
    return len(results)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("results")
    parser.add_argument("--suite", choices=REQUIRED, required=True)
    parser.add_argument("--domains", default="", help="semicolon-separated selected CTest domains")
    args = parser.parse_args()
    if args.domains and args.suite != "ctest":
        parser.error("--domains requires the ctest suite")
    try:
        count = check_results(ET.parse(args.results).getroot(), args.suite, args.domains)
    except (OSError, ET.ParseError, KeyError, ValueError) as error:
        parser.exit(1, f"Native test gate refused: {error}\n")
    print(f"Verified {count} passing {args.suite} cases, including all required cases")


if __name__ == "__main__":
    main()
