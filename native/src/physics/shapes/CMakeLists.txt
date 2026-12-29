set(shapes_fp_boundaries
    "${CMAKE_CURRENT_SOURCE_DIR}/shape_install.cpp"
    "${CMAKE_CURRENT_SOURCE_DIR}/ordinary_query.cpp"
)

target_sources(khaoz_native_physics_objects PRIVATE
    "${PROJECT_SOURCE_DIR}/src/abi/shapes_abi.cpp"
    "${CMAKE_CURRENT_SOURCE_DIR}/represented_geometry.cpp"
    "${CMAKE_CURRENT_SOURCE_DIR}/static_placement_drift.cpp"
    "${CMAKE_CURRENT_SOURCE_DIR}/box_face_bounds.cpp"
    "${CMAKE_CURRENT_SOURCE_DIR}/box_face_query.cpp"
    "${CMAKE_CURRENT_SOURCE_DIR}/authored_hull.cpp"
    "${CMAKE_CURRENT_SOURCE_DIR}/hull_correspondence.cpp"
    "${CMAKE_CURRENT_SOURCE_DIR}/hull_feature_touch.cpp"
    "${CMAKE_CURRENT_SOURCE_DIR}/hull_contact_frame.cpp"
    "${CMAKE_CURRENT_SOURCE_DIR}/hull_partition.cpp"
    "${CMAKE_CURRENT_SOURCE_DIR}/hull_partition_query.cpp"
    "${CMAKE_CURRENT_SOURCE_DIR}/mesh_ray_seams.cpp"
    "${CMAKE_CURRENT_SOURCE_DIR}/ray_entry_normal.cpp"
    ${shapes_fp_boundaries}
)

if(MSVC)
    set(shapes_fp_options "/FI${PROJECT_SOURCE_DIR}/src/common/fp_environment.hpp")
else()
    set(shapes_fp_options -frounding-math)
endif()

set_property(SOURCE ${shapes_fp_boundaries} TARGET_DIRECTORY khaoz_native_physics_objects
    APPEND PROPERTY COMPILE_OPTIONS ${shapes_fp_options})

if(BUILD_TESTING)
    set(shape_tests "${PROJECT_SOURCE_DIR}/tests/test_physics_shapes.cpp")
    add_library(khaoz_native_physics_shape_tests OBJECT
        "${shape_tests}" "${PROJECT_SOURCE_DIR}/tests/test_physics_mesh_audit.cpp")
    set_property(SOURCE "${shape_tests}" APPEND PROPERTY COMPILE_OPTIONS ${shapes_fp_options})
    target_include_directories(khaoz_native_physics_shape_tests PRIVATE
        "${PROJECT_SOURCE_DIR}/include" "${PROJECT_SOURCE_DIR}/src")
    target_link_libraries(khaoz_native_physics_shape_tests PRIVATE
        Jolt khaoz_native_doctest khaoz_native_warnings Threads::Threads)
    target_compile_options(khaoz_native_physics_shape_tests PRIVATE ${physics_precise_options})
    target_sources(khaoz_native_tests PRIVATE $<TARGET_OBJECTS:khaoz_native_physics_shape_tests>)
    khaoz_add_doctest(physics.Shapes 35 --case-sensitive=true --test-suite=physics_shapes)
    khaoz_add_doctest(physics.MeshAudit 5 --case-sensitive=true --test-suite=physics_mesh_audit)
    khaoz_add_doctest(physics.ShapeStorage 1 --case-sensitive=true --test-suite=physics_shape_storage)
    target_sources(khaoz_native_abi_layout_fixture PRIVATE "${PROJECT_SOURCE_DIR}/tests/shapes_layout_fixture.c")
endif()
