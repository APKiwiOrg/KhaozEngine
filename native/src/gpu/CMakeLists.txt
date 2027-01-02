set(vendor "${PROJECT_SOURCE_DIR}/third_party")
add_library(khaoz_native_gpu_deps STATIC "${vendor}/volk/volk.c")
set_target_properties(khaoz_native_gpu_deps PROPERTIES POSITION_INDEPENDENT_CODE ON)
target_include_directories(khaoz_native_gpu_deps SYSTEM PUBLIC
    "${vendor}/volk" "${vendor}/vulkan-headers/include" "${vendor}/vma/include")
target_compile_definitions(khaoz_native_gpu_deps PUBLIC
    VK_NO_PROTOTYPES VMA_STATIC_VULKAN_FUNCTIONS=0 VMA_DYNAMIC_VULKAN_FUNCTIONS=1)
target_link_libraries(khaoz_native_gpu_deps PUBLIC ${CMAKE_DL_LIBS})
target_link_libraries(khaoz_native_objects PRIVATE khaoz_native_gpu_deps)
target_sources(khaoz_native_objects PRIVATE
    shader_api.cpp compute_api.cpp frame_boundary_api.cpp device_loss_api.cpp device_memory_api.cpp capability_api.cpp framebuffer_api.cpp resolve_api.cpp attachment_clear_api.cpp
    timestamp_api.cpp diagnostics_api.cpp diagnostic_json.cpp device_api.cpp legacy_api.cpp texture_release.cpp texture_hold.cpp
    presentation/window_host.cpp presentation/windowed_api.cpp
    vulkan/gpu_api.cpp vulkan/buffer_api.cpp vulkan/queue_api.cpp
    vulkan/surface_admission.cpp vulkan/adapter.cpp vulkan/device.cpp vulkan/device_activity.cpp vulkan/loader.cpp vulkan/memory.cpp vulkan/recording.cpp vulkan/uniform_front.cpp
    vulkan/submission.cpp vulkan/frame_boundary.cpp vulkan/window_frames.cpp vulkan/window_recovery.cpp
    vulkan/swapchain_generation.cpp vulkan/swapchain_capture.cpp vulkan/validation.cpp
    vulkan/shader_module_cache.cpp vulkan/shader_program_api.cpp
    vulkan/vertex_shader_inputs.cpp vulkan/spirv_vertex_specialization.cpp vulkan/vertex_pipeline_input.cpp
    vulkan/pipeline_cache.cpp vulkan/pipeline_cache_api.cpp
    vulkan/graphics_pipeline.cpp vulkan/graphics_pipeline_state.cpp vulkan/graphics_pipeline_api.cpp
    vulkan/attachment_support.cpp vulkan/capability_contract.cpp vulkan/framebuffer.cpp vulkan/rendering.cpp
    vulkan/compute.cpp vulkan/compute_recording.cpp vulkan/shader_access_tracker.cpp
    vulkan/draw_api.cpp vulkan/draw_recording.cpp vulkan/geometry_api.cpp vulkan/geometry_recording.cpp
    vulkan/pipeline_descriptor_limits.cpp
    vulkan/resource_descriptor_api.cpp vulkan/resource_layout.cpp vulkan/resource_set.cpp vulkan/descriptor_pools.cpp
    vulkan/image_layout_tracker.cpp vulkan/sampler.cpp vulkan/texture.cpp vulkan/texture_api.cpp vulkan/texture_recording.cpp
    vulkan/texture_mipmaps.cpp vulkan/texture_resolve.cpp vulkan/texture_support.cpp vulkan/timestamp_pool.cpp
    vulkan/pipeline_diagnostics.cpp)

if(WIN32)
    target_sources(khaoz_native_objects PRIVATE presentation/win32_vulkan_window.cpp)
    target_link_libraries(khaoz_native_objects PRIVATE user32)
elseif(CMAKE_SYSTEM_NAME STREQUAL "Linux")
    target_sources(khaoz_native_objects PRIVATE presentation/xlib_vulkan_window.cpp
        presentation/wayland_vulkan_window.cpp)
elseif(APPLE)
    add_subdirectory(metal)
endif()

option(KHAOZ_NATIVE_BUILD_WINDOW_PROBE "Build the diagnostic Vulkan window frame probe" OFF)
if(KHAOZ_NATIVE_BUILD_WINDOW_PROBE)
    add_subdirectory("${PROJECT_SOURCE_DIR}/probes/window-system/candidate"
        "${PROJECT_BINARY_DIR}/window-system-candidate-build")
endif()

if(BUILD_TESTING)
    add_executable(khaoz_gpu_cold_owner_tests ../../tests/doctest_main.cpp ../../tests/test_gpu_cold_owner.cpp)
    target_include_directories(khaoz_gpu_cold_owner_tests PRIVATE "${PROJECT_SOURCE_DIR}/src")
    target_link_libraries(khaoz_gpu_cold_owner_tests PRIVATE
        khaoz_native_objects khaoz_native_gpu_deps khaoz_native_doctest khaoz_native_warnings)
    khaoz_add_doctest(gpu.Abi.ColdLegacyCallsPreserveAdmissionBeforeRegistryAllocation 1
        TARGET khaoz_gpu_cold_owner_tests --case-sensitive=true
        --test-case=ColdLegacyCallsPreserveAdmissionBeforeRegistryAllocation)
    khaoz_add_doctest(gpu.Abi.WindowStartupRevokesBothTokensUnderHostAllocationFailure 1
        TARGET khaoz_gpu_cold_owner_tests --case-sensitive=true
        --test-case=WindowStartupRevokesBothTokensUnderHostAllocationFailure)
    set_tests_properties(gpu.Abi.WindowStartupRevokesBothTokensUnderHostAllocationFailure PROPERTIES TIMEOUT 15)
    khaoz_add_doctest(gpu.Abi.WindowCloseRetainsTheLeaseWhileCheckingTimestampFencesUnderAllocationFailure 1
        TARGET khaoz_gpu_cold_owner_tests --case-sensitive=true
        --test-case=WindowCloseRetainsTheLeaseWhileCheckingTimestampFencesUnderAllocationFailure)
    set_tests_properties(gpu.Abi.WindowCloseRetainsTheLeaseWhileCheckingTimestampFencesUnderAllocationFailure
        PROPERTIES TIMEOUT 15)

    target_sources(khaoz_native_tests PRIVATE ../../tests/test_gpu_descriptor_retention.cpp
        ../../tests/test_gpu_shader_contract.cpp ../../tests/test_gpu_compute_contract.cpp
        ../../tests/test_gpu_frame_boundary.cpp ../../tests/test_gpu_capability_contract.cpp
        ../../tests/test_gpu_counter_contract.cpp ../../tests/test_gpu_query_contract.cpp ../../tests/test_gpu_handle_borrow.cpp
        ../../tests/test_gpu_resolve_lifetime.cpp ../../tests/test_gpu_uniform_slots.cpp ../../tests/test_gpu_upload_blocks.cpp
        ../../tests/test_gpu_staging_cleanup.cpp ../../tests/test_gpu_attachment_clear_contract.cpp
        ../../tests/test_gpu_windowed_contract.cpp
        ../../tests/test_gpu_vulkan_surface_admission.cpp ../../tests/test_gpu_vulkan_window_lifetime.cpp
        ../../tests/test_gpu_vulkan_window_frames.cpp ../../tests/test_gpu_vulkan_window_present_idle.cpp
        ../../tests/test_gpu_vulkan_swapchain_capture.cpp ../../tests/test_gpu_vulkan_memory.cpp
        ../../tests/test_gpu_vulkan_validation.cpp ../../tests/test_gpu_vulkan_pipeline_cache.cpp)
    add_library(khaoz_gpu_window_fixture SHARED ../../tests/gpu_window_fixture.cpp)
    target_include_directories(khaoz_gpu_window_fixture PRIVATE "${PROJECT_SOURCE_DIR}/src")
    target_compile_definitions(khaoz_gpu_window_fixture PRIVATE KHAOZ_NATIVE_FIXTURE_BUILD)
    target_link_libraries(khaoz_gpu_window_fixture PRIVATE khaoz_native_objects khaoz_native_gpu_deps
        khaoz_native_warnings)
    set_target_properties(khaoz_gpu_window_fixture PROPERTIES LIBRARY_OUTPUT_DIRECTORY "${PROJECT_BINARY_DIR}"
        RUNTIME_OUTPUT_DIRECTORY "${PROJECT_BINARY_DIR}")
    foreach(case WindowSelectionRanksOnlyAdmittedAdapters WindowLogicalDeviceUsesOneQueueForCombinedFamilies
        WindowAdmissionReportsMixedAdapterRejections WindowSelectorDeclineIgnoresAnOtherwiseRejectedName
        WindowOpenTellsAMissingDriverFromAMissingWindowExtension DeviceSelectionTellsNoDeviceFromAFailedDeviceList
        WindowDeviceDestroyRequiresTheOwnerThread WindowOpenUnwindsTheDeviceSurfaceInstanceAndLease
        VulkanSeparatesAdapterIdentityFromDeviceSoftwareDiagnostics)
        khaoz_add_doctest("gpu.Abi.${case}" 1
            --case-sensitive=true --test-suite=GpuVulkanWindowLifetime "--test-case=${case}")
    endforeach()
    foreach(case ReplacedTargetsKeepAnIdleDeviceAtTheSameDriverMemory
        ALargeResourceReturnsItsDriverMemoryBesideASmallNeighbour ARefusedOwnAllocationUsesTheRoomInABlock)
        khaoz_add_doctest("gpu.Abi.${case}" 1
            --case-sensitive=true --test-suite=GpuVulkanMemory "--test-case=${case}")
    endforeach()
    foreach(case WindowFramePreservesAnUnusedAcquire WindowFrameOffscreenWorkDoesNotConsumeTheAcquire
        WindowFramePresentsAfterTheLastImageWriterOnEitherQueue WindowFrameWaitsBeforeReusingAnAcquireSemaphore
        WindowFrameRejectsARecordedImageAfterItWasPresented
        WindowFrameCannotBindUntilItHasAnAcquiredImage WindowFrameSnapshotUsesSurfaceExtentAndKeepsItsBorrowedToken
        WindowPresentationSnapshotRejectsAnInvalidHeader WindowFrameRejectedWriterLeavesAcquireAvailableForRetry
        WindowFrameHostReentryCanReadStateWhileQueueAdmissionIsReserved
        WindowFrameRecoversFromAnOutOfDateFirstAcquire WindowFrameBoundsAnOutOfDateReacquireAndOffersAnOrphan
        WindowFrameSuboptimalAcquireKeepsTheRenderableImage WindowFrameRetirementWaitsForTheMatchingPresent
        WindowFramePollFailurePreservesPendingRetirement
        WindowFrameZeroExtentRestoresAtTheSameSize WindowFrameHiddenHostDoesNotAcquireBeforeItsFirstConfigure
        WindowFrameCoalescesExtentAndVsyncBeforeAcquiring
        WindowFrameFailedReplacementNeverReusesTheRetiredOldSwapchain WindowFrameIncompatibleReplacementPreservesTheFramebufferFormat
        WindowFrameSurfaceLossKeepsOffscreenRenderingAndEndsWsi WindowFrameDeviceLossLatchesAndReleasesTheInstanceChild
        WindowFrameNamesALossMetByAHostCompletionFence
        WindowFramePresentEnqueueFailureCanRetryTheSameSignal WindowFrameCloseIsRefusedDuringFirstAcquireAndCanRetryWhileItsSignalIsHeld
        WindowFrameCloseRetainsTheWindowWhenPresentDrainIsInconclusive WindowFrameFailedAttachReleasesTheWindowAndPartialGeneration)
        khaoz_add_doctest("gpu.Abi.${case}" 1
            --case-sensitive=true --test-suite=GpuVulkanWindowFrames "--test-case=${case}")
        set_tests_properties("gpu.Abi.${case}" PROPERTIES TIMEOUT 15)
    endforeach()
    foreach(case WindowPresentIdleOpensWithoutFencesAndWaitsOnlyBeforeItReleases
        WindowPresentIdleRetiresAReplacedSwapchainAfterItsGraphicsWork
        WindowPresentIdleReleasesTheSwapchainOfALostSurface
        WindowPresentIdleKeepsTheWindowUntilTheCloseWaitSucceeds
        WindowPresentIdleEndsWhenTheDeviceIsLost
        WindowPresentIdleHoldsTheSubmissionGateOnlyForASharedQueue
        WindowPresentFencesNeverWaitForAnIdleQueue)
        khaoz_add_doctest("gpu.Abi.${case}" 1
            --case-sensitive=true --test-suite=GpuVulkanWindowPresentIdle "--test-case=${case}")
        set_tests_properties("gpu.Abi.${case}" PROPERTIES TIMEOUT 15)
    endforeach()
    foreach(case WindowCaptureRequeriesSurfaceUsageOnRecreation WindowCaptureRejectsInvalidConfigurationWithoutQueuingAChange
        WindowCaptureRefusesForeignHandlesWithoutRecording WindowCaptureRejectsPreviouslyBoundImageAfterPresent
        WindowCaptureReportsTheAcquiredShapeForAMismatchedDestination
        WindowCaptureCopiesThePendingClearOfTheBoundImage)
        khaoz_add_doctest("gpu.Abi.${case}" 1
            --case-sensitive=true --test-suite=GpuVulkanWindowCapture "--test-case=${case}")
    endforeach()
    foreach(case PipelineCacheServesItsSeedToEveryPipelineAndTakesNoSecondOne
        PipelineCacheRefusedSeedLeavesAnEmptyCacheForTheFirstPipeline PipelineCacheReadWritesTheWholeCacheOrNothing)
        khaoz_add_doctest("gpu.Abi.${case}" 1
            --case-sensitive=true --test-suite=GpuVulkanPipelineCache "--test-case=${case}")
    endforeach()
    khaoz_add_doctest(gpu.Abi.ValidationCountsEveryErrorExceptUnknownPortabilityStructures 1
        --case-sensitive=true --test-suite=GpuVulkanValidation
        --test-case=ValidationCountsEveryErrorExceptUnknownPortabilityStructures)
    foreach(case WindowExtensionsRequireEachLeaseExtension WindowQueuesPreferACombinedFamilyEvenAfterSplitIsPossible
        WindowQueuesKeepDistinctGraphicsAndPresentFamilies WindowQueuesRejectAnAdapterWithoutSwapchain
        WindowQueuesRejectAQueueWithoutSurfaceSupport WindowQueuesRejectAnUnusableSurfaceProfile
        WindowQueueQueryPreservesTheVulkanFailure)
        khaoz_add_doctest("gpu.Abi.${case}" 1
            --case-sensitive=true --test-suite=GpuVulkanSurfaceAdmission "--test-case=${case}")
    endforeach()
    foreach(case
        WindowedHeadersRejectSizeAndVersionSeparately
        WindowedRejectsUnassignedFlagsAndReservedFields
        WindowedRejectsUnknownKindAndIncorrectHandlePairs
        WindowedReusesValidatedStartupOptions
        WindowedExportIdentifiesUnavailableRoutes
        WindowLeaseRetainsOnlyProviderOwnedWindows
        WindowLeaseRejectsTheWrongOwnerThread
        WindowLeaseRejectsAProviderKindMismatch
        WindowLeasePublishesASameSizeRestore
        WindowLeaseAcceptsACocoaViewOrLayer
        WindowSurfaceUnwindsBeforeInstanceAndLease
        WindowLeaseRollsBackAnAcquiredHold
        WindowSurfaceRollsBackCreationBeforeOwnershipTransfers
        WindowSurfaceCanUseInstanceDestroy
        ForeignSurfaceDoesNotDestroyOutputFromAFailedDriverCall
    )
        khaoz_add_doctest("gpu.Abi.${case}" 1
            --case-sensitive=true --test-suite=GpuWindowedContract "--test-case=${case}")
    endforeach()
    if(APPLE)
        target_sources(khaoz_native_tests PRIVATE ../../tests/test_gpu_cocoa_attachment.mm)
        target_sources(khaoz_native_tests PRIVATE ../../tests/metal_window_fixture.mm
            ../../tests/metal_window_recording_fixture.cpp ../../tests/metal_window_test_observers.cpp
            ../../tests/test_gpu_metal_window_frames.mm)
        target_sources(khaoz_gpu_window_fixture PRIVATE ../../tests/metal_window_fixture.mm
            ../../tests/metal_window_recording_fixture.cpp)
        target_include_directories(khaoz_gpu_window_fixture SYSTEM PRIVATE "${vendor}/metal-cpp")
        foreach(case MetalPresentationBindingDefersAcquisitionUntilAWrite MetalCocoaFrameConfiguresAndReturnsTheOwnedView
            MetalNilDrawableRendersAnOrphanAndRecoversTheNextFrame MetalSplitRetryProtectsEachSubmittedPrefix
            MetalRepeatedDrawAfterASplitIsListedForItsOwnSubmit
            MetalUniformWriteReachesAnOlderOpenList MetalUniformWriteRefusesBytesAnOlderPrefixHasRead
            MetalListsOfOneWindowFrameSubmitWithoutAWait MetalSplitWindowFrameKeepsItsUniformWritesInOrder
            MetalSplitKeepsTheLogicalRecordingLifetime
            MetalSplitWindowFrameKeepsItsUniformWriteFromADeviceWrite
            MetalSplitWindowFrameKeepsItsUniformWriteWhenTheFirstPartIsRefused
            MetalCocoaNonzeroHiddenExtentRendersAndSameSizeRestoreAcquires
            MetalCocoaFullScreenEntrySkipsDrawablesUntilTheHostRecovers
            MetalCocoaBackingScaleChangeRenewsTheDrawableAndKeepsTheExtent
            MetalCocoaHostResizeChangesTheExtentOnlyWhenRequested
            MetalCocoaInterruptedOpenTakesTheExtentFromTheFirstStableSample
            MetalCocoaInterruptedOpenStaysGatedUntilAnOwnerBoundaryAppliesTheHost
            MetalCocoaInterruptedOpenRecoversFromAnOversizedHostSample
            MetalCocoaNestedNotificationsInvalidateAnAcquireInProgress
            MetalCocoaNestedResizeInvalidatesTheAcquireAndKeepsTheExtent MetalCocoaPolledScaleChangeKeepsTheExtent
            MetalCocoaColorSpaceNotificationOnlyInvalidatesTheDrawable
            MetalCocoaKeepsAppliedGeometryWhileBoundsAndScaleAreUnstable
            MetalCocoaInvalidatedMetricsRetryAtTheNextFrameBoundary MetalRejectsAnActualDrawableTextureOfTheWrongSize
            MetalCocoaCloseRefusesWhileAWorkerIsInTheLayer MetalCocoaCloseRefusesFromAPresentCallback
            MetalCocoaCloseRetiresTheLeaseWithNoHostCall MetalCocoaPresentCompletesBeforeTheNextFrameWriter
            MetalCocoaCloseRetainsTheDeviceWhileTheUnpresentedWriterIsInFlight
            MetalCocoaCloseRetiresTheMatchingDrawableAcrossResize
            MetalLayerPresentsGoOnWhileTheSystemKeepsTheirDrawables
            MetalCocoaClosePreventsAWaitingWriterFromEnteringTheLayer
            MetalCocoaCloseRefusesFromANotificationGetter MetalWorkerBindsTheBorrowedFramebufferDuringResize
            MetalCocoaPendingResizeExcludesTheNextAcquireUntilApplied
            MetalCocoaCaptureRequestDuringPresentGatesTheNextAcquire MetalCocoaCaptureRefusesTheOrphanAndCopiesAfterRestore)
            khaoz_add_doctest("gpu.Metal.${case}" 1 --case-sensitive=true --test-suite=GpuMetalWindowFrames
                "--test-case=${case}")
            set_tests_properties("gpu.Metal.${case}" PROPERTIES TIMEOUT 15)
        endforeach()

        khaoz_add_doctest(gpu.Abi.CocoaMetalAdmissionRequiresTheProcessMainThread 1
            --case-sensitive=true --test-suite=GpuWindowedContract --test-case=CocoaMetalAdmissionRequiresTheProcessMainThread)
        foreach(case CocoaCustodyPreservesHostMetalLayers CocoaCustodyReplacesAppKitsLayerAndReturnsTheView
            CocoaCustodyRetiresOnlyItsAttachmentBeforeReturningTheHost
            CocoaCustodyCanRecreateAfterAnAttachmentRefusal CocoaAdmissionRequiresReversibleLayerAttachment
            CocoaWindowedExportAdmitsLiveWindowsAndReportsTypedRefusals
            CocoaWindowedExportCreatesAndRecreatesADeviceOnTheSameHost
            CocoaCloseRetriesMandatoryCleanupWithoutReleasingTheLease)
            khaoz_add_doctest("gpu.Abi.${case}" 1
                --case-sensitive=true --test-suite=GpuCocoaAttachment "--test-case=${case}")
        endforeach()
    endif()
    foreach(case AttachmentClearStateRoutesToTheRequestedRecording AttachmentClearStateRejectsUnsupportedBackends
        AttachmentClearStateRejectsNullOutput AttachmentClearStateRejectsWrongSize AttachmentClearStateRejectsWrongVersion
        AttachmentClearStateRejectsValidationReentry AttachmentClearStateRejectsAReleasedRecording
        AttachmentClearStateRejectsTheWrongKind AttachmentClearStateRejectsAForeignRecording)
        khaoz_add_doctest("gpu.Abi.${case}" 1
            --case-sensitive=true --test-suite=GpuAttachmentClearContract "--test-case=${case}")
    endforeach()
    khaoz_add_doctest(gpu.Abi.UniformSlotsReportEveryRangeThatSharesASlot 1
        --case-sensitive=true --test-suite=GpuUniformSlots --test-case=UniformSlotsReportEveryRangeThatSharesASlot)
    foreach(case UploadBlocksChooseTheSmallestFitAndPackAlignedWrites UploadBlocksRespectTheFreeLimitAndExpireAfterUnusedSubmissions
        UploadBlocksMakeRoomByPushingOutTheLongestWaiting)
        khaoz_add_doctest("gpu.Abi.${case}" 1 --case-sensitive=true --test-suite=GpuUploadBlocks "--test-case=${case}")
    endforeach()
    foreach(case FrameBoundaryRoutesToTheOwningBackend FrameBoundaryRejectsAStaleDevice
        FrameBoundaryRejectsAResourceHandle FrameBoundaryTraceRefusalLeavesTheArmUntouched)
        khaoz_add_doctest("gpu.Abi.${case}" 1
            --case-sensitive=true --test-suite=GpuFrameBoundary "--test-case=${case}")
    endforeach()
    foreach(case CounterReadDoesNotTakeTheRegistryGate CounterReadPreservesRefusedOutput CounterReadRejectsAnOldGeneration
        CounterReadDoesNotTakeTheDeviceGates CounterReadPreservesHistoryAcrossFaultAndLoss)
        khaoz_add_doctest("gpu.Abi.${case}" 1
            --case-sensitive=true --test-suite=GpuCounterContract "--test-case=${case}")
    endforeach()
    foreach(case CapabilityDescriptionRoutesToTheOwner CapabilityDescriptionReportsDefaultBackendRefusal
        CapabilityDescriptionRejectsValidationReentry CapabilityDescriptionRejectsStaleDevice
        CapabilityDescriptionRejectsWrongKind CapabilityDescriptionRejectsWrongSize CapabilityDescriptionRejectsWrongVersion
        CapabilityDescriptionV4PreservesRefusedOutput
        ResolveRoutesBothStoreActions ResolveReportsDefaultBackendRefusal ResolveRejectsWrongSize ResolveRejectsWrongVersion
        ResolveRejectsStaleTexture ResolveRejectsWrongKind ResolveRejectsForeignTexture ResolveRejectsNonBooleanPreservation
        ResolveRejectsValidationReentry ResolveRejectsAnInactiveRecording ResolveRejectsShapeMismatch)
        khaoz_add_doctest("gpu.Abi.${case}" 1
            --case-sensitive=true --test-suite=GpuCapabilityContract "--test-case=${case}")
    endforeach()
    foreach(case
        TimestampPoolIsCreatedUnderItsDevice TimestampPoolRejectsZeroCapacity
        TimestampMarkersRouteToTheOwningRecording TimestampRefusalIdentifiesTheRecording
        TimestampFinalIndexRefusalIdentifiesTheLastIndex TimestampCommandRejectsForeignPool
        TimestampPollRejectsTooSmallOutput TimestampPollKeepsOutputUntilReady
        TimestampPollKeepsTheDeviceThroughPublicationAndChildRelease
        TimestampPollRejectsInvalidCalibrationWithoutPublishing DiagnosticReadRoutesBothKindsAndPreservesTheTail
        DiagnosticReadReportsInsufficientCapacityWithoutPublishing DiagnosticReadReportsUnavailableWithoutPublishing
        DiagnosticCreationRefusesFrozenRuntimeInvocations DiagnosticCreationValidatesNestedHeader
        TimestampCreateChecksSize TimestampCreateChecksVersion
        TimestampCommandChecksSize TimestampCommandChecksVersion
        TimestampPollChecksSize TimestampPollChecksVersion
        TimestampPollOutputChecksSize TimestampPollOutputChecksVersion
        DiagnosticReadChecksSize DiagnosticReadChecksVersion
        DiagnosticReadOutputChecksSize DiagnosticReadOutputChecksVersion
        DiagnosticCreationChecksSize DiagnosticCreationChecksVersion
        TimestampCreateRejectsStaleToken TimestampCreateRejectsWrongKind
        TimestampCommandRejectsStaleToken TimestampCommandRejectsWrongKind
        TimestampPollRejectsStaleToken TimestampPollRejectsWrongKind
        DiagnosticReadRejectsStaleToken DiagnosticReadRejectsWrongKind
        TimestampPollDoesNotWaitForTheRegistryGate LegacyFencePollRoutesWithoutWaitingForTheRegistryGate
        LegacyFencePollRefusesARecycledVulkanToken TimestampPollRefusesPublishedDeviceLoss
        TimestampPollRefusesLossDiscoveredByTheBackend TimestampPollPrioritizesValidationReentry
        TimestampPollKeepsDeviceLossAheadOfAnotherPublishedFault
        DiagnosticReadPrioritizesValidationReentry DiagnosticReadRejectsUnboundedEnumeration
        DiagnosticReadRejectsInconsistentStatisticLimits DiagnosticReadAllowsAZeroByteRefusalProbe
        DiagnosticCreationValidatesModeBeforeBackendDispatch DiagnosticCreationValidatesFrameDepthBeforeBackendDispatch
        DiagnosticCreationIdentifiesAnUnavailableBackend)
        khaoz_add_doctest("gpu.Abi.${case}" 1
            --case-sensitive=true --test-suite=GpuQueryContract "--test-case=${case}")
    endforeach()
    khaoz_add_doctest(gpu.Abi.ProbeNeverBorrowsAReplacementAfterValidatingTheOldToken 1
        --case-sensitive=true --test-suite=GpuHandleBorrow
        --test-case=ProbeNeverBorrowsAReplacementAfterValidatingTheOldToken)
    set_tests_properties(gpu.Abi.ProbeNeverBorrowsAReplacementAfterValidatingTheOldToken PROPERTIES TIMEOUT 60)
    foreach(case ComputeProgramChecksSize ComputeProgramChecksVersion GraphicsProgramChecksSize GraphicsProgramChecksVersion
        ShaderPayloadChecksSize ShaderPayloadChecksVersion ShaderBindingChecksSize ShaderBindingChecksVersion
        ComputeProgramRejectsTheWrongStage ComputeProgramIdentifiesTheZeroWorkgroupAxis
        ProgramRejectsTheWrongMetalNamespace ShaderPayloadRejectsAnOverlongEntryPoint
        OnlyMslRequiresUniqueMetalArgumentIndices ComputeProgramRoutesTheTypedRequest GraphicsProgramRoutesBothTypedStages)
        khaoz_add_doctest("gpu.Abi.${case}" 1
            --case-sensitive=true --test-suite=GpuShaderContract "--test-case=${case}")
    endforeach()
    foreach(case ComputePipelineChecksSize ComputePipelineChecksVersion DispatchChecksSize
        DispatchChecksVersion ComputePipelineRoutesProgramAndLogicalLayouts ComputePipelineRejectsGraphicsProgram
        ComputePipelineRejectsForeignLayout ComputeBindRejectsGraphicsPipeline ComputeBindRoutesSetSlotAndCallerOffset
        ComputeBindsUseTheirCommandList ComputeBindsPreserveGraphicsBindings DispatchChecksEachAxisAndAllowsZero)
        khaoz_add_doctest("gpu.Abi.${case}" 1
            --case-sensitive=true --test-suite=GpuComputeContract "--test-case=${case}")
    endforeach()
    target_link_libraries(khaoz_native_tests PRIVATE khaoz_native_gpu_deps Threads::Threads)
    foreach(case DescriptorSetAndResourcesRetireWithRecording RevokedPipelineRetiresWithItsRecording
        RetiringASetLeavesQueueOperationsAvailable
        ZeroTimeoutDrainReturnsWhileDescriptorFreeIsParked DrainRetiresOnlyItsWaitedSubmissionCutoff
        TimedDrainReturnsWhileALaterSubmitHoldsTheDevice FiniteDrainCompletesSetupWhileAStateOnlyOperationHoldsTheDevice)
        khaoz_add_doctest("gpu.Abi.${case}" 1
            --case-sensitive=true --test-suite=GpuDescriptorRetirement "--test-case=${case}")
    endforeach()

    add_executable(khaoz_native_gpu_tests ../../tests/doctest_main.cpp ../../tests/test_gpu.cpp
        ../../tests/test_gpu_device_backend.cpp
        ../../tests/test_gpu_multisampling.cpp ../../tests/test_gpu_draws.cpp ../../tests/test_gpu_geometry.cpp
        ../../tests/test_gpu_legacy_routing.cpp ../../tests/test_gpu_release_observer.cpp
        ../../tests/test_gpu_compute.cpp ../../tests/test_gpu_shader_access.cpp
        ../../tests/test_gpu_mipmaps.cpp ../../tests/test_gpu_texture_parity.cpp ../../tests/test_gpu_image_layout.cpp ../../tests/test_gpu_shader_module_cache.cpp ../../tests/test_gpu_vertex_reflection.cpp
        ../../tests/test_gpu_descriptor_pools.cpp ../../tests/test_gpu_timestamps.cpp vulkan/descriptor_pools.cpp vulkan/resource_layout.cpp
        vulkan/image_layout_tracker.cpp vulkan/shader_module_cache.cpp
        vulkan/vertex_shader_inputs.cpp vulkan/spirv_vertex_specialization.cpp vulkan/shader_access_tracker.cpp)
    target_include_directories(khaoz_native_gpu_tests PRIVATE "${PROJECT_SOURCE_DIR}/src")
    target_link_libraries(khaoz_native_gpu_tests PRIVATE khaoz_native khaoz_native_doctest khaoz_native_warnings Threads::Threads khaoz_native_gpu_deps)
    set_target_properties(khaoz_native_gpu_tests PROPERTIES RUNTIME_OUTPUT_DIRECTORY "${PROJECT_BINARY_DIR}")

    set(portable_ctest "${PROJECT_BINARY_DIR}/gpu-ctest/CTestTestfile.cmake")
    if(CMAKE_SYSTEM_NAME STREQUAL "Linux")
        file(WRITE "${portable_ctest}" "")
    endif()

    set(wait_portable)
    if(CMAKE_SYSTEM_NAME STREQUAL "Linux")
        set(wait_portable PORTABLE "${portable_ctest}")
    endif()
    foreach(case TeardownReleasesMipTextureWhileResolveGateWaiterIsParked StagingUpdateRetainsItsReservationUntilCleanup)
        khaoz_add_doctest("gpu.Wait.${case}" 1 ${wait_portable}
            --case-sensitive=true --test-suite=GpuWait "--test-case=${case}")
        set_tests_properties("gpu.Wait.${case}" PROPERTIES LABELS gpu-driver)
    endforeach()

    function(add_gpu_case name group case)
        set(test_target khaoz_native_gpu_tests)
        if(ARGC GREATER 3)
            set(test_target "${ARGV3}")
        endif()
        set(portable)
        if(CMAKE_SYSTEM_NAME STREQUAL "Linux" AND NOT group STREQUAL "Abi")
            set(portable PORTABLE "${portable_ctest}")
        endif()

        khaoz_add_doctest("${name}" 1 TARGET "${test_target}" ${portable}
            --case-sensitive=true "--test-suite=Gpu${group}" "--test-case=${case}")
        if(group STREQUAL "Abi")
            set_tests_properties("${name}" PROPERTIES ENVIRONMENT
                "KHAOZ_NATIVE_VULKAN_LOADER=${PROJECT_BINARY_DIR}/uninstalled-gpu-loader.file")
        else()
            set_tests_properties("${name}" PROPERTIES LABELS gpu-driver)
        endif()
        if(group STREQUAL "Wait")
            set_tests_properties("${name}" PROPERTIES ENVIRONMENT
                "KHAOZ_NATIVE_VULKAN_LOADER=$<TARGET_FILE:khaoz_gpu_wait_fixture>")
            if(portable)
                file(APPEND "${portable_ctest}"
                    "set_tests_properties(${name} PROPERTIES ENVIRONMENT \"KHAOZ_NATIVE_VULKAN_LOADER=./libkhaoz_gpu_wait_fixture.so\")\n")
            endif()
        endif()
    endfunction()

    function(add_gpu_suite group)
        foreach(case IN LISTS ARGN)
            add_gpu_case("gpu.${group}.${case}" "${group}" "${case}")
        endforeach()
    endfunction()

    add_gpu_suite(Abi DeviceDescribeRejectsShortOutputWithoutWriting DeviceDescribeRejectsWrongOutputVersionWithoutWriting
        DescriptorSize DescriptorVersion DeviceFrameSettingsValidateTheExtendedDescriptor
        InvalidDevice LoaderUnavailable LayoutTrackerKeepsDepthStencilCoupled
        TimestampNormalizationAccountsForWidthWrapAndRejectsCumulativeOverflow
        VertexReflectionEvaluatesSignedAndBooleanDefaults
        ShaderModuleCacheUsesBytesEntryAndPrecision DescriptorLayoutCacheUsesTypeAndStageVisibility
        DescriptorPoolsBudgetTypesAndReuseReleasedSlots DescriptorPoolRetriesExhaustionAndFragmentationWithoutSpendingBudget
        DescriptorPoolPreservesBudgetAfterNonRetryableFailure DescriptorPoolKeepsFailedFreeCapacitySpent
        ShaderStorageBarriersDependOnThePreviousAccess ShaderStorageImagesOrderLaterAccessToTheSameImage
        StagingCopiesOrderShaderWritesToTheSourceRange StorageDependenciesCoverBothShaderBindPoints
        ReleaseObserverFindsAResourceFreedBeforeItsWait)
    add_gpu_case(gpu.Abi.RefusesCaseOnlyFilter Abi descriptorSize)
    set_tests_properties(gpu.Abi.RefusesCaseOnlyFilter PROPERTIES WILL_FAIL TRUE)

    if(APPLE)
        target_sources(khaoz_native_gpu_tests PRIVATE ../../tests/test_gpu_metal_buffer_queue.cpp)
        target_sources(khaoz_native_tests PRIVATE ../../tests/test_gpu_metal_completion.cpp
            ../../tests/test_gpu_metal_queue_refusal.cpp
            ../../tests/test_gpu_metal_readback.cpp
            ../../tests/test_gpu_metal_graphics.cpp ../../tests/test_gpu_metal_transfers.cpp
            ../../tests/test_gpu_metal_compute.cpp ../../tests/test_gpu_metal_uniform_writes.cpp
            ../../tests/test_gpu_metal_uniform_front.cpp ../../tests/test_gpu_metal_presents.cpp
            ../../tests/test_gpu_metal_sampler_lifetime.cpp ../../tests/test_gpu_metal_upload_blocks.cpp
            ../../tests/gpu_metal_command_witness.mm)
        target_include_directories(khaoz_native_tests SYSTEM PRIVATE "${vendor}/metal-cpp")
        foreach(case MetalHeldCopyDoesNotBlockCompletionProbesOrFenceReset
            MetalIdleReadbackSurvivesRegistryContention MetalIdleUploadFenceSurvivesRegistryContention
            MetalARecordingIsOverBeforeItsCompletionSignals
            MetalCompletedFencePollSurvivesRegistryContentionWithoutAnIdleWait
            MetalRevokedMapCleanupDoesNotBlockCompletionProbes
            MetalFiniteDrainDeclinesAnOccupiedReadbackGate
            MetalTimestampPollSurvivesAnOccupiedReadbackGate
            MetalFencedReadbackExcludesOverlappingHostWrites
            MetalFiniteDrainDeclinesAnOccupiedStateGate MetalLossLatchesTheFirstFaultAndRevokesSubmission
            MetalLossWhileRecordingLeavesNothingToCatch MetalLossEndsAMapThatWaitsForTheGpu
            MetalTeardownDrainsTheHeldCommitBeforeRevokingChildren MetalWrappedUniformReplaysDeferredWritesAfterUnmap
            MetalWrappedUniformWaitsForAnEarlierCompletionReceipt MetalMslProgramDistinguishesSourceEntryAndStage
            MetalCountersCountOnlyTheWaitsThatBlock MetalQueueRefusalNamesItsDevice
            MetalUniformWriteDuringASubmitReachesEveryFrameSegment MetalRepeatedBindsAndInstancesRecordNoExtraCommands
            MetalUniformWriteReachesAnUnsubmittedListOnABusySegment MetalDrawsUseTheStateBoundSinceThePreviousDraw
            MetalUniformWritesAheadOfTheirDrawsKeepOnePass MetalUniformWriteBehindAUseStaysBehindIt
            MetalOverlappingUniformWritesLandInTheirOrder MetalRecordedUniformWriteWinsOverDeviceWrites
            MetalDroppedListLeavesItsUniformWritesOut MetalListsRecordedTogetherKeepTheirOwnUniforms
            MetalUniformWriteBehindAVertexFetchStaysBehindIt MetalUnsubmittedUniformWriteStaysInvisible
            MetalSubmitWaitsForTheListThatReadsItsUniformSegment
            MetalRepeatedComputeBindsRecordNoExtraCommands MetalRepeatedDispatchKeepsItsBuffersProtected
            MetalRepeatedDrawRefusesABufferMappedSinceTheLastOne MetalEveryWindowARepeatedDrawReadsStaysProtected
            MetalRepeatedDrawRefusesABufferInAFencedRead
            MetalUndeclaredFragmentTextureReportsItsArgumentIdentity
            MetalReflectedArgumentsSampleMipsWithTheRecordedUniformSegment MetalWholeTextureCopyRequiresMatchingMipCounts
            MetalAttachmentClearStateRequiresAnOpenOrSealedRecording
            MetalClearOnlyPassStoresBeforeChangingTheAttachment MetalOffscreenDrawReadsBackAfterResourcesAreRevoked
            MetalFramebufferDescriptionMatchesPipelineCompatibility MetalFramebufferDescriptionRefusesInvalidInputs
            MetalDepthClearControlsAnOffscreenDraw MetalResolvesMultisampledColorAndPreservesTheSource
            MetalFramebufferBindsCloseComputeOnlyForAnOwedClear MetalComputeDispatchRequiresRecordingAndPipeline MetalComputePipelineChecksLocalSizeAndReflectedLayout
            MetalComputeGuardsRequiredSetAndDynamicWindow MetalComputeHandoffsRetainStateAndOrderBlits
            MetalComputeReadsCapturedUniformWindowsInReverseSubmitOrder MetalComputeDispatchAdmitsTheFullUnsignedGroupRange
            MetalCombinedDepthTransferRefusalIdentifiesThePrivatePlane
            MetalCombinedDepthStagingExposesFivePackedBytesPerTexel MetalStagingTextureWritesAreVisibleWithPackedPitches
            MetalStagingTextureExcludesMapsCopiesAndSubmission MetalFencedTextureMapsDeclineAnOccupiedGateAndResetTarget
            MetalTextureWriteMapDoesNotWaitForUnrelatedGpuWork MetalSetupDrainDoesNotWaitForTheStateGateDuringPublication
            MetalHeldTextureCopyProtectsOnlyItsStagingRows MetalSetupRetainsRevokedNativeTextureUntilRetirement
            MetalTimestampTailResolvesAndRejectsCompletionLoss
            MetalTimestampLossDuringClockSamplingSkipsTheCounterRead MetalTimestampTailUsesThePoolsPreparedStageDescriptor
            MetalTimestampInvalidSampleRemainsTerminal MetalTimestampSubmissionRetainsARevokedPoolThroughCompletion
            MetalPipelineCopiesItsWitnessAndBoundsDiagnosticEnumeration
            MetalRawAndBudgetedReadsNameTheSameFrozenHardwareSchema
            MetalSetupOnlyFlushRetiresThePreviousCompletedUpload
            MetalAbandonsPendingTextureSetupOnDeviceDisposal MetalPendingTextureUploadSurvivesLateResourceRelease
            MetalPresentsGoOnWhileTheSystemKeepsTheirDrawables MetalPresentsWithUnfinishedGpuWorkStayLimited
            MetalDrawableCountsOnceHoweverOftenItsReleaseIsReported MetalOneLayerArrayKeepsItsArrayType
            MetalDeviceTeardownReleasesPointAndLinearSamplers MetalUploadBlocksReturnAfterCompletionOrDiscard)
            khaoz_add_doctest("gpu.Metal.${case}" 1
                --case-sensitive=true --test-suite=GpuMetal "--test-case=${case}")
        endforeach()
        foreach(case MetalIdleReadbackSurvivesRegistryContention MetalIdleUploadFenceSurvivesRegistryContention
            MetalCompletedFencePollSurvivesRegistryContentionWithoutAnIdleWait MetalFiniteDrainDeclinesAnOccupiedStateGate)
            set_tests_properties("gpu.Metal.${case}" PROPERTIES TIMEOUT 60)
        endforeach()
        foreach(case MetalTimestampPollSurvivesAnOccupiedReadbackGate MetalTimestampTailResolvesAndRejectsCompletionLoss
            MetalTimestampLossDuringClockSamplingSkipsTheCounterRead MetalTimestampTailUsesThePoolsPreparedStageDescriptor
            MetalTimestampInvalidSampleRemainsTerminal MetalTimestampSubmissionRetainsARevokedPoolThroughCompletion)
            set_tests_properties("gpu.Metal.${case}" PROPERTIES SKIP_RETURN_CODE 77)
        endforeach()
        foreach(case DeviceDescriptionReportsMetalBackend MetalBufferBlitReadsBackInSubmitOrder MetalRecordingAndFenceRefusals
            MetalMemoryReportHasNoAllocationCount
            MetalStagingLeaseAndReadAdmission MetalDrainAndLateChildRelease MetalUniformCopiesUseCapturedSegments
            MetalQueueCapacityRefusesAnotherUnsubmittedBuffer MetalUniformUpdatesAndCopiesFollowListOrder
            MetalDeviceOpensHeadlesslyWithOnlyImplementedCapabilities MetalLegacyRoutesRefuseUnsupportedOperations
            MetalDeviceFreezesCompilerMetadataAndRefusesRuntimeCapture MetalDeviceRefusesPerDeviceValidation
            MetalDeviceRefusesAnAdapterSelectorWithoutCallingIt)
            khaoz_add_doctest("gpu.Metal.${case}" 1 TARGET khaoz_native_gpu_tests
                --case-sensitive=true --test-suite=GpuMetal "--test-case=${case}")
        endforeach()
    endif()
    add_gpu_suite(Device LegacyRoutesRefuseDestroyedAndWrongKindOwners HeadlessDevice DeviceDescriptionReportsVulkanBackend
        BufferTransfer WrongOwner StaleHandle RecordedBufferSurvivesDisposal
        TimestampBatchesResolveAfterCompletionAndKeepTheirTerminalValue PipelineMetadataReportsCaptureWasNotRequested
        GraphicsPipelineV2RequiresAWitnessAndLegacyCreationStillWorks
        FramebufferDescriptionMatchesPipelineCompatibility FramebufferDescriptionRefusesInvalidInputs
        ResolveRejectsInactiveRecordingForMatchingTextures
        ResolveRejectsSingleSampleSourceForBothStoreActions MultisampleColorAndDepthResolvePreservesTheSource
        MultisampledTextureArraysAreRefusedAtAdmission PreservingResolveSurvivesAPartialDraw
        FramebufferClearsFlushBeforeCopyAndEnd FullscreenDrawRespectsScissorAndMidpassClear
        DrawSelectsDifferentDynamicUniformWindows DrawRefusesInvalidDynamicOffsets DrawIgnoresTheBoundSetInAnEmptyLayout
        OrdinarySetBindSuppliesZeroForEveryDynamicUniform IndexedGeometryReadsBothIndexWidths GeometryDepthTestKeepsNearDrawInEitherOrder
        GeometryAdmissionChecksComponentAlignment VertexBufferBindRequiresComponentAlignment
        VertexArrayLengthUsesTheDefaultSpecializationExpression VertexArrayReportsAnUnsupportedSpecializationOperation
        VertexReflectionRejectsAnUnrepresentableLocation
        NativeIndexBindChecksAlignmentAndEndOffset NativeIndexedDrawChecksTheBoundIndexWindow NativeIndexedDrawChecksDescriptorHeader
        SelectorCanCreateAnotherDevice TextureSubresourceTransfer TextureCopyAllowsSizeCompatibleFormats SamplerCreation
        MipBlitsLeaveBaseAndFilterEveryScale
        DepthTransfersPreserveTheUploadedDepthPayload LayeredMipsBlitTheLastLayer
        CubeAttachmentUsesA2DViewOfFaceZero TextureAdmissionQueriesCombinedStorageAndSampledUsage
        ShaderProgramCreatesModulesAndRetainsDeviceOwnership GraphicsResourceSetWritesBufferImageAndSamplerDescriptors
        LayoutAdmitsWritableKindsAndRefusesDynamicStorage LayoutAdmitsComputeVisibility
        ComputeProgramRequiresTheNamedComputeEntry ComputeProgramChecksTheDeclaredLocalSizeAgainstSpirv
        ComputeDispatchRequiresPipelineAndUsesTheDeviceLimit ComputeSetRequiresAStorageViewForAStorageImage
        ComputeWritableBufferCanAlsoBindReadOnly ComputeDynamicWindowChecksTheRotatedFrameSegment)
    add_library(khaoz_gpu_wait_fixture SHARED
        ../../tests/gpu_wait_fixture.cpp ../../tests/gpu_portability_profile.cpp
        ../../tests/gpu_pipeline_executable_profile.cpp vulkan/loader.cpp)
    target_include_directories(khaoz_gpu_wait_fixture PRIVATE "${PROJECT_SOURCE_DIR}/src")
    target_link_libraries(khaoz_gpu_wait_fixture PRIVATE khaoz_native_gpu_deps khaoz_native_warnings Threads::Threads)
    set_target_properties(khaoz_gpu_wait_fixture PROPERTIES LIBRARY_OUTPUT_DIRECTORY "${PROJECT_BINARY_DIR}"
        RUNTIME_OUTPUT_DIRECTORY "${PROJECT_BINARY_DIR}")
    if(UNIX)
        target_sources(khaoz_native_tests PRIVATE ../../tests/test_gpu_activity.cpp ../../tests/test_gpu_timestamp_drain.cpp
            ../../tests/test_gpu_uniform_writes.cpp ../../tests/test_gpu_device_loss.cpp
            ../../tests/gpu_uniform_scene.cpp ../../tests/test_gpu_uniform_front.cpp)
        foreach(case DeviceUniformWriteDuringASubmitReachesEveryFrameSegment
            UniformWritesAheadOfTheirDrawsKeepOnePass UniformWriteBehindAUseStaysBehindIt
            UniformWriteBehindAUseInANewFrameSegmentStaysBehindIt
            UniformWriteStaysBehindAUseThatThousandsOfDrawsFollowed
            OverlappingUniformWritesLandInTheirOrder RecordedUniformWriteWinsOverDeviceWrites
            DroppedListLeavesItsUniformWritesOut ListsRecordedTogetherKeepTheirOwnUniforms
            DeviceUniformWritesToBusySegmentsApplyInArrivalOrder
            LossAtSubmitTakesTheListAndArmsNoFence LossAtAWaitEndsItAndLaterCallsNameThatWait
            LossAtBeginStillOpensTheList LossWhileRecordingSendsNothingMoreToTheDriver)
            add_gpu_case("gpu.Wait.${case}" Wait "${case}" khaoz_native_tests)
        endforeach()
        add_gpu_case(gpu.Wait.TimestampDrainDoesNotConsumeALaterSubmission Wait
            TimestampDrainDoesNotConsumeALaterSubmission khaoz_native_tests)
        add_gpu_case(gpu.Wait.BoundedCallsCompleteInsidePeerRelease Wait BoundedCallsCompleteInsidePeerRelease khaoz_native_tests)
        add_gpu_case(gpu.Wait.TeardownWaitsForRejectedUploadCleanup Wait TeardownWaitsForRejectedUploadCleanup khaoz_native_tests)
        target_sources(khaoz_native_gpu_tests PRIVATE ../../tests/test_gpu_validation.cpp ../../tests/test_gpu_wait_admission.cpp ../../tests/test_gpu_counters.cpp
            ../../tests/test_gpu_submission_rejection.cpp ../../tests/test_gpu_setup_retention.cpp ../../tests/test_gpu_staging_lifetime.cpp
            ../../tests/test_gpu_wait_dispatch.cpp ../../tests/test_gpu_gapped_compute.cpp)
        target_link_libraries(khaoz_native_gpu_tests PRIVATE ${CMAKE_DL_LIBS})
        add_library(khaoz_gpu_partial_fixture SHARED ../../tests/gpu_partial_fixture.c)
        set(gpu_exports "${PROJECT_SOURCE_DIR}/exports/gpu.txt")
        set_property(DIRECTORY APPEND PROPERTY CMAKE_CONFIGURE_DEPENDS "${gpu_exports}")
        file(STRINGS "${gpu_exports}" gpu_fixture_symbols)
        list(REMOVE_ITEM gpu_fixture_symbols khaoz_gpu_graphics_pipeline_create khaoz_gpu_device_create)
        # Abort if startup calls a GPU entry before verifying the whole manifest.
        set(gpu_fixture_stubs "#include \"khaoz/khaoz_core.h\"\n#include <stdlib.h>\n")
        foreach(symbol IN LISTS gpu_fixture_symbols)
            string(APPEND gpu_fixture_stubs "KHAOZ_API void KHAOZ_CALL ${symbol}(void) { abort(); }\n")
        endforeach()
        file(GENERATE OUTPUT "${CMAKE_CURRENT_BINARY_DIR}/gpu_partial_stubs.c" CONTENT "${gpu_fixture_stubs}")
        target_sources(khaoz_gpu_partial_fixture PRIVATE "${CMAKE_CURRENT_BINARY_DIR}/gpu_partial_stubs.c")
        target_include_directories(khaoz_gpu_partial_fixture PRIVATE "${PROJECT_SOURCE_DIR}/include")
        target_link_libraries(khaoz_gpu_partial_fixture PRIVATE khaoz_native_warnings)
        set_target_properties(khaoz_gpu_partial_fixture PROPERTIES LIBRARY_OUTPUT_DIRECTORY "${PROJECT_BINARY_DIR}")
        add_gpu_suite(Wait CountersCountOnlyDrainsThatWait CountersCountOnlyBusyUniformRingBoundaries
            SubmissionGatesAndTeardownFollowTheQueueDevice CachedCommandsSurviveUnrelatedInstanceDestruction
            FenceRemainsInUseWhileItsSubmissionIsHeld ExtensionSubmitIsAbsentWhereTheDeviceLacksIt
            CountersTrackOnlyDeferredDeviceUniformWritesUntilRetirement CountersCountOrdinaryReadMapsAndExcludeWritesAndFenceProbes
            GraphicsPipelinesSharePipelineLayoutBySetList GraphicsPipelineUsesCompiledStagesAndRenderingFormats
            DepthStencilClearKeepsSeparateStoreActions AttachmentInitializationClearsAllMipsAndLayers
            GraphicsPipelineUsesSupportedMultisampling ShadowMapsRequireTheWorkingDepthAttachment
            RevokedStagingTextureReleasesItsBufferOutsideDeviceLock DepthStagingUpdateKeepsFenceAndMapAdmissionAvailable
            VulkanUploadBlocksReturnAfterCompletionOrDiscard
            GraphicsPipelineRefusesAggregateDescriptorLimit GraphicsPipelineRequiresBlendSupportForEnabledColorAttachment
            FiniteDrainFlushesQueuedTextureSetup InconclusiveWait LaterSubmissionCannotOverwriteAnEarlierDrawUniform
            RepeatedBindsAndInstancesRecordNoExtraCommands RepeatedDrawsThatWriteStorageStayOrdered
            RepeatedDrawFollowsTheUniformFrameInsideOneRendering ReadsBeforeAnOrderedChangeStayOrderedBeforeAWrite
            MalformedNativeCompilerStatisticLeavesOutputUntouched
            LaterGeometryWritesPreserveAnEarlierIndexedDraw ReplacedGeometryBuffersRetireWithTheirDraw
            PipelineAdmissionChecksPortableVertexSlotsAndStrideRules
            LossRetainsAcceptedUploadUntilIdleIsEstablished DestroyDrainsWorkHeldInFlight
            PollAndReadDoNotWaitBehindAnActiveDrain PollAndReadDoNotWaitBehindSubmission ValidationSinkRunsOutsideSubmissionLock
            ValidationSinksCanCreateBuffersOnEachOthersDevices ValidationSinksCannotDestroyAnotherDeliveringDevice
            FinalValidationSinkRefusesSameDeviceFrameBoundary
            ReadbackRefusesInvalidInputsWhileSubmissionHoldsDevice OrdinaryTextureMapDeliversValidation
            OrdinaryMapReturnsWhileALaterSubmitHoldsTheDevice
            RejectedUploadRetriesReleaseEachRecording
            FiniteRetirementLeavesALaterRejectionToItsSubmitter
            FencedTextureMapWinsWhileOrdinaryMapFlushesSetup RevokedTextureMapReleasesItsStagingLeaseOutsideTheDeviceGate
            EarlierCompletionRemainsReadableWhileTheDriverAdmitsAnIndependentSubmit
            TimestampPollDefersPendingValidationDelivery TimestampTailFollowsFinalizationAndHostAvailabilityFollowsDeviceIdle
            TimestampLossPublishesWhileAnotherFaultSourceIsParked
            PreciseShaderProgramRequiresFloatControls DescriptorFreeFailureReachesDeviceDiagnostics
            GeneratedMipChainIsSampledByTheNextSubmission MipGenerationBreaksRenderingAndOrdersAdjacentBlits
            RevokedMipTextureRetiresWithItsRecording ComputeRecordingLeavesDeviceAvailable
            ComputePipelineChecksCombinedStorageImageLimits DispatchIgnoresTheBoundSetInAnEmptyLayout
            DisposedTextureSurvivesUnsubmittedSetupAndRetiresAfterCompletion
            DisposedTextureWithUnsubmittedSetupRetiresOnTeardown
            DisposedBufferSurvivesItsDeviceUpdateAndRetiresAfterCompletion)

    endif()
endif()
