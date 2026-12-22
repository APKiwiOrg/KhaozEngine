target_sources(khaoz_native_tests PRIVATE test_sdl.cpp test_platform_replay.cpp clipboard_replay_driver.c)
target_include_directories(khaoz_native_tests SYSTEM PRIVATE
    "${sdl_source}/src" "${sdl_build}/include-config-$<LOWER_CASE:$<CONFIG>>/build_config")
set_source_files_properties(clipboard_replay_driver.c TARGET_DIRECTORY khaoz_native_tests PROPERTIES
    COMPILE_DEFINITIONS "SDL_dynapi_h_;SDL_DYNAMIC_API=0;SDL_DECLSPEC=")
target_link_libraries(khaoz_native_tests PRIVATE SDL3::SDL3-static)
khaoz_add_doctest(platform.OffscreenWindow 1 --test-suite=platform --test-case=OffscreenWindow)
khaoz_add_doctest(platform.UnavailableVideoDriver 1 --test-suite=platform --test-case=UnavailableVideoDriver)

if("gpu" IN_LIST KHAOZ_NATIVE_DOMAINS)
    target_compile_definitions(khaoz_native_tests PRIVATE KHAOZ_PLATFORM_WINDOW_LEASE)
    target_sources(khaoz_native_tests PRIVATE display_replay_driver.c
        "${PROJECT_SOURCE_DIR}/tests/test_gpu_vulkan_platform_window.cpp")
    set_source_files_properties(display_replay_driver.c TARGET_DIRECTORY khaoz_native_tests PROPERTIES
        COMPILE_DEFINITIONS "SDL_dynapi_h_;SDL_DYNAMIC_API=0;SDL_DECLSPEC=")
    set(lease_cases WindowAbiLeaseRefusesDestroy WindowAbiLeaseSnapshotFollowsControls
        WindowAbiLeaseSnapshotCoalescesEvents WindowAbiLeaseSnapshotNeedsShownPixels)
    set(lease_contract_cases PlatformWindowReportsItsSystem PlatformWindowRefusesAnUnleasableRequest
        PlatformHostsResolvedTogetherShareOneLease PlatformWindowsLeaseIndependently
        PlatformWindowReturnsTheLeaseOfAnUnfinishedOpen PlatformWindowStaysLeasedThroughDefinitiveClose)
    if(APPLE)
        list(APPEND lease_cases CocoaPlatformWindowServesDevicesOpenedBeforeItsFirstPump
             CocoaPlatformWindowRefusesAFirstDeviceAfterItsFirstPump)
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
                      WindowAbiOverflowResynchronizes WindowAbiControllerReconnect WindowAbiClipboardCapacity
                      WindowAbiClipboardReadFailure FullscreenSettlementEvidence)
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
    endif()
elseif(WIN32)
    target_sources(khaoz_native_tests PRIVATE test_platform_win32.cpp)
endif()

add_executable(khaoz_native_sdl_dependency_probe sdl_dependency_probe.c)
target_link_libraries(khaoz_native_sdl_dependency_probe PRIVATE SDL3::SDL3-static khaoz_native_warnings)

# Replay the shipping objects with one SDL instance shared by the ABI and fixture entry points.
add_library(khaoz_native_platform_fixture SHARED managed_platform_fixture.cpp fullscreen_replay_driver.c)
target_link_libraries(khaoz_native_platform_fixture PRIVATE khaoz_native_objects SDL3::SDL3-static khaoz_native_warnings)
target_include_directories(khaoz_native_platform_fixture PRIVATE "${PROJECT_SOURCE_DIR}/src")
target_include_directories(khaoz_native_platform_fixture SYSTEM PRIVATE
    "${sdl_source}/src" "${sdl_build}/include-config-$<LOWER_CASE:$<CONFIG>>/build_config")
set_source_files_properties(fullscreen_replay_driver.c PROPERTIES
    COMPILE_DEFINITIONS "SDL_dynapi_h_;SDL_DYNAMIC_API=0;SDL_DECLSPEC=")
target_compile_definitions(khaoz_native_platform_fixture PRIVATE KHAOZ_NATIVE_FIXTURE_BUILD)
set_target_properties(khaoz_native_platform_fixture PROPERTIES
    LIBRARY_OUTPUT_DIRECTORY "${PROJECT_BINARY_DIR}"
    RUNTIME_OUTPUT_DIRECTORY "${PROJECT_BINARY_DIR}")
