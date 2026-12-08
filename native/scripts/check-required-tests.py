#!/usr/bin/env python3
"""Refuse missing, skipped or failing managed native and CTest cases."""

import argparse
from collections import Counter
import json
import xml.etree.ElementTree as ET

from native_source import NATIVE
from native_stage import domain_set

LOADER_CLASS = "KhaozEngine.Tests.Native.NativeLoaderTests."
GPU_CLASS = "KhaozEngine.Tests.Gpu.VulkanCandidate.CandidateTests."
TEXTURED_GOLDEN_IDENTITIES = {
    "vulkan-textured-candidate": ("candidate", "CppVulkanProvider", "CppGpuDevice"),
    "vulkan-textured-control": ("control", "VulkanBackendProvider", "VulkanGpuDevice"),
}
TEXTURED_GOLDEN_CASES = {
    "KhaozEngine.Tests.Gpu.GoldenSnapshotTests.Golden3D_TexturedMesh",
    "KhaozEngine.Tests.Gpu.GoldenSnapshotShaderTraceTests.Golden3D_TexturedMeshUsesOnlyBundledShaders",
}
REQUIRED = {
    "vulkan-textured-candidate": TEXTURED_GOLDEN_CASES,
    "vulkan-textured-control": TEXTURED_GOLDEN_CASES,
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
    "managed-worlddata": {
        "KhaozEngine.Tests.WorldData.MathTraceTests.MathTraceMatchesGolden",
        "KhaozEngine.Tests.WorldData.PortableMathTests.PortableMathMatchesNativeExports",
    },
    "showcase-physics": {
        "KhaozEngine.Tests.Showcase.ShowcaseBackendSelectionTests.ExplicitJoltSelectionConstructsAJoltWorld",
    },
    "managed-gpu": {
        GPU_CLASS + case for case in (
            "HeadlessCreationUsesTheCandidate",
            "CandidateWindowedRefusalIdentifiesTheCocoaRouteAndMalformedPair",
            "ManagedWindowAdmissionReleasesBeforeRefusingPresentation(idleFails: False)",
            "ManagedWindowAdmissionReleasesBeforeRefusingPresentation(idleFails: True)",
            "ManagedWindowAdmissionKeepsEachAdapterRefusal",
            "ManagedWindowPresentRoutesTheBorrowedFramebufferAndRejectsStaleRecordings",
            "ManagedWindowClosePreservesTheDeviceForContextRetry",
            "ManagedWindowDetachAllocationFailureRetainsDeviceForRetry",
            "ManagedWindowCaptureSeparatesRequestedSupportAndCurrentImage",
            "ManagedWindowCopyReportsTheRefusingRuleAndIdentifiers",
            "ContextPreparesTheWin32PairOutsideTheCreationGate",
            "ResourceSetCreatesGraphicsDescriptors",
            'GraphicsLayoutAdmitsWritableDescriptors(kind: StructuredBufferReadWrite)',
            'GraphicsLayoutAdmitsWritableDescriptors(kind: TextureReadWrite)',
            "ResourceSetRefusesAWindowOutsideItsBuffer",
            "ResourceSetReportsMissingBufferUsage",
            "UniformLayoutRefusesNonUniformBufferWithControlReason",
            "StorageLayoutRefusesUniformOnlyBufferWithControlReason",
            "DynamicWritableLayoutReportsUniformOnlyOptionFirst",
            "ResourceLayoutAdmitsComputeVisibility",
            "CompiledGraphicsProgramCreatesShaderSet",
            "InvalidCompiledComputeEntryRemainsObservable",
            "CompiledComputeReportsMalformedSpirv(length: 4)",
            "CompiledComputeReportsMalformedSpirv(length: 21)",
            "CompiledComputeReportsInvalidWorkgroupAxis(x: 8, y: 0, z: 2, axis: 1, value: 0)",
            "CompiledComputeReportsInvalidWorkgroupAxis(x: 65536, y: 65535, z: 2, axis: 2, value: 2)",
            "CompiledComputeReportsDuplicateLogicalBinding",
            "ComputeCapabilityMatchesTheManagedVulkanDevice",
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
            "DepthTransfersUseTheMappedRowPitch(format: R32Float, managed: False, uploadFromStaging: False)",
            "DepthTransfersUseTheMappedRowPitch(format: D32FloatS8UInt, managed: False, uploadFromStaging: False)",
            "DepthTransfersUseTheMappedRowPitch(format: D32FloatS8UInt, managed: False, uploadFromStaging: True)",
            "DepthTransfersUseTheMappedRowPitch(format: R32Float, managed: True, uploadFromStaging: False)",
            "DepthTransfersUseTheMappedRowPitch(format: D32FloatS8UInt, managed: True, uploadFromStaging: False)",
            "DepthTransfersUseTheMappedRowPitch(format: D32FloatS8UInt, managed: True, uploadFromStaging: True)",
            "CubeArrayShaderSamplesTheSecondCube(managed: False)",
            "CubeArrayShaderSamplesTheSecondCube(managed: True)",
            "CubeAttachmentWritesTheFirstFaceOnly(managed: False)",
            "CubeAttachmentWritesTheFirstFaceOnly(managed: True)",
            "StorageAndSampledUsageCanShareATexture(managed: False)",
            "StorageAndSampledUsageCanShareATexture(managed: True)",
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
            "MappedBufferReadbackRefusesWithBothModes(candidate: True)",
            "MappedBufferReadbackRefusesWithBothModes(candidate: False)",
            "MappedBufferCopyAndUpdatesReportTheUsingCommand",
            "FencedTextureReadMapRefusesUnsignaledFence",
            "MappedTextureRefusalsBelongToTheCopyAndSubmitOperations",
            "CopyRejectsAResourceOwnedByAnotherCandidateDevice",
            "RecordedResourcesSurviveWrapperDisposal",
            "HeadlessPresentRefusesDisposal",
            "HeadlessResizeIsIgnoredEvenAfterDisposal",
            "RefusedPinnedAdapterCarriesItsKey",
            "ImplementedCapabilitiesMatchTheControlOnThePinnedAdapter",
            'PinnedAdapterResolvesCompletedFrameTimestamps(candidate: False)',
            'PinnedAdapterResolvesCompletedFrameTimestamps(candidate: True)',
            "ControlTimestampHostWaitSurfacesLatchedStrictValidation",
            "PipelineDiagnosticReadReportsCaptureWasNotRequested",
            "FrozenCompilerCaptureMatchesTheControlOnThePinnedAdapter",
            'BudgetedDiagnosticAdmissionMatchesTheControl(scenario: "capture-off")',
            'BudgetedDiagnosticAdmissionMatchesTheControl(scenario: "attempts-1")',
            'BudgetedDiagnosticAdmissionMatchesTheControl(scenario: "attempts-2")',
            'BudgetedDiagnosticAdmissionMatchesTheControl(scenario: "attempts-3")',
            'BudgetedDiagnosticAdmissionMatchesTheControl(scenario: "cancelled")',
            'BudgetedDiagnosticAdmissionMatchesTheControl(scenario: "cancel-in-check")',
            'BudgetedDiagnosticAdmissionMatchesTheControl(scenario: "throwing-check")',
            'BudgetedDiagnosticAdmissionMatchesTheControl(scenario: "compiler-flags")',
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
        )
    },
    "managed-gpu-wait": {
        GPU_CLASS + case for case in (
            "ComputePipelineReportsTheDynamicUniformLimit",
            "InconclusiveWaitPreservesWorkForTheNextDrain",
            "InterleavedRecordingsKeepTheirDataAcrossListAndFenceReuse",
            "ControlResetPendingFenceTracksOnlyReplacementSubmission",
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
            "DeviceCreationFailureReportsTheDriverCallAndResult",
            'InstanceVersionRefusalsMatchControl(scenario: "version-select-negative")',
            'InstanceVersionRefusalsMatchControl(scenario: "version-select-missing")',
            'InstanceVersionRefusalsMatchControl(scenario: "version-select-low")',
            'InstanceVersionRefusalsMatchControl(scenario: "version-fallback-negative")',
            'InstanceVersionRefusalsMatchControl(scenario: "version-diagnostic-negative")',
            'InstanceVersionRefusalsMatchControl(scenario: "version-diagnostic-missing")',
            'InstanceVersionRefusalsMatchControl(scenario: "version-diagnostic-low")',
            'InstanceVersionRefusalsMatchControl(scenario: "version-select-missing-create")',
            'InstanceVersionRefusalsMatchControl(scenario: "version-select-missing-extensions")',
            'InstanceVersionRefusalsMatchControl(scenario: "version-diagnostic-missing-create")',
            'InstanceVersionRefusalsMatchControl(scenario: "version-diagnostic-missing-extensions")',
            'InstanceVersionRefusalsMatchControl(scenario: "version-globals-create-failure")',
            'InstanceVersionRefusalsMatchControl(scenario: "version-omit-layers")',
            "IneligibleDevicesCarryTheCandidateDiagnostics",
            "FixtureReportsTheBelowThreeFragmentStorageLimit",
            "FinishedTailReportsTimestampDeviceLossWithoutPublishingTicks",
            'ExecutableMetadataRequiresTheFeatureAndKeepsItsWitness(feature: False)',
            'ExecutableMetadataRequiresTheFeatureAndKeepsItsWitness(feature: True)',
            "EnumeratedExecutablesSurviveAnEmptyStatisticSet",
            "MalformedStatisticTagRefusesWithoutPublishingOutput",
            'CandidateWireBoundaryPreservesTheManagedPrefix(delta: -1)',
            'CandidateWireBoundaryPreservesTheManagedPrefix(delta: 0)',
            'CandidateWireBoundaryPreservesTheManagedPrefix(delta: 1)',
            'CompilerEvidenceDifferential(scenario: "cancel-after-snapshot", lossStep: 0)',
            'CompilerEvidenceDifferential(scenario: "cancel-at-count", lossStep: 0)',
            'CompilerEvidenceDifferential(scenario: "empty-executables", lossStep: 0)',
            'CompilerEvidenceDifferential(scenario: "empty-statistics", lossStep: 0)',
            'CompilerEvidenceDifferential(scenario: "excess-fill", lossStep: 0)',
            'CompilerEvidenceDifferential(scenario: "excess-fill-and-limit", lossStep: 0)',
            'CompilerEvidenceDifferential(scenario: "excess-statistic-fill", lossStep: 0)',
            'CompilerEvidenceDifferential(scenario: "executables-above", lossStep: 0)',
            'CompilerEvidenceDifferential(scenario: "executables-below", lossStep: 0)',
            'CompilerEvidenceDifferential(scenario: "executables-fit", lossStep: 0)',
            'CompilerEvidenceDifferential(scenario: "flags-above", lossStep: 0)',
            'CompilerEvidenceDifferential(scenario: "flags-below", lossStep: 0)',
            'CompilerEvidenceDifferential(scenario: "flags-fit", lossStep: 0)',
            'CompilerEvidenceDifferential(scenario: "loss-first-count", lossStep: 3)',
            'CompilerEvidenceDifferential(scenario: "loss-first-fill", lossStep: 4)',
            'CompilerEvidenceDifferential(scenario: "loss-properties-count", lossStep: 1)',
            'CompilerEvidenceDifferential(scenario: "loss-properties-fill", lossStep: 2)',
            'CompilerEvidenceDifferential(scenario: "loss-second-count", lossStep: 5)',
            'CompilerEvidenceDifferential(scenario: "loss-second-fill", lossStep: 6)',
            'CompilerEvidenceDifferential(scenario: "limit-before-terminal-check", lossStep: 0)',
            'CompilerEvidenceDifferential(scenario: "malformed", lossStep: 0)',
            'CompilerEvidenceDifferential(scenario: "nan", lossStep: 0)',
            'CompilerEvidenceDifferential(scenario: "negative-infinity", lossStep: 0)',
            'CompilerEvidenceDifferential(scenario: "per-executable-above", lossStep: 0)',
            'CompilerEvidenceDifferential(scenario: "per-executable-below", lossStep: 0)',
            'CompilerEvidenceDifferential(scenario: "per-executable-fit", lossStep: 0)',
            'CompilerEvidenceDifferential(scenario: "positive-infinity", lossStep: 0)',
            'CompilerEvidenceDifferential(scenario: "pre-cancelled", lossStep: 0)',
            'CompilerEvidenceDifferential(scenario: "retry-loss", lossStep: 0)',
            'CompilerEvidenceDifferential(scenario: "retry-statistic-loss", lossStep: 0)',
            'CompilerEvidenceDifferential(scenario: "text-above", lossStep: 0)',
            'CompilerEvidenceDifferential(scenario: "text-below", lossStep: 0)',
            'CompilerEvidenceDifferential(scenario: "text-fit", lossStep: 0)',
            'CompilerEvidenceDifferential(scenario: "throw-after-snapshot", lossStep: 0)',
            'CompilerEvidenceDifferential(scenario: "throw-at-count", lossStep: 0)',
            'CompilerEvidenceDifferential(scenario: "total-above", lossStep: 0)',
            'CompilerEvidenceDifferential(scenario: "total-below", lossStep: 0)',
            'CompilerEvidenceDifferential(scenario: "total-fit", lossStep: 0)',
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
            'TextureAdmissionRefusalsMatchControl(scenario: "texture-probe-cube-control")',
            'TextureAdmissionRefusalsMatchControl(scenario: "texture-probe-cube-candidate")',
            'TextureAdmissionRefusalsMatchControl(scenario: "texture-probe-usage-control")',
            'TextureAdmissionRefusalsMatchControl(scenario: "texture-probe-usage-candidate")',
            'TextureAdmissionRefusalsMatchControl(scenario: "texture-probe-mips-control")',
            'TextureAdmissionRefusalsMatchControl(scenario: "texture-probe-mips-candidate")',
            'TextureAdmissionRefusalsMatchControl(scenario: "texture-probe-mips-cube-control")',
            'TextureAdmissionRefusalsMatchControl(scenario: "texture-probe-mips-cube-candidate")',
            'TextureAdmissionRefusalsMatchControl(scenario: "texture-probe-matrix-candidate")',
            'TextureAdmissionRefusalsMatchControl(scenario: "texture-probe-matrix-control")',
            'TextureAdmissionRefusalsMatchControl(scenario: "texture-probe-msaa-copy-control")',
            'TextureAdmissionRefusalsMatchControl(scenario: "texture-probe-msaa-copy-candidate")',
            "DeviceStateIsRefusedAheadOfTextureUsageAndPayload",
            'TextureAdmissionRefusalsMatchControl(scenario: "texture-probe-transfer-control")',
            'TextureAdmissionRefusalsMatchControl(scenario: "texture-probe-transfer-candidate")',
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
        "KhaozEngine.Tests.Gpu.CandidateFrameBoundaryParityTests.IdlePresentLatchesCounterLossLikeTheControl",
    },
    "ctest-gpu-abi": set(),
    "ctest-gpu": set(),
    "ctest": {"abi.AbiHeaderIsC11", "khaoz_native_abi"},
}

COCOA_TESTS = {
    "gpu.Abi.CocoaMetalAdmissionRequiresTheProcessMainThread",
    "gpu.Abi.CocoaCustodyPreservesHostMetalLayers",
    "gpu.Abi.CocoaCustodyRetiresOnlyItsAttachmentBeforeReturningTheHost",
    "gpu.Abi.CocoaCustodyCanRecreateAfterAnAttachmentRefusal",
    "gpu.Abi.CocoaAdmissionRequiresReversibleLayerAttachment",
    "gpu.Abi.CocoaWindowedExportAdmitsLiveWindowsAndReportsTypedRefusals",
    "gpu.Abi.CocoaWindowedExportCreatesAndRecreatesADeviceOnTheSameHost",
    "gpu.Abi.CocoaCloseRetriesMandatoryCleanupWithoutReleasingTheLease",
    "gpu.Metal.MetalCocoaFrameConfiguresAndReturnsTheOwnedView",
    "gpu.Metal.MetalNilDrawableRendersAnOrphanAndRecoversTheNextFrame",
    "gpu.Metal.MetalCocoaNonzeroHiddenExtentRendersAndSameSizeRestoreAcquires",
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
    "gpu.Metal.MetalCocoaCloseRefusesWhileAWorkerIsInTheLayer",
    "gpu.Metal.MetalCocoaCloseRefusesFromAPresentCallback",
    "gpu.Metal.MetalCocoaCloseRetiresTheLeaseWithNoHostCall",
    "gpu.Metal.MetalCocoaCloseRetainsTheDeviceWhileTheUnpresentedWriterIsInFlight",
    "gpu.Metal.MetalCocoaCloseRetiresTheMatchingDrawableAcrossResize",
    "gpu.Metal.MetalCocoaPresentCompletesBeforeTheNextFrameWriter",
    "gpu.Metal.MetalCocoaClosePreventsAWaitingWriterFromEnteringTheLayer",
    "gpu.Metal.MetalCocoaCloseRefusesFromANotificationGetter",
    "gpu.Metal.MetalWorkerBindsTheBorrowedFramebufferDuringResize",
    "gpu.Metal.MetalCocoaPendingResizeExcludesTheNextAcquireUntilApplied",
    "gpu.Metal.MetalCocoaCaptureRequestDuringPresentGatesTheNextAcquire",
    "gpu.Metal.MetalCocoaCaptureRefusesTheOrphanAndCopiesAfterRestore",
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


def check_results(root, suite, domains="", native=NATIVE, *, require_cocoa=False):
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
            if require_cocoa:
                required |= COCOA_TESTS
    elif suite in ("ctest-gpu-abi", "ctest-gpu"):
        abi, driver = gpu_ctest_groups(native)
        required = abi if suite == "ctest-gpu-abi" else driver
    counts = Counter(name for name, _ in results)
    missing = sorted(name for name in required if counts[name] != 1)
    failed = sorted(name for name, passed in results if not passed)
    if missing or failed or len(results) < len(required):
        raise ValueError(f"Missing or duplicated required cases: {missing}. Failed or skipped cases: {failed}")
    if suite in TEXTURED_GOLDEN_IDENTITIES:
        check_textured_golden_proof(root, TEXTURED_GOLDEN_IDENTITIES[suite])
    return len(results)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("results")
    parser.add_argument("--suite", choices=REQUIRED, required=True)
    parser.add_argument("--domains", default="", help="semicolon-separated selected CTest domains")
    parser.add_argument("--require-cocoa", action="store_true", help="require Cocoa cases when GPU tests run")
    args = parser.parse_args()
    if args.domains and args.suite != "ctest":
        parser.error("--domains requires the ctest suite")
    if args.require_cocoa and args.suite != "ctest":
        parser.error("--require-cocoa requires the ctest suite")
    try:
        count = check_results(ET.parse(args.results).getroot(), args.suite, args.domains, require_cocoa=args.require_cocoa)
    except (OSError, ET.ParseError, KeyError, ValueError) as error:
        parser.exit(1, f"Native test gate refused: {error}\n")
    print(f"Verified {count} passing {args.suite} cases, including all required cases")


if __name__ == "__main__":
    main()
