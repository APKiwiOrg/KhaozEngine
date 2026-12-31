target_sources(khaoz_native_tests PRIVATE test_sdl.cpp test_platform_replay.cpp test_platform_message_box.cpp
    clipboard_replay_driver.c display_replay_driver.c message_box_replay_driver.c)
target_include_directories(khaoz_native_tests SYSTEM PRIVATE
    "${sdl_source}/src" "${sdl_build}/include-config-$<LOWER_CASE:$<CONFIG>>/build_config")
set_source_files_properties(clipboard_replay_driver.c display_replay_driver.c message_box_replay_driver.c
    TARGET_DIRECTORY khaoz_native_tests PROPERTIES
    COMPILE_DEFINITIONS "SDL_dynapi_h_;SDL_DYNAMIC_API=0;SDL_DECLSPEC=")
target_link_libraries(khaoz_native_tests PRIVATE SDL3::SDL3-static)
khaoz_add_doctest(platform.OffscreenWindow 1 --test-suite=platform --test-case=OffscreenWindow)
khaoz_add_doctest(platform.UnavailableVideoDriver 1 --test-suite=platform --test-case=UnavailableVideoDriver)

if("gpu" IN_LIST KHAOZ_NATIVE_DOMAINS)
    target_compile_definitions(khaoz_native_tests PRIVATE KHAOZ_PLATFORM_WINDOW_LEASE)
    target_sources(khaoz_native_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_gpu_vulkan_platform_window.cpp")
    set(lease_cases WindowAbiLeaseRefusesDestroy WindowAbiLeaseSnapshotFollowsControls
        WindowAbiLeaseSnapshotCoalescesEvents WindowAbiLeaseSnapshotNeedsShownPixels)
    set(lease_contract_cases PlatformWindowReportsItsSystem PlatformWindowRefusesAnUnleasableRequest
        PlatformHostsResolvedTogetherShareOneLease PlatformWindowsLeaseIndependently
        PlatformWindowReturnsTheLeaseOfAnUnfinishedOpen PlatformWindowStaysLeasedThroughDefinitiveClose)
    if(APPLE)
        list(APPEND lease_cases CocoaPlatformWindowServesDevicesOpenedBeforeItsFirstPump
             CocoaPlatformWindowServesDevicesOpenedAfterAPump)
    endif()
    foreach(case IN LISTS lease_cases)
        khaoz_add_doctest(platform.${case} 1 --test-suite=platform --test-case=${case})
    endforeach()
    foreach(case IN LISTS lease_contract_cases)
        khaoz_add_doctest(platform.${case} 1 --test-suite=GpuWindowedContract --test-case=${case})
    endforeach()
    foreach(case IN ITEMS PlatformWindowResizeTakesOneGeneration PlatformWindowRestorePresentsAtTheLiveExtent
                          PlatformWindowIdleKeepsItsGeneration)
        khaoz_add_doctest(gpu.Abi.${case} 1 --test-suite=GpuVulkanPlatformWindow --test-case=${case})
    endforeach()
    # A lease request that waits on the runtime lock from inside a platform call would never return.
    set_tests_properties(platform.PlatformWindowRefusesAnUnleasableRequest PROPERTIES TIMEOUT 60)
endif()

foreach(case IN ITEMS WindowAbiLifecycle WindowAbiOffscreenHandles WindowAbiOrderedRetainedBatch WindowAbiFocusRepeatCapture
                      WindowAbiTouchIsTheLeftButton WindowAbiDisplaySleepsOutsideFullscreen
                      WindowAbiOverflowResynchronizes WindowAbiControllerReconnect WindowAbiClipboardCapacity
                      WindowAbiClipboardReadFailure WindowAbiMaximizedFlag FullscreenSettlementEvidence VideoDriverOrder
                      MessageBoxAbiWithoutDesktop MessageBoxAbiCarriesItsText)
    khaoz_add_doctest(platform.${case} 1 --test-suite=platform --test-case=${case})
endforeach()

if(APPLE)
    target_sources(khaoz_native_tests PRIVATE test_platform_cocoa.mm)
    khaoz_add_doctest(platform.CocoaGestureNormalization 1 --test-suite=platform --test-case=CocoaGestureNormalization)
    enable_language(OBJC)
    add_executable(khaoz_native_cocoa_deferred_warp test_cocoa_deferred_warp.m)
    target_compile_options(khaoz_native_cocoa_deferred_warp PRIVATE -fobjc-arc)
    target_link_libraries(khaoz_native_cocoa_deferred_warp PRIVATE SDL3::SDL3-static khaoz_native_warnings)
    set_property(TARGET khaoz_native_cocoa_deferred_warp PROPERTY LINKER_LANGUAGE CXX)
    if("$ENV{KE_NATIVE_COCOA_WARP_TESTS}" STREQUAL "1")
        add_test(NAME platform.CocoaDeferredWarp COMMAND khaoz_native_cocoa_deferred_warp)
        khaoz_lock_mac_display(platform.CocoaDeferredWarp)
    endif()
elseif(WIN32)
    target_sources(khaoz_native_tests PRIVATE test_platform_win32.cpp)
endif()

add_executable(khaoz_native_sdl_dependency_probe sdl_dependency_probe.c)
target_link_libraries(khaoz_native_sdl_dependency_probe PRIVATE SDL3::SDL3-static khaoz_native_warnings)

# Replay the shipping objects with one SDL instance shared by the ABI and fixture entry points.
set_source_files_properties(fullscreen_replay_driver.c message_box_replay_driver.c restore_replay_driver.c PROPERTIES
    COMPILE_DEFINITIONS "SDL_dynapi_h_;SDL_DYNAMIC_API=0;SDL_DECLSPEC=")
foreach(fixture IN ITEMS khaoz_native_platform_fixture khaoz_native_platform_partial_fixture)
    add_library(${fixture} SHARED managed_platform_fixture.cpp fullscreen_replay_driver.c message_box_replay_driver.c
        restore_replay_driver.c)
    target_link_libraries(${fixture} PRIVATE khaoz_native_objects SDL3::SDL3-static khaoz_native_warnings)
    target_include_directories(${fixture} PRIVATE "${PROJECT_SOURCE_DIR}/src")
    target_include_directories(${fixture} SYSTEM PRIVATE
        "${sdl_source}/src" "${sdl_build}/include-config-$<LOWER_CASE:$<CONFIG>>/build_config")
    target_compile_definitions(${fixture} PRIVATE KHAOZ_NATIVE_FIXTURE_BUILD)
    set_target_properties(${fixture} PROPERTIES
        LIBRARY_OUTPUT_DIRECTORY "${PROJECT_BINARY_DIR}"
        RUNTIME_OUTPUT_DIRECTORY "${PROJECT_BINARY_DIR}")
endforeach()

# The partial fixture can create and destroy a window but does not export the metrics read.
set(withheld_export khaoz_platform_window_metrics)
if(APPLE)
    target_link_options(khaoz_native_platform_partial_fixture PRIVATE "LINKER:-unexported_symbol,_${withheld_export}")
elseif(WIN32)
    file(STRINGS "${PROJECT_SOURCE_DIR}/exports/core.txt" partial_exports)
    file(STRINGS "${PROJECT_SOURCE_DIR}/exports/platform.txt" platform_exports)
    list(APPEND partial_exports ${platform_exports})
    list(REMOVE_ITEM partial_exports ${withheld_export})
    list(JOIN partial_exports "\n    " partial_exports)
    set(partial_export_map "${CMAKE_CURRENT_BINARY_DIR}/khaoz_native_platform_partial.def")
    file(GENERATE OUTPUT "${partial_export_map}" CONTENT "EXPORTS\n    ${partial_exports}\n")
    target_sources(khaoz_native_platform_partial_fixture PRIVATE "${partial_export_map}")
else()
    set(partial_export_map "${CMAKE_CURRENT_BINARY_DIR}/khaoz_native_platform_partial.map")
    file(GENERATE OUTPUT "${partial_export_map}" CONTENT "{\n  local: ${withheld_export};\n};\n")
    target_link_options(khaoz_native_platform_partial_fixture PRIVATE "LINKER:--version-script,${partial_export_map}")
endif()
