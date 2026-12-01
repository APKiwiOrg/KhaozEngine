set(world_fp_boundaries world.cpp ordered_batch.cpp tick_publication.cpp worker_pool.cpp)
target_sources(khaoz_native_physics_objects PRIVATE
    "${PROJECT_SOURCE_DIR}/src/abi/world_abi.cpp"
    ${world_fp_boundaries})

if(MSVC)
    set(world_fp_options "/FI${CMAKE_CURRENT_SOURCE_DIR}/fp_environment.hpp")
else()
    set(world_fp_options -frounding-math)
endif()

set_property(SOURCE ${world_fp_boundaries} TARGET_DIRECTORY khaoz_native_physics_objects
    APPEND PROPERTY COMPILE_OPTIONS ${world_fp_options})

if(BUILD_TESTING)
    set(world_tests "${PROJECT_SOURCE_DIR}/tests/test_physics_world.cpp")
    target_sources(khaoz_native_tests PRIVATE "${world_tests}")
    target_link_libraries(khaoz_native_tests PRIVATE Jolt Threads::Threads)
    target_sources(khaoz_native_abi_layout_fixture PRIVATE "${PROJECT_SOURCE_DIR}/tests/world_layout_fixture.c")
    add_library(khaoz_native_world_partial_fixture SHARED "${PROJECT_SOURCE_DIR}/tests/world_partial_fixture.c")
    target_include_directories(khaoz_native_world_partial_fixture PRIVATE "${PROJECT_SOURCE_DIR}/include")
    target_compile_definitions(khaoz_native_world_partial_fixture PRIVATE KHAOZ_NATIVE_FIXTURE_BUILD)
    target_link_libraries(khaoz_native_world_partial_fixture PRIVATE khaoz_native_warnings)
    set_target_properties(khaoz_native_world_partial_fixture PROPERTIES
        LIBRARY_OUTPUT_DIRECTORY "${PROJECT_BINARY_DIR}" RUNTIME_OUTPUT_DIRECTORY "${PROJECT_BINARY_DIR}")
    set_property(SOURCE "${world_tests}" TARGET_DIRECTORY khaoz_native_tests
        APPEND PROPERTY COMPILE_OPTIONS ${physics_precise_options} ${world_fp_options})
    khaoz_add_doctest(physics.World 10 --case-sensitive=true --test-suite=physics_world)
endif()
