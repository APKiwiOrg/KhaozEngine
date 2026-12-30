# One draw outside the engine. It also builds by itself: cmake -S native/probes/water-draw -B FOLDER
cmake_minimum_required(VERSION 3.28)
project(khaoz_water_draw LANGUAGES C CXX)

set(water_draw_vendor "${CMAKE_CURRENT_SOURCE_DIR}/../../third_party")
add_library(khaoz_water_draw_volk STATIC EXCLUDE_FROM_ALL "${water_draw_vendor}/volk/volk.c")
target_include_directories(khaoz_water_draw_volk SYSTEM PUBLIC
    "${water_draw_vendor}/volk" "${water_draw_vendor}/vulkan-headers/include")
target_compile_definitions(khaoz_water_draw_volk PUBLIC VK_NO_PROTOTYPES)
target_link_libraries(khaoz_water_draw_volk PUBLIC ${CMAKE_DL_LIBS})

add_executable(khaoz_water_draw EXCLUDE_FROM_ALL main.cpp expected.cpp files.cpp vulkan_draw.cpp)
target_link_libraries(khaoz_water_draw PRIVATE khaoz_water_draw_volk)
set_target_properties(khaoz_water_draw PROPERTIES CXX_STANDARD 20 CXX_STANDARD_REQUIRED ON CXX_EXTENSIONS OFF)
if(MSVC)
    target_compile_options(khaoz_water_draw PRIVATE /W4 /WX /permissive- /EHsc)
else()
    # The expected values are exact only while no two operations become one.
    target_compile_options(khaoz_water_draw PRIVATE -Wall -Wextra -Wpedantic -Werror -ffp-contract=off)
endif()
