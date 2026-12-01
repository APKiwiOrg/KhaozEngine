cmake_minimum_required(VERSION 3.28)
project(khaoz_sdl_pkg_config_isolation LANGUAGES C CXX)

find_package(PkgConfig REQUIRED)
pkg_check_modules(unrelated_check_before REQUIRED zlib)
pkg_search_module(unrelated_search_before REQUIRED zlib)

set(BUILD_TESTING OFF)
set(KHAOZ_NATIVE_DOMAINS platform)
add_subdirectory(../../../.. native)

pkg_check_modules(unrelated_check_after REQUIRED zlib)
pkg_search_module(unrelated_search_after REQUIRED zlib)
if(NOT unrelated_check_before_VERSION STREQUAL unrelated_check_after_VERSION
   OR NOT unrelated_search_before_VERSION STREQUAL unrelated_search_after_VERSION)
    message(FATAL_ERROR "SDL changed an independent pkg-config lookup")
endif()
message(STATUS "Independent pkg-config lookups agree before and after SDL")
