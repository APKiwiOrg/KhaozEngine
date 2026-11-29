set(world_fp_boundaries
    "${CMAKE_CURRENT_SOURCE_DIR}/cost_probe.cpp"
    "${CMAKE_CURRENT_SOURCE_DIR}/world.cpp"
    "${CMAKE_CURRENT_SOURCE_DIR}/ordered_batch.cpp"
    "${CMAKE_CURRENT_SOURCE_DIR}/tick_publication.cpp"
    "${CMAKE_CURRENT_SOURCE_DIR}/worker_pool.cpp"
)

target_sources(khaoz_native_objects PRIVATE
    "${PROJECT_SOURCE_DIR}/src/abi/world_abi.cpp"
    "${CMAKE_CURRENT_SOURCE_DIR}/vendor_cloth_profile.cpp"
    ${world_fp_boundaries}
)

if(MSVC)
    set(world_fp_options "/FI${CMAKE_CURRENT_SOURCE_DIR}/fp_environment.hpp")
else()
    set(world_fp_options -frounding-math)
endif()

set_property(SOURCE ${world_fp_boundaries} TARGET_DIRECTORY khaoz_native_objects
    APPEND PROPERTY COMPILE_OPTIONS ${world_fp_options})

if(BUILD_TESTING)
    set(world_tests "${PROJECT_SOURCE_DIR}/tests/test_physics_world.cpp")
    target_sources(khaoz_native_tests PRIVATE "${world_tests}")
    target_link_libraries(khaoz_native_tests PRIVATE Jolt)
    set_property(SOURCE "${world_tests}" TARGET_DIRECTORY khaoz_native_tests
        APPEND PROPERTY COMPILE_OPTIONS ${world_fp_options})
    add_test(NAME physics_world COMMAND khaoz_native_tests --test-suite=physics_world)
endif()
