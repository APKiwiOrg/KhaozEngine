# Windows builds a few files with clang-cl, each set as a small project of its own that the same Ninja builds.
include_guard(GLOBAL)

# Each library comes from the inner Ninja, which runs on every build and tracks the sources and headers itself.
function(khaoz_import_sub_build directory)
    set(previous)
    foreach(library IN LISTS ARGN)
        set(archive "${PROJECT_BINARY_DIR}/${directory}/${library}.lib")
        add_custom_target(${library}_build
            COMMAND "${CMAKE_MAKE_PROGRAM}" -C ${directory} ${library}
            BYPRODUCTS "${archive}"
            WORKING_DIRECTORY "${PROJECT_BINARY_DIR}"
            VERBATIM)
        # Two Ninja processes must not run in one folder.
        if(previous)
            add_dependencies(${library}_build ${previous}_build)
        endif()
        add_library(${library} STATIC IMPORTED GLOBAL)
        set_target_properties(${library} PROPERTIES IMPORTED_LOCATION "${archive}")
        add_dependencies(${library} ${library}_build)
        set(previous ${library})
    endforeach()
endfunction()

# Once per configure.
function(khaoz_find_clang_cl)
    get_property(found GLOBAL PROPERTY KHAOZ_CLANG_CL_FOUND)
    if(found)
        return()
    endif()
    set_property(GLOBAL PROPERTY KHAOZ_CLANG_CL_FOUND TRUE)
    set(recipe "${PROJECT_SOURCE_DIR}/ci/build-recipe.json")
    file(READ "${recipe}" contents)
    string(JSON version GET "${contents}" shipping win-x64 build_tools clang-cl version)
    find_program(KHAOZ_NATIVE_CORE_MATH_CLANG_CL NAMES clang-cl)
    if(NOT KHAOZ_NATIVE_CORE_MATH_CLANG_CL)
        message(FATAL_ERROR "The worlddata and render domains need clang-cl ${version} for the correctly rounded math of "
            "CORE-MATH, which cl does not compile, and render for its pose loops. ${recipe} names the archive under "
            "shipping.win-x64.build_tools.clang-cl. Unpack it and pass "
            "-DKHAOZ_NATIVE_CORE_MATH_CLANG_CL=<unpacked archive>/bin/clang-cl.exe.")
    endif()
    execute_process(COMMAND "${KHAOZ_NATIVE_CORE_MATH_CLANG_CL}" --version
        OUTPUT_VARIABLE reported COMMAND_ERROR_IS_FATAL ANY)
    string(REPLACE "." "[.]" pattern "${version}")
    if(NOT reported MATCHES "clang version ${pattern}[^0-9.]")
        message(WARNING "${KHAOZ_NATIVE_CORE_MATH_CLANG_CL} is not clang-cl ${version}, which ${recipe} pins. "
            "The library is not a qualified one.")
    endif()
endfunction()

# Configures project for language in the build folder directory and imports the static libraries it names.
function(khaoz_add_clang_cl_sub_build directory project language)
    if(NOT CMAKE_GENERATOR STREQUAL "Ninja")
        message(FATAL_ERROR "The clang-cl sub-builds require the Ninja generator")
    endif()
    khaoz_find_clang_cl()
    set_property(DIRECTORY APPEND PROPERTY CMAKE_CONFIGURE_DEPENDS "${project}/CMakeLists.txt")
    execute_process(
        COMMAND "${CMAKE_COMMAND}" -S "${project}" -B "${PROJECT_BINARY_DIR}/${directory}" -G Ninja
            "-DCMAKE_${language}_COMPILER:FILEPATH=${KHAOZ_NATIVE_CORE_MATH_CLANG_CL}"
            "-DCMAKE_MAKE_PROGRAM:FILEPATH=${CMAKE_MAKE_PROGRAM}"
            "-DCMAKE_BUILD_TYPE=${CMAKE_BUILD_TYPE}"
            -DCMAKE_TRY_COMPILE_TARGET_TYPE=STATIC_LIBRARY
            -DCMAKE_SUPPRESS_REGENERATION=ON
            -DCMAKE_EXPORT_COMPILE_COMMANDS=ON
        COMMAND_ERROR_IS_FATAL ANY)
    khaoz_import_sub_build(${directory} ${ARGN})
endfunction()
