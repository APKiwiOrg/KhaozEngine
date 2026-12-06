file(GLOB_RECURSE checkpoint_inputs CONFIGURE_DEPENDS
     "${PROJECT_SOURCE_DIR}/include/*.h"
     "${PROJECT_SOURCE_DIR}/src/*.hpp"
     "${PROJECT_SOURCE_DIR}/src/*.cpp"
     "${PROJECT_SOURCE_DIR}/third_party/jolt/Jolt/*.h"
     "${PROJECT_SOURCE_DIR}/third_party/jolt/Jolt/*.inl"
     "${PROJECT_SOURCE_DIR}/third_party/jolt/Jolt/*.cpp")
set_property(DIRECTORY APPEND PROPERTY CMAKE_CONFIGURE_DEPENDS ${checkpoint_inputs})
string(RANDOM LENGTH 32 ALPHABET "0123456789abcdef" checkpoint_build)
file(GENERATE OUTPUT "${CMAKE_CURRENT_BINARY_DIR}/$<CONFIG>/checkpoint_build.hpp"
     CONTENT "#define KHAOZ_CHECKPOINT_BUILD \"${checkpoint_build}:$<CONFIG>\"\n")

set(checkpoint_fp_boundaries
    "${CMAKE_CURRENT_SOURCE_DIR}/checkpoint.cpp"
    "${CMAKE_CURRENT_SOURCE_DIR}/checkpoint_topology.cpp"
    "${CMAKE_CURRENT_SOURCE_DIR}/trace_settings.cpp")

target_sources(khaoz_native_physics_objects PRIVATE
    "${PROJECT_SOURCE_DIR}/src/abi/checkpoint_abi.cpp"
    "${CMAKE_CURRENT_SOURCE_DIR}/contact_solve_trace.cpp"
    "${CMAKE_CURRENT_SOURCE_DIR}/trace_retained.cpp"
    ${checkpoint_fp_boundaries})
target_include_directories(khaoz_native_physics_objects PRIVATE "${CMAKE_CURRENT_BINARY_DIR}/$<CONFIG>")

if(MSVC)
    set(checkpoint_fp_options "/FI${PROJECT_SOURCE_DIR}/src/physics/world/fp_environment.hpp")
else()
    set(checkpoint_fp_options -frounding-math)
endif()
set_property(SOURCE ${checkpoint_fp_boundaries} TARGET_DIRECTORY khaoz_native_physics_objects
    APPEND PROPERTY COMPILE_OPTIONS ${checkpoint_fp_options})

if(BUILD_TESTING)
    add_executable(khaoz_native_physics_checkpoint_tests
        "${PROJECT_SOURCE_DIR}/tests/doctest_main.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_physics_checkpoint.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_checkpoint_solver_trace.cpp")
    target_include_directories(khaoz_native_physics_checkpoint_tests PRIVATE
        "${PROJECT_SOURCE_DIR}/include" "${PROJECT_SOURCE_DIR}/src")
    target_link_libraries(khaoz_native_physics_checkpoint_tests PRIVATE
        khaoz_native_objects Jolt khaoz_native_doctest khaoz_native_warnings Threads::Threads)
    target_compile_options(khaoz_native_physics_checkpoint_tests PRIVATE ${physics_precise_options})
    target_sources(khaoz_native_abi_layout_fixture PRIVATE "${PROJECT_SOURCE_DIR}/tests/checkpoint_layout_fixture.c")
    khaoz_add_doctest(physics.Checkpoint 13 TARGET khaoz_native_physics_checkpoint_tests
        --case-sensitive=true --test-suite=physics_checkpoint)
endif()
