set(dynamics_fp_boundaries
    "${CMAKE_CURRENT_SOURCE_DIR}/rigid_bodies.cpp"
    "${CMAKE_CURRENT_SOURCE_DIR}/constraints.cpp"
    "${CMAKE_CURRENT_SOURCE_DIR}/rebase.cpp"
)

target_sources(khaoz_native_physics_objects PRIVATE
    "${PROJECT_SOURCE_DIR}/src/abi/dynamics_abi.cpp"
    ${dynamics_fp_boundaries}
)

if(MSVC)
    set(dynamics_fp_options "/FI${PROJECT_SOURCE_DIR}/src/physics/world/fp_environment.hpp")
else()
    set(dynamics_fp_options -frounding-math)
endif()

set_property(SOURCE ${dynamics_fp_boundaries} TARGET_DIRECTORY khaoz_native_physics_objects
    APPEND PROPERTY COMPILE_OPTIONS ${dynamics_fp_options})

if(BUILD_TESTING)
    set(dynamics_tests "${PROJECT_SOURCE_DIR}/tests/test_physics_dynamics.cpp")
    # The scalar allocator replacements belong to the dynamics test process.
    add_executable(khaoz_native_physics_dynamics_tests
        "${PROJECT_SOURCE_DIR}/tests/doctest_main.cpp" "${dynamics_tests}")
    target_include_directories(khaoz_native_physics_dynamics_tests PRIVATE
        "${PROJECT_SOURCE_DIR}/include" "${PROJECT_SOURCE_DIR}/src")
    target_link_libraries(khaoz_native_physics_dynamics_tests PRIVATE
        khaoz_native_objects Jolt khaoz_native_doctest khaoz_native_warnings Threads::Threads)
    target_compile_options(khaoz_native_physics_dynamics_tests PRIVATE ${physics_precise_options})
    target_sources(khaoz_native_abi_layout_fixture PRIVATE "${PROJECT_SOURCE_DIR}/tests/dynamics_layout_fixture.c")
    khaoz_add_doctest(physics.Dynamics 4 TARGET khaoz_native_physics_dynamics_tests
        --case-sensitive=true --test-suite=physics_dynamics)
endif()
