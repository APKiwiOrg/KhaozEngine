find_package(SDL3 REQUIRED CONFIG COMPONENTS SDL3-shared)

add_executable(window-system-candidate main.cpp ../host.cpp)
target_include_directories(window-system-candidate PRIVATE .. "${PROJECT_SOURCE_DIR}/src")
target_link_libraries(window-system-candidate PRIVATE khaoz_native_objects khaoz_native_warnings
    khaoz_native_gpu_deps SDL3::SDL3-shared)
set_target_properties(window-system-candidate PROPERTIES RUNTIME_OUTPUT_DIRECTORY "${PROJECT_BINARY_DIR}")
if(WIN32)
    target_link_libraries(window-system-candidate PRIVATE user32)
    add_custom_command(TARGET window-system-candidate POST_BUILD
        COMMAND "${CMAKE_COMMAND}" -E copy_if_different "$<TARGET_FILE:SDL3::SDL3-shared>"
            "$<TARGET_FILE_DIR:window-system-candidate>")
endif()
