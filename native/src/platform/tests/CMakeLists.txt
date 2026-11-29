target_sources(khaoz_native_tests PRIVATE test_sdl.cpp)
target_link_libraries(khaoz_native_tests PRIVATE SDL3::SDL3-static)
add_test(NAME platform.OffscreenWindow COMMAND khaoz_native_tests --test-suite=platform --test-case=OffscreenWindow)
add_test(NAME platform.UnavailableVideoDriver COMMAND khaoz_native_tests --test-suite=platform --test-case=UnavailableVideoDriver)

add_executable(khaoz_native_sdl_dependency_probe sdl_dependency_probe.c)
target_link_libraries(khaoz_native_sdl_dependency_probe PRIVATE SDL3::SDL3-static khaoz_native_warnings)
