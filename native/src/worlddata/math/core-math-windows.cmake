include("${PROJECT_SOURCE_DIR}/cmake/ClangClSubBuild.cmake")
khaoz_add_clang_cl_sub_build(worldmath-core-math "${CMAKE_CURRENT_LIST_DIR}/windows" C khaoz_core_math)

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
target_link_libraries(khaoz_core_math INTERFACE "${KHAOZ_NATIVE_CORE_MATH_BUILTINS}")
