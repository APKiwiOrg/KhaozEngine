cmake_minimum_required(VERSION 3.28)
project(khaoz_core_math_windows LANGUAGES C)

if(NOT WIN32 OR NOT CMAKE_SIZEOF_VOID_P EQUAL 8
    OR NOT CMAKE_C_COMPILER_ID STREQUAL "Clang" OR NOT CMAKE_C_COMPILER_FRONTEND_VARIANT STREQUAL "MSVC")
    message(FATAL_ERROR "The Windows CORE-MATH sub-build requires x64 clang-cl")
endif()

set(CMAKE_MSVC_DEBUG_INFORMATION_FORMAT Embedded)

include(../core-math-sources.cmake)
add_library(khaoz_core_math STATIC ${core_math_sources})
set_target_properties(khaoz_core_math PROPERTIES
    C_EXTENSIONS ON
    MSVC_RUNTIME_LIBRARY MultiThreaded)
# CMake selects /std:c11 for both clang-cl C11 modes.
target_compile_options(khaoz_core_math PRIVATE
    /clang:-std=gnu11
    /clang:-march=x86-64
    /clang:-fno-fast-math
    /clang:-ffp-contract=off)
