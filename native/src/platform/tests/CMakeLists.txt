target_sources(khaoz_native_tests PRIVATE test_sdl.cpp test_platform_replay.cpp)
target_link_libraries(khaoz_native_tests PRIVATE SDL3::SDL3-static)
khaoz_add_doctest(platform.OffscreenWindow 1 --test-suite=platform --test-case=OffscreenWindow)
khaoz_add_doctest(platform.UnavailableVideoDriver 1 --test-suite=platform --test-case=UnavailableVideoDriver)

foreach(case IN ITEMS WindowAbiLifecycle WindowAbiOrderedRetainedBatch WindowAbiFocusRepeatCapture
                      WindowAbiOverflowResynchronizes WindowAbiControllerReconnect)
    khaoz_add_doctest(platform.${case} 1 --test-suite=platform --test-case=${case})
endforeach()

add_executable(khaoz_native_sdl_dependency_probe sdl_dependency_probe.c)
target_link_libraries(khaoz_native_sdl_dependency_probe PRIVATE SDL3::SDL3-static khaoz_native_warnings)
