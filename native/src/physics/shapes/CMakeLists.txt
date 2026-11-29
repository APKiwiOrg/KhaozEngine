set(shapes_fp_boundaries
    "${CMAKE_CURRENT_SOURCE_DIR}/shape_install.cpp"
    "${CMAKE_CURRENT_SOURCE_DIR}/ordinary_query.cpp"
)

target_sources(khaoz_native_objects PRIVATE
    "${PROJECT_SOURCE_DIR}/src/abi/shapes_abi.cpp"
    "${CMAKE_CURRENT_SOURCE_DIR}/represented_geometry.cpp"
    "${CMAKE_CURRENT_SOURCE_DIR}/authored_hull.cpp"
    "${CMAKE_CURRENT_SOURCE_DIR}/hull_feature_touch.cpp"
    "${CMAKE_CURRENT_SOURCE_DIR}/hull_contact_frame.cpp"
    "${CMAKE_CURRENT_SOURCE_DIR}/hull_partition.cpp"
    "${CMAKE_CURRENT_SOURCE_DIR}/hull_partition_query.cpp"
    ${shapes_fp_boundaries}
)

if(MSVC)
    set(shapes_fp_options "/FI${PROJECT_SOURCE_DIR}/src/physics/world/fp_environment.hpp")
else()
    set(shapes_fp_options -frounding-math)
endif()

set_property(SOURCE ${shapes_fp_boundaries} TARGET_DIRECTORY khaoz_native_objects
    APPEND PROPERTY COMPILE_OPTIONS ${shapes_fp_options})

if(BUILD_TESTING)
    target_sources(khaoz_native_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_physics_shapes.cpp")
    add_test(NAME physics_shapes COMMAND khaoz_native_tests --test-suite=physics_shapes)
endif()
