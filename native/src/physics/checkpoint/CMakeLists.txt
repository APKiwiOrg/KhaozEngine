file(GLOB_RECURSE checkpoint_inputs RELATIVE "${PROJECT_SOURCE_DIR}" CONFIGURE_DEPENDS
     "${PROJECT_SOURCE_DIR}/include/*.h"
     "${PROJECT_SOURCE_DIR}/src/*.hpp"
     "${PROJECT_SOURCE_DIR}/src/*.cpp"
     "${PROJECT_SOURCE_DIR}/third_party/jolt/Jolt/*.h"
     "${PROJECT_SOURCE_DIR}/third_party/jolt/Jolt/*.inl"
     "${PROJECT_SOURCE_DIR}/third_party/jolt/Jolt/*.cpp"
     "${PROJECT_SOURCE_DIR}/cmake/*.cmake"
     "${PROJECT_SOURCE_DIR}/src/CMakeLists.txt"
     "${PROJECT_SOURCE_DIR}/src/*.cmake"
     "${PROJECT_SOURCE_DIR}/third_party/jolt/CMakeLists.txt"
     "${PROJECT_SOURCE_DIR}/third_party/jolt/*.cmake")
list(APPEND checkpoint_inputs CMakeLists.txt)
list(SORT checkpoint_inputs)

# An edit reads one piece again and not every file, because opening a file can take 10 ms on a busy Mac.
set(checkpoint_piece_size 50)
list(LENGTH checkpoint_inputs input_count)
math(EXPR last_piece "(${input_count} - 1) / ${checkpoint_piece_size}")
set(checkpoint_hashes "")
foreach(piece RANGE ${last_piece})
    math(EXPR first "${piece} * ${checkpoint_piece_size}")
    list(SUBLIST checkpoint_inputs ${first} ${checkpoint_piece_size} inputs)
    list(JOIN inputs "\n" names)
    set(files "${CMAKE_CURRENT_BINARY_DIR}/identity/${piece}.files")
    set(hashes "${CMAKE_CURRENT_BINARY_DIR}/identity/${piece}.hashes")
    file(CONFIGURE OUTPUT "${files}" CONTENT "${names}\n" @ONLY)
    list(TRANSFORM inputs PREPEND "${PROJECT_SOURCE_DIR}/")
    add_custom_command(OUTPUT "${hashes}"
        COMMAND "${CMAKE_COMMAND}" "-DROOT=${PROJECT_SOURCE_DIR}" -DPIECE=${piece}
            -P "${CMAKE_CURRENT_SOURCE_DIR}/hash_inputs.cmake"
        DEPENDS "${CMAKE_CURRENT_SOURCE_DIR}/hash_inputs.cmake" "${files}" ${inputs}
        VERBATIM)
    list(APPEND checkpoint_hashes "${hashes}")
endforeach()

set(checkpoint_settings "")
foreach(setting IN ITEMS CMAKE_CXX_COMPILER_ID CMAKE_CXX_COMPILER_VERSION
        CMAKE_CXX_COMPILER_TARGET CMAKE_CXX_COMPILER_ARCHITECTURE_ID CMAKE_CXX_COMPILER_ARG1
        CMAKE_SYSTEM_NAME CMAKE_SYSTEM_PROCESSOR CMAKE_SYSROOT CMAKE_CXX_FLAGS CMAKE_OSX_ARCHITECTURES
        CMAKE_OSX_DEPLOYMENT_TARGET CMAKE_OSX_SYSROOT)
    string(SHA256 value "${${setting}}")
    string(APPEND checkpoint_settings "${value}")
endforeach()
if(TARGET Jolt)
    foreach(property IN ITEMS COMPILE_DEFINITIONS COMPILE_OPTIONS INTERFACE_COMPILE_DEFINITIONS INTERFACE_COMPILE_OPTIONS)
        get_target_property(options Jolt "${property}")
        string(SHA256 value "${options}")
        string(APPEND checkpoint_settings "${value}")
    endforeach()
endif()

if(CMAKE_CONFIGURATION_TYPES)
    set(checkpoint_configurations ${CMAKE_CONFIGURATION_TYPES})
else()
    set(checkpoint_configurations "${CMAKE_BUILD_TYPE}")
endif()
set(checkpoint_headers "")
foreach(configuration IN ITEMS ${checkpoint_configurations} "")
    if(configuration STREQUAL "" AND checkpoint_configurations)
        continue()
    endif()
    string(TOUPPER "${configuration}" flag_suffix)
    string(SHA256 configuration_inputs "${configuration}:${CMAKE_CXX_FLAGS_${flag_suffix}}")
    cmake_path(APPEND CMAKE_CURRENT_BINARY_DIR "${configuration}" OUTPUT_VARIABLE folder)
    set(settings "${folder}/checkpoint_settings.txt")
    file(CONFIGURE OUTPUT "${settings}" CONTENT "${checkpoint_settings}${configuration_inputs}" @ONLY)
    add_custom_command(OUTPUT "${folder}/checkpoint_build.hpp"
        COMMAND "${CMAKE_COMMAND}" -DLAST_PIECE=${last_piece} "-DCOMPILER=${CMAKE_CXX_COMPILER}" "-DFOLDER=${folder}"
            -P "${CMAKE_CURRENT_SOURCE_DIR}/write_identity.cmake"
        DEPENDS "${CMAKE_CURRENT_SOURCE_DIR}/write_identity.cmake" "${settings}" "${CMAKE_CXX_COMPILER}"
            ${checkpoint_hashes}
        VERBATIM)
    list(APPEND checkpoint_headers "${folder}/checkpoint_build.hpp")
endforeach()
add_custom_target(khaoz_checkpoint_identity DEPENDS ${checkpoint_headers})
add_dependencies(khaoz_native_physics_objects khaoz_checkpoint_identity)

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
    set(checkpoint_fp_options "/FI${PROJECT_SOURCE_DIR}/src/common/fp_environment.hpp")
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
    khaoz_add_doctest(physics.Checkpoint 14 TARGET khaoz_native_physics_checkpoint_tests
        --case-sensitive=true --test-suite=physics_checkpoint)
endif()
