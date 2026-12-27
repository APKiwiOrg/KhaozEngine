if(NOT CMAKE_GENERATOR STREQUAL "Ninja")
    message(FATAL_ERROR "The Windows CORE-MATH sub-build requires the Ninja generator")
endif()

find_program(KHAOZ_NATIVE_CORE_MATH_CLANG_CL NAMES clang-cl)
if(NOT KHAOZ_NATIVE_CORE_MATH_CLANG_CL)
    set(core_math_recipe "${PROJECT_SOURCE_DIR}/ci/build-recipe.json")
    file(READ "${core_math_recipe}" core_math_recipe_json)
    string(JSON core_math_clang_version GET "${core_math_recipe_json}" shipping win-x64 build_tools clang-cl version)
    message(FATAL_ERROR "The worlddata and render domains need clang-cl ${core_math_clang_version} for the correctly "
        "rounded math of CORE-MATH, which cl does not compile. ${core_math_recipe} names the archive under "
        "shipping.win-x64.build_tools.clang-cl. Unpack it and pass "
        "-DKHAOZ_NATIVE_CORE_MATH_CLANG_CL=<unpacked archive>/bin/clang-cl.exe.")
endif()
if(NOT KHAOZ_NATIVE_CORE_MATH_BUILTINS)
    execute_process(
        COMMAND "${KHAOZ_NATIVE_CORE_MATH_CLANG_CL}" /clang:-print-resource-dir
        OUTPUT_VARIABLE core_math_clang_resources
        OUTPUT_STRIP_TRAILING_WHITESPACE
        COMMAND_ERROR_IS_FATAL ANY)
    find_file(KHAOZ_NATIVE_CORE_MATH_BUILTINS clang_rt.builtins-x86_64.lib
        PATHS "${core_math_clang_resources}/lib/windows"
        NO_DEFAULT_PATH NO_CACHE REQUIRED)
endif()

set(core_math_build "${PROJECT_BINARY_DIR}/worldmath-core-math")
set(core_math_archive "${core_math_build}/khaoz_core_math.lib")
set(core_math_project "${CMAKE_CURRENT_LIST_DIR}/windows")
set_property(DIRECTORY APPEND PROPERTY CMAKE_CONFIGURE_DEPENDS "${core_math_project}/CMakeLists.txt")
execute_process(
    COMMAND "${CMAKE_COMMAND}" -S "${core_math_project}" -B "${core_math_build}" -G Ninja
        "-DCMAKE_C_COMPILER:FILEPATH=${KHAOZ_NATIVE_CORE_MATH_CLANG_CL}"
        "-DCMAKE_MAKE_PROGRAM:FILEPATH=${CMAKE_MAKE_PROGRAM}"
        "-DCMAKE_BUILD_TYPE=${CMAKE_BUILD_TYPE}"
        -DCMAKE_TRY_COMPILE_TARGET_TYPE=STATIC_LIBRARY
        -DCMAKE_SUPPRESS_REGENERATION=ON
        -DCMAKE_EXPORT_COMPILE_COMMANDS=ON
    COMMAND_ERROR_IS_FATAL ANY)
add_custom_command(OUTPUT "${core_math_archive}"
    COMMAND "${CMAKE_MAKE_PROGRAM}" -C worldmath-core-math khaoz_core_math
    WORKING_DIRECTORY "${PROJECT_BINARY_DIR}"
    DEPENDS ${core_math_sources} "${core_math_build}/build.ninja"
        "${core_math_root}/binary64/pow/dint.h"
        "${core_math_root}/binary64/pow/pow.h"
        "${core_math_root}/binary64/pow/qint.h"
    VERBATIM)
add_custom_target(khaoz_core_math_build DEPENDS "${core_math_archive}")
add_library(khaoz_core_math STATIC IMPORTED)
set_target_properties(khaoz_core_math PROPERTIES IMPORTED_LOCATION "${core_math_archive}")
add_dependencies(khaoz_core_math khaoz_core_math_build)
target_link_libraries(khaoz_core_math INTERFACE "${KHAOZ_NATIVE_CORE_MATH_BUILTINS}")
