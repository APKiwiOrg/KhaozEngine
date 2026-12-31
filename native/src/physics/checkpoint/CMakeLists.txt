if(NOT CMAKE_GENERATOR MATCHES "^Ninja( Multi-Config)?$")
    message(FATAL_ERROR "The checkpoint identity needs Ninja's compile_commands.json")
endif()
find_package(Python3 3.12 REQUIRED COMPONENTS Interpreter)
set_target_properties(khaoz_native_core_objects khaoz_native_physics_objects Jolt
    PROPERTIES EXPORT_COMPILE_COMMANDS ON)

set(checkpoint_settings "")
foreach(setting IN ITEMS CMAKE_CXX_COMPILER_ID CMAKE_CXX_COMPILER_VERSION
        CMAKE_CXX_COMPILER_TARGET CMAKE_CXX_COMPILER_ARCHITECTURE_ID CMAKE_CXX_COMPILER_ARG1
        CMAKE_SYSTEM_NAME CMAKE_SYSTEM_PROCESSOR CMAKE_SYSROOT CMAKE_OSX_ARCHITECTURES
        CMAKE_OSX_DEPLOYMENT_TARGET CMAKE_OSX_SYSROOT)
    string(APPEND checkpoint_settings "${setting}=${${setting}}\n")
endforeach()

if(CMAKE_CONFIGURATION_TYPES)
    set(checkpoint_configurations ${CMAKE_CONFIGURATION_TYPES})
    set(checkpoint_multi_config ON)
else()
    set(checkpoint_configurations "${CMAKE_BUILD_TYPE}")
    set(checkpoint_multi_config OFF)
endif()
set(checkpoint_scripts "${CMAKE_CURRENT_SOURCE_DIR}/../../../scripts")
set(checkpoint_headers "")
foreach(configuration IN ITEMS ${checkpoint_configurations} "")
    if(configuration STREQUAL "" AND checkpoint_configurations)
        continue()
    endif()
    cmake_path(APPEND CMAKE_CURRENT_BINARY_DIR "${configuration}" OUTPUT_VARIABLE folder)
    # Refresh every configure so Ninja cannot reuse a hash after a file is replaced with an older one.
    file(WRITE "${folder}/checkpoint_settings.txt" "${checkpoint_settings}")
    # A linker option can choose another function or change the arithmetic of the whole library.
    string(TOUPPER "${configuration}" suffix)
    file(GENERATE OUTPUT "${folder}/checkpoint_link.txt"
        CONTENT "${CMAKE_SHARED_LINKER_FLAGS} ${CMAKE_SHARED_LINKER_FLAGS_${suffix}}
$<$<TARGET_EXISTS:khaoz_native>:$<JOIN:$<TARGET_PROPERTY:khaoz_native,LINK_OPTIONS>,\n>>\n"
        CONDITION "$<CONFIG:${configuration}>")
    add_custom_command(OUTPUT "${folder}/checkpoint_build.hpp"
        COMMAND "${CMAKE_COMMAND}" "-DROOT=${PROJECT_SOURCE_DIR}" "-DBUILD=${PROJECT_BINARY_DIR}"
            "-DCOMPILER=${CMAKE_CXX_COMPILER}" "-DFOLDER=${folder}" "-DCONFIGURATION=${configuration}"
            "-DMULTI_CONFIG=${checkpoint_multi_config}" "-DPYTHON=${Python3_EXECUTABLE}"
            -P "${CMAKE_CURRENT_SOURCE_DIR}/write_identity.cmake"
        DEPENDS "${CMAKE_CURRENT_SOURCE_DIR}/write_identity.cmake" "${CMAKE_CXX_COMPILER}"
            "${PROJECT_BINARY_DIR}/compile_commands.json" "${folder}/checkpoint_settings.txt"
            "${folder}/checkpoint_link.txt" "${Python3_EXECUTABLE}"
            "${checkpoint_scripts}/write_checkpoint_identity.py" "${checkpoint_scripts}/checkpoint_commands.py"
            "${checkpoint_scripts}/checkpoint_includes.py" "${checkpoint_scripts}/compile_commands.py"
        DEPFILE "${folder}/checkpoint_build.d"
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
# Another source that found the identity would compile again after each change of it.
set_property(SOURCE "${CMAKE_CURRENT_SOURCE_DIR}/checkpoint.cpp" TARGET_DIRECTORY khaoz_native_physics_objects
    PROPERTY INCLUDE_DIRECTORIES "${CMAKE_CURRENT_BINARY_DIR}/$<CONFIG>")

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
