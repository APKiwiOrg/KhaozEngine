# The identity covers what the objects of these targets read, and nothing else. write_identity.cmake follows the names in
# the files listed here. This runs at the end of the configure, when no directory can change the targets any more.
function(khaoz_list_checkpoint_inputs)
    set(files "")
    set(options "")
    foreach(target IN ITEMS khaoz_native_core_objects khaoz_native_physics_objects Jolt)
        foreach(property IN ITEMS COMPILE_DEFINITIONS COMPILE_OPTIONS INTERFACE_COMPILE_DEFINITIONS INTERFACE_COMPILE_OPTIONS)
            get_property(value TARGET ${target} PROPERTY ${property})
            list(APPEND options "${target} ${property} ${value}")
        endforeach()
        get_target_property(directory ${target} SOURCE_DIR)
        get_target_property(sources ${target} SOURCES)
        foreach(source IN LISTS sources)
            if(source MATCHES "[$]<")
                message(FATAL_ERROR "The checkpoint identity needs the name of each source of ${target}, not ${source}")
            endif()
            cmake_path(ABSOLUTE_PATH source BASE_DIRECTORY "${directory}" NORMALIZE)
            cmake_path(IS_PREFIX PROJECT_SOURCE_DIR "${source}" is_native)
            if(NOT is_native)
                continue()
            endif()
            list(APPEND files "${source}")
            foreach(property IN ITEMS COMPILE_DEFINITIONS COMPILE_FLAGS COMPILE_OPTIONS)
                get_property(value SOURCE "${source}" TARGET_DIRECTORY ${target} PROPERTY ${property})
                if(value)
                    list(APPEND options "${source} ${property} ${value}")
                endif()
            endforeach()
        endforeach()
    endforeach()

    # The directories above the physics objects set what they inherit, and those below add to them.
    get_target_property(above khaoz_native_physics_objects SOURCE_DIR)
    get_property(below DIRECTORY "${above}" PROPERTY SUBDIRECTORIES)
    while(above)
        list(APPEND files "${above}/CMakeLists.txt")
        get_property(above DIRECTORY "${above}" PROPERTY PARENT_DIRECTORY)
    endwhile()
    while(below)
        list(POP_FRONT below directory)
        list(APPEND files "${directory}/CMakeLists.txt")
        get_property(directories DIRECTORY "${directory}" PROPERTY SUBDIRECTORIES)
        list(APPEND below ${directories})
    endwhile()

    set(names "")
    foreach(file IN LISTS files)
        cmake_path(IS_PREFIX PROJECT_SOURCE_DIR "${file}" is_native)
        if(is_native)
            cmake_path(RELATIVE_PATH file BASE_DIRECTORY "${PROJECT_SOURCE_DIR}")
            list(APPEND names "${file}")
        endif()
    endforeach()
    list(JOIN names "\n" names)
    string(REPLACE "${PROJECT_SOURCE_DIR}/" "" options "${options}")
    get_target_property(binary_dir khaoz_checkpoint_identity BINARY_DIR)
    # Written each time, so that a configure hashes again. Ninja does not notice a file replaced by an older one.
    file(WRITE "${binary_dir}/checkpoint_inputs.txt" "${names}\n")
    file(CONFIGURE OUTPUT "${binary_dir}/checkpoint_options.txt" CONTENT "${options}\n" @ONLY)
endfunction()
cmake_language(DEFER DIRECTORY "${PROJECT_SOURCE_DIR}" CALL khaoz_list_checkpoint_inputs)

set(checkpoint_settings "")
foreach(setting IN ITEMS CMAKE_CXX_COMPILER_ID CMAKE_CXX_COMPILER_VERSION
        CMAKE_CXX_COMPILER_TARGET CMAKE_CXX_COMPILER_ARCHITECTURE_ID CMAKE_CXX_COMPILER_ARG1
        CMAKE_SYSTEM_NAME CMAKE_SYSTEM_PROCESSOR CMAKE_SYSROOT CMAKE_CXX_FLAGS CMAKE_OSX_ARCHITECTURES
        CMAKE_OSX_DEPLOYMENT_TARGET CMAKE_OSX_SYSROOT)
    string(SHA256 value "${${setting}}")
    string(APPEND checkpoint_settings "${value}")
endforeach()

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
    file(REMOVE "${folder}/checkpoint_files.cmake")
    file(CONFIGURE OUTPUT "${folder}/checkpoint_settings.txt" CONTENT "${checkpoint_settings}${configuration_inputs}" @ONLY)
    add_custom_command(OUTPUT "${folder}/checkpoint_build.hpp"
        COMMAND "${CMAKE_COMMAND}" "-DROOT=${PROJECT_SOURCE_DIR}" "-DCOMPILER=${CMAKE_CXX_COMPILER}" "-DFOLDER=${folder}"
            -P "${CMAKE_CURRENT_SOURCE_DIR}/write_identity.cmake"
        DEPENDS "${CMAKE_CURRENT_SOURCE_DIR}/write_identity.cmake" "${CMAKE_CXX_COMPILER}"
            "${CMAKE_CURRENT_BINARY_DIR}/checkpoint_inputs.txt" "${CMAKE_CURRENT_BINARY_DIR}/checkpoint_options.txt"
            "${folder}/checkpoint_settings.txt" "${folder}/checkpoint_folders.txt"
        DEPFILE "${folder}/checkpoint_build.d"
        VERBATIM)
    list(APPEND checkpoint_headers "${folder}/checkpoint_build.hpp")
endforeach()
set(checkpoint_folders "")
foreach(target IN ITEMS khaoz_native_core_objects khaoz_native_physics_objects Jolt)
    string(APPEND checkpoint_folders "$<JOIN:$<TARGET_PROPERTY:${target},INCLUDE_DIRECTORIES>,\n>\n")
endforeach()
file(GENERATE OUTPUT "${CMAKE_CURRENT_BINARY_DIR}/$<CONFIG>/checkpoint_folders.txt" CONTENT "${checkpoint_folders}")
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
