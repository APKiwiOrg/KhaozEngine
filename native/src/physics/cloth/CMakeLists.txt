set(cloth_fp_boundaries
    "${CMAKE_CURRENT_SOURCE_DIR}/wearable_cloth.cpp"
    "${CMAKE_CURRENT_SOURCE_DIR}/cloth_bind.cpp"
    "${CMAKE_CURRENT_SOURCE_DIR}/cloth_pose.cpp"
    "${CMAKE_CURRENT_SOURCE_DIR}/cloth_history.cpp"
    "${CMAKE_CURRENT_SOURCE_DIR}/cloth_contacts.cpp"
    "${CMAKE_CURRENT_SOURCE_DIR}/cloth_correction.cpp"
    "${CMAKE_CURRENT_SOURCE_DIR}/cloth_material.cpp"
    "${CMAKE_CURRENT_SOURCE_DIR}/cloth_metric.cpp"

)

target_sources(khaoz_native_objects PRIVATE
    "${PROJECT_SOURCE_DIR}/src/abi/wearable_cloth_abi.cpp"
    ${cloth_fp_boundaries}
)

if(MSVC)
    set(cloth_fp_options "/FI${PROJECT_SOURCE_DIR}/src/physics/world/fp_environment.hpp")
else()
    set(cloth_fp_options -frounding-math)
endif()
set_property(SOURCE ${cloth_fp_boundaries} TARGET_DIRECTORY khaoz_native_objects
    APPEND PROPERTY COMPILE_OPTIONS ${cloth_fp_options})

if(BUILD_TESTING)
    target_sources(khaoz_native_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_wearable_cloth.cpp")
    add_test(NAME wearable_cloth COMMAND khaoz_native_tests --test-suite=wearable_cloth)
endif()
