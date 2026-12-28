cmake_minimum_required(VERSION 3.28)
project(khaoz_pose_passes_windows LANGUAGES CXX)

if(NOT WIN32 OR NOT CMAKE_SIZEOF_VOID_P EQUAL 8
    OR NOT CMAKE_CXX_COMPILER_ID STREQUAL "Clang" OR NOT CMAKE_CXX_COMPILER_FRONTEND_VARIANT STREQUAL "MSVC")
    message(FATAL_ERROR "The Windows pose pass sub-build requires x64 clang-cl")
endif()

# Nothing comes from the outer build but its type. native_sub_builds.py lists the options this gives.
set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)
set(CMAKE_CXX_SCAN_FOR_MODULES OFF)
set(CMAKE_MSVC_RUNTIME_LIBRARY MultiThreaded)
set(CMAKE_MSVC_DEBUG_INFORMATION_FORMAT Embedded)

get_filename_component(native "${CMAKE_CURRENT_LIST_DIR}/../../../.." ABSOLUTE)
# One set of options, so the probe the trig test calls is built as the shipped file is. FMA is marked per function.
add_library(khaoz_pose_options INTERFACE)
target_include_directories(khaoz_pose_options INTERFACE "${native}/include" "${native}/src")
target_compile_options(khaoz_pose_options INTERFACE /W4 /WX /permissive-
    /clang:-march=x86-64 /clang:-fno-fast-math /clang:-ffp-contract=off)

add_library(khaoz_pose_passes STATIC ../pose_passes_fma.cpp)
target_link_libraries(khaoz_pose_passes PRIVATE khaoz_pose_options)
add_library(khaoz_pose_passes_probe STATIC EXCLUDE_FROM_ALL "${native}/tests/render_animation_trig_probe.cpp")
target_link_libraries(khaoz_pose_passes_probe PRIVATE khaoz_pose_options)
