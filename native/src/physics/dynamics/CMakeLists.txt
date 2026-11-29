set(dynamics_fp_boundaries
    "${CMAKE_CURRENT_SOURCE_DIR}/rigid_bodies.cpp"
    "${CMAKE_CURRENT_SOURCE_DIR}/constraints.cpp"
    "${CMAKE_CURRENT_SOURCE_DIR}/rebase.cpp"
)

target_sources(khaoz_native_objects PRIVATE
    "${PROJECT_SOURCE_DIR}/src/abi/dynamics_abi.cpp"
    ${dynamics_fp_boundaries}
)

if(MSVC)
    set(dynamics_fp_options "/FI${PROJECT_SOURCE_DIR}/src/physics/world/fp_environment.hpp")
else()
    set(dynamics_fp_options -frounding-math)
endif()

set_property(SOURCE ${dynamics_fp_boundaries} TARGET_DIRECTORY khaoz_native_objects
    APPEND PROPERTY COMPILE_OPTIONS ${dynamics_fp_options})

if(BUILD_TESTING)
    target_sources(khaoz_native_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_physics_dynamics.cpp")
    add_test(NAME physics_dynamics COMMAND khaoz_native_tests --test-suite=physics_dynamics)
endif()
