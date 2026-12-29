add_library(khaoz_native_worlddata_objects OBJECT
    "${PROJECT_SOURCE_DIR}/src/abi/terrain_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_bake_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_boxes_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_catalog_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_cells_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_file_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_format_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_height_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_ground_ray_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_handover_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_identity_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_lattice_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_layer_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_lowest_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_map_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_mesh_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_movement_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_admission_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_path_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_physics_rows_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_placement_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_plan_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_region_shares.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_save_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_clearance_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_content_path_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_walk_rows_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_walk_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_water_mask_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_water_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_write_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/worldstore_abi.cpp"
    common/base64.cpp
    common/hacl_sha256.c
    common/ordinal_fold.cpp
    common/sha256.cpp
    common/sha256_arm.cpp
    common/sha256_x86.cpp
    common/siphash_key.cpp
    files/file_read.cpp
    files/folder_errors.cpp
    files/folder_names.cpp
    files/folder_read.cpp
    files/folder_walk.cpp
    files/folder_write.cpp
    files/fresh_file.cpp
    json/dotnet_number_text.cpp
    json/js_escape.cpp
    json/json_reader.cpp
    json/json_writer.cpp
    json/token_reader.cpp
    json/utf16_text.cpp
    map/exact_affine.cpp
    map/exact_geometry.cpp
    map/exact_interval.cpp
    map/exact_value.cpp
    map/wide_integer.cpp
    map/wide_magnitude.cpp
    map/wide_rational.cpp
    map/wide_rational_float.cpp
    map/wide_rational_ops.cpp
    store/change_set.cpp
    store/document.cpp
    store/product_cache.cpp
    store/product_flight.cpp
    store/version.cpp
    terrain/biomes.cpp
    terrain/chunk_samples.cpp
    terrain/cover.cpp
    terrain/features.cpp
    terrain/field.cpp
    terrain/noise.cpp
    terrain/queries.cpp
    terrain/scatter.cpp
    terrain/sculpt.cpp
    tiles/file_admission.cpp
    tiles/file_text.cpp
    tiles/region_file.cpp
    tiles/save_transaction.cpp
    tiles/save_plan.cpp
    tiles/save_commit.cpp
    tiles/save_failure.cpp
    tiles/save_read_back.cpp
    tiles/world_file.cpp
    tiles/admission.cpp
    tiles/ground_height.cpp
    tiles/ground_lattice.cpp
    tiles/lowest_corner.cpp
    tiles/collision_boxes.cpp
    tiles/physics_rows.cpp
    tiles/ground_mesh.cpp
    tiles/ground_channel.cpp
    tiles/height_channel.cpp
    tiles/reach_channel.cpp
    tiles/walk_channel.cpp
    tiles/objects_channel.cpp
    tiles/cover_objects.cpp
    tiles/cover_surface.cpp
    tiles/cover_settings.cpp
    tiles/cover_channel.cpp
    tiles/cover_transform.cpp
    tiles/interior_volumes.cpp
    tiles/interior_fill.cpp
    tiles/ground_ray.cpp
    tiles/ground_triangles.cpp
    tiles/handover_prepare.cpp
    tiles/handover_read.cpp
    tiles/product_read.cpp
    tiles/version_facts.cpp
    tiles/channel_inputs.cpp
    tiles/region_request.cpp
    tiles/channel_text.cpp
    tiles/materials_channel.cpp
    tiles/archetypes_channel.cpp
    tiles/world_description.cpp
    tiles/channel_cache.cpp
    tiles/read_products.cpp
    tiles/water_channel.cpp
    tiles/collision_bake.cpp
    tiles/collision_rebake.cpp
    tiles/collision_map.cpp
    tiles/movement.cpp
    tiles/pathfinder.cpp
    tiles/placement.cpp
    tiles/walk_rows.cpp
    tiles/walk_queries.cpp
    tiles/water_mask.cpp
    tiles/water_bodies.cpp
    tiles/clearance_geometry.cpp
    tiles/clearance_solid.cpp
    tiles/clearance_probe.cpp
    tiles/clearance_plan.cpp
    tiles/clearance_query.cpp
    tiles/clearance_result.cpp
    tiles/tile_identity.cpp
    tiles/catalog_copy.cpp
    tiles/format_copy.cpp
    tiles/catalog.cpp
    tiles/catalog_rows.cpp
    tiles/catalog_schema.cpp
    tiles/catalog_validation.cpp
    tiles/manifest.cpp
    tiles/manifest_text.cpp
    tiles/manifest_input.cpp
    tiles/manifest_foliage.cpp
    tiles/manifest_clearance.cpp
    tiles/manifest_rows.cpp
    tiles/native_block.cpp
    tiles/rows.cpp
    tiles/region.cpp
    tiles/region_draft.cpp
    tiles/region_read.cpp
    tiles/region_rows.cpp
    tiles/region_strays.cpp
    tiles/region_scan.cpp
    tiles/file_write.cpp
    tiles/region_write.cpp
    tiles/marker_index.cpp
    tiles/manifest_write.cpp
    tiles/prefab_read.cpp
    tiles/prefab_write.cpp
    tiles/prefab_save.cpp
    tiles/refusal.cpp
    tiles/tile_math.cpp
    tiles/wire.cpp)
set_target_properties(khaoz_native_worlddata_objects PROPERTIES POSITION_INDEPENDENT_CODE ON)
if(WIN32)
    target_sources(khaoz_native_worlddata_objects PRIVATE
        files/file_read_windows.cpp files/folder_read_windows.cpp files/folder_write_windows.cpp)
else()
    target_sources(khaoz_native_worlddata_objects PRIVATE
        files/file_read_posix.cpp files/folder_read_posix.cpp files/folder_write_posix.cpp)
    if(APPLE)
        target_sources(khaoz_native_worlddata_objects PRIVATE files/folder_flush_macos.cpp)
    else()
        target_sources(khaoz_native_worlddata_objects PRIVATE files/folder_flush_linux.cpp)
    endif()
endif()
target_include_directories(khaoz_native_worlddata_objects PRIVATE
    "${PROJECT_SOURCE_DIR}/include" "${PROJECT_SOURCE_DIR}/src" "${CMAKE_CURRENT_SOURCE_DIR}/include")
target_link_libraries(khaoz_native_worlddata_objects PRIVATE khaoz_native_warnings Threads::Threads)
target_link_libraries(khaoz_native_objects INTERFACE $<TARGET_OBJECTS:khaoz_native_worlddata_objects>)
target_include_directories(khaoz_native_objects INTERFACE "${CMAKE_CURRENT_SOURCE_DIR}/include")
if(MSVC)
    set(worlddata_fp_options /fp:precise)
    set(worlddata_fp_environment_options "/FI${PROJECT_SOURCE_DIR}/src/common/fp_environment.hpp")
    target_compile_options(khaoz_native_worlddata_objects PRIVATE "$<$<COMPILE_LANGUAGE:CXX>:/EHsc>")
else()
    set(worlddata_fp_options -ffp-contract=off)
    set(worlddata_fp_environment_options -frounding-math)
endif()
target_compile_options(khaoz_native_worlddata_objects PRIVATE ${worlddata_fp_options})
set_property(SOURCE map/exact_affine.cpp map/exact_interval.cpp map/exact_value.cpp map/wide_integer.cpp
    map/wide_rational_float.cpp
    "${PROJECT_SOURCE_DIR}/src/abi/terrain_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_bake_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_boxes_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_catalog_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_cells_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_file_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_format_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_height_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_ground_ray_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_handover_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_identity_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_lattice_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_layer_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_lowest_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_map_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_mesh_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_movement_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_admission_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_path_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_physics_rows_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_placement_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_plan_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_clearance_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_walk_rows_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_walk_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_water_mask_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_water_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_write_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_save_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/worldstore_abi.cpp"
    json/json_reader.cpp json/json_writer.cpp terrain/chunk_samples.cpp
    tiles/save_transaction.cpp
    tiles/ground_height.cpp
    tiles/ground_lattice.cpp
    tiles/lowest_corner.cpp
    tiles/collision_boxes.cpp
    tiles/physics_rows.cpp
    tiles/ground_mesh.cpp
    tiles/ground_channel.cpp
    tiles/height_channel.cpp
    tiles/reach_channel.cpp
    tiles/walk_channel.cpp
    tiles/objects_channel.cpp
    tiles/cover_objects.cpp
    tiles/cover_surface.cpp
    tiles/cover_settings.cpp
    tiles/cover_channel.cpp
    tiles/cover_transform.cpp
    tiles/interior_volumes.cpp
    tiles/ground_ray.cpp
    tiles/ground_triangles.cpp
    tiles/placement.cpp
    tiles/walk_rows.cpp
    tiles/walk_queries.cpp
    tiles/version_facts.cpp
    tiles/channel_inputs.cpp
    tiles/region_request.cpp
    tiles/read_products.cpp
    tiles/water_channel.cpp
    tiles/water_bodies.cpp
    tiles/clearance_geometry.cpp
    tiles/clearance_solid.cpp
    tiles/clearance_probe.cpp
    tiles/clearance_plan.cpp
    tiles/clearance_query.cpp
    tiles/tile_identity.cpp tiles/tile_math.cpp tiles/catalog_copy.cpp
    tiles/format_copy.cpp tiles/catalog.cpp tiles/catalog_validation.cpp tiles/catalog_schema.cpp tiles/manifest.cpp
    tiles/manifest_foliage.cpp tiles/manifest_clearance.cpp tiles/region.cpp tiles/region_read.cpp
    "${PROJECT_SOURCE_DIR}/tests/test_worlddata_json.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_terrain_chunk_samples.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_terrain_field.cpp" "${PROJECT_SOURCE_DIR}/tests/test_terrain_queries.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_terrain_scatter.cpp" "${PROJECT_SOURCE_DIR}/tests/test_tiles_wire.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_format.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_write.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_coordinates.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_lattice.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_lowest.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_facts.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_handover_readers.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_channels.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_cache.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_boxes.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_physics_rows.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_cells.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_mesh.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_ground_channels.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_catalog_channels.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_catalog_failure.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_walk_channels.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_object_channels.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_cover.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_cover_channel.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_allocations.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_interiors.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_drawn.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_ground_ray.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_inventory.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_trace.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_save_model.cpp"
    "${PROJECT_SOURCE_DIR}/tests/tiles_save_kill_child.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_save_plan.cpp"
    "${PROJECT_SOURCE_DIR}/tests/tiles_format_replay.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_identity.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_contract.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_map_abi.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_movement.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_bake.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_rebake.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_path.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_path_wire.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_placement.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_walk_rows.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_walk.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_water.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_geometry.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_solid.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_probe.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_plan.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_clearance_rules.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_clearance.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_catalog.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_regions.cpp" "${PROJECT_SOURCE_DIR}/tests/test_tiles_schema.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_manifest.cpp" "${PROJECT_SOURCE_DIR}/tests/test_tiles_metadata.cpp"
    "${PROJECT_SOURCE_DIR}/tests/measure_tiles_channels.cpp"
    APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})

set(worlddata_vendor "${PROJECT_SOURCE_DIR}/third_party")
add_library(khaoz_yyjson STATIC "${worlddata_vendor}/yyjson/src/yyjson.c")
set_target_properties(khaoz_yyjson PROPERTIES POSITION_INDEPENDENT_CODE ON)
target_compile_definitions(khaoz_yyjson PUBLIC YYJSON_DISABLE_WRITER=1 YYJSON_DISABLE_UTILS=1)
target_compile_options(khaoz_yyjson PRIVATE ${worlddata_fp_options})
target_include_directories(khaoz_yyjson SYSTEM PUBLIC "${worlddata_vendor}/yyjson/src")
target_include_directories(khaoz_native_worlddata_objects SYSTEM PRIVATE "${worlddata_vendor}/fast_float/include")
target_link_libraries(khaoz_native_worlddata_objects PRIVATE khaoz_yyjson)
target_link_libraries(khaoz_native_objects INTERFACE $<LINK_ONLY:khaoz_yyjson>)

set(hacl_root "${worlddata_vendor}/hacl")
set(hacl_include_dirs
    "${hacl_root}/include"
    "${hacl_root}/karamel/include"
    "${hacl_root}/karamel/krmllib/dist/minimal")
set(hacl_definitions KRML_VERIFIED_UINT128=1)
if(CMAKE_SYSTEM_NAME STREQUAL "Linux")
    list(APPEND hacl_definitions _DEFAULT_SOURCE=1)
endif()
add_library(khaoz_hacl STATIC "${hacl_root}/src/Hacl_Hash_SHA2.c")
set_target_properties(khaoz_hacl PROPERTIES POSITION_INDEPENDENT_CODE ON)
target_include_directories(khaoz_hacl SYSTEM PRIVATE ${hacl_include_dirs})
target_compile_definitions(khaoz_hacl PRIVATE ${hacl_definitions})
target_compile_options(khaoz_hacl PRIVATE ${worlddata_fp_options})
target_include_directories(khaoz_native_worlddata_objects SYSTEM PRIVATE
    "$<$<COMPILE_LANGUAGE:C>:${hacl_include_dirs}>")
target_compile_definitions(khaoz_native_worlddata_objects PRIVATE
    "$<$<COMPILE_LANGUAGE:C>:${hacl_definitions}>")
target_link_libraries(khaoz_native_worlddata_objects PRIVATE khaoz_hacl)
target_link_libraries(khaoz_native_objects INTERFACE $<LINK_ONLY:khaoz_hacl>)

if(BUILD_TESTING)
    add_library(khaoz_native_worlddata_tests OBJECT
        "${PROJECT_SOURCE_DIR}/tests/test_map_numbers.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_wide_numbers.cpp"
        "${PROJECT_SOURCE_DIR}/tests/map_wide_cases.cpp"
        "${PROJECT_SOURCE_DIR}/tests/map_wide_evaluate.cpp"
        "${PROJECT_SOURCE_DIR}/tests/map_number_cases.cpp"
        "${PROJECT_SOURCE_DIR}/tests/map_number_scalar.cpp"
        "${PROJECT_SOURCE_DIR}/tests/map_number_affine.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_worldstore.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_worldmath.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_worlddata_json.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_worlddata_text.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_text_hash.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_worlddata_file_read.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_worlddata_folder_read.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_worlddata_folder_write.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_terrain_field.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_terrain_queries.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_terrain_scatter.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_terrain_trace.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_codecs.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_rows.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_handles.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_manifest.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_world_file.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_region_file.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_detached_file.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_save_recovery.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_save_plan.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_save_model.cpp"
        "${PROJECT_SOURCE_DIR}/tests/tiles_save_disk_model.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_metadata.cpp"
        "${PROJECT_SOURCE_DIR}/tests/tiles_region_rows.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_regions.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_format.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_coordinates.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_lattice.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_lowest.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_boxes.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_physics_rows.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_cells.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_mesh.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_ground_channels.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_catalog_channels.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_walk_channels.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_object_channels.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_cover.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_cover_channel.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_interiors.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_drawn.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_ground_ray.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_inventory.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_trace.cpp"
        "${PROJECT_SOURCE_DIR}/tests/tiles_format_replay.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_identity.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_contract.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_product_read.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_facts.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_handover_readers.cpp"
        "${PROJECT_SOURCE_DIR}/tests/tiles_world_replay.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_handover.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_handover_abi.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_publication.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_channels.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_cache.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_read.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_map.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_map_abi.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_movement.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_bake.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_rebake.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_path.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_path_wire.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_placement.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_walk_rows.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_walk.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_water_mask.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_water.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_geometry.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_solid.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_probe.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_plan.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_clearance_rules.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_clearance.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_catalog.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_schema.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_write.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_write_abi.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_wire.cpp")
    target_include_directories(khaoz_native_worlddata_tests PRIVATE
        "${PROJECT_SOURCE_DIR}/src" "${PROJECT_SOURCE_DIR}/include" "${CMAKE_CURRENT_SOURCE_DIR}/include")
    target_link_libraries(khaoz_native_worlddata_tests PRIVATE
        khaoz_native_doctest khaoz_native_warnings Threads::Threads)
    target_compile_options(khaoz_native_worlddata_tests PRIVATE ${worlddata_fp_options})
    if(MSVC)
        target_compile_options(khaoz_native_worlddata_tests PRIVATE /EHsc)
    endif()
    target_sources(khaoz_native_tests PRIVATE $<TARGET_OBJECTS:khaoz_native_worlddata_tests>)
    # Alternate decoder symbols keep the readback probes inside the test executable.
    add_library(khaoz_native_save_readback_test OBJECT tiles/save_plan.cpp)
    target_include_directories(khaoz_native_save_readback_test PRIVATE
        "${PROJECT_SOURCE_DIR}/src" "${PROJECT_SOURCE_DIR}/include" "${CMAKE_CURRENT_SOURCE_DIR}/include")
    target_link_libraries(khaoz_native_save_readback_test PRIVATE khaoz_native_warnings)
    target_compile_options(khaoz_native_save_readback_test PRIVATE ${worlddata_fp_options})
    if(MSVC)
        target_compile_options(khaoz_native_save_readback_test PRIVATE /EHsc)
    endif()
    target_compile_definitions(khaoz_native_save_readback_test PRIVATE
        prepare_version_save=prepare_save_with_readback_probe
        same_save_revision=probe_same_save_revision
        decode_region_body=probe_readback_region
        parse_manifest=probe_readback_manifest)
    target_sources(khaoz_native_tests PRIVATE $<TARGET_OBJECTS:khaoz_native_save_readback_test>)
    khaoz_add_doctest(worlddata.Store 28 --test-suite=worldstore)
    khaoz_add_doctest(worlddata.FolderRead 9 --test-suite=folder_read)
    if(WIN32)
        add_executable(khaoz_native_file_lock_child "${PROJECT_SOURCE_DIR}/tests/worlddata_file_lock_child.cpp")
        set_target_properties(khaoz_native_file_lock_child PROPERTIES RUNTIME_OUTPUT_DIRECTORY "${PROJECT_BINARY_DIR}")
        target_include_directories(khaoz_native_file_lock_child PRIVATE "${PROJECT_SOURCE_DIR}/src")
        target_link_libraries(khaoz_native_file_lock_child PRIVATE khaoz_native_objects khaoz_native_warnings)
        target_compile_options(khaoz_native_file_lock_child PRIVATE /EHsc)
        target_link_libraries(khaoz_native_tests PRIVATE advapi32)
        add_dependencies(khaoz_native_tests khaoz_native_file_lock_child)
        khaoz_add_doctest(worlddata.FileRead 6 --test-suite=file_read)
        khaoz_add_doctest(worlddata.FolderWrite 9 --test-suite=folder_write)
    else()
        khaoz_add_doctest(worlddata.FileRead 5 --test-suite=file_read)
        khaoz_add_doctest(worlddata.FolderWrite 13 --test-suite=folder_write)
    endif()
    khaoz_add_doctest(worlddata.Math 3 --test-suite=math)
    khaoz_add_doctest(worlddata.MapNumbers 4 --test-suite=map_numbers)
    khaoz_add_doctest(worlddata.MapWideNumbers 8 --test-suite=map_wide_numbers)
    set_tests_properties(worlddata.MapNumbers worlddata.MapWideNumbers PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    foreach(fixture numbers.tsv numbers-edges.tsv wide-rationals.tsv wide-rational-edges.tsv)
        configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/${fixture}"
                       "${PROJECT_BINARY_DIR}/fixtures/map/${fixture}" COPYONLY)
    endforeach()
    khaoz_add_doctest(worlddata.TilesCodecs 10 --test-suite=tiles_codecs)
    khaoz_add_doctest(worlddata.TilesRows 2 --test-suite=tiles_rows)
    file(GLOB_RECURSE tiles_fixtures CONFIGURE_DEPENDS
        RELATIVE "${PROJECT_SOURCE_DIR}/tests/fixtures/tiles" "${PROJECT_SOURCE_DIR}/tests/fixtures/tiles/*")
    foreach(fixture IN LISTS tiles_fixtures)
        configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/tiles/${fixture}"
                       "${PROJECT_BINARY_DIR}/fixtures/tiles/${fixture}" COPYONLY)
    endforeach()
    add_test(NAME worlddata.TilesTrace COMMAND "${CMAKE_COMMAND}"
        "-Dtest_executable=$<TARGET_FILE:khaoz_native_tests>"
        -P "${PROJECT_SOURCE_DIR}/tests/check-tiles-trace.cmake")
    set_tests_properties(worlddata.TilesRows worlddata.TilesTrace PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    khaoz_add_doctest(worlddata.TilesInventory 4 --test-suite=tiles_inventory)
    khaoz_add_doctest(worlddata.TilesCoordinates 2 --test-suite=tiles_coordinates)
    khaoz_add_doctest(worlddata.TilesLattice 3 --test-suite=tiles_lattice)
    khaoz_add_doctest(worlddata.TilesLowest 6 --test-suite=tiles_lowest)
    khaoz_add_doctest(worlddata.TilesBoxes 9 --test-suite=tiles_boxes)
    khaoz_add_doctest(worlddata.TilesPhysicsRows 4 --test-suite=tiles_physics_rows)
    khaoz_add_doctest(worlddata.TilesCells 6 --test-suite=tiles_cells)
    khaoz_add_doctest(worlddata.TilesMesh 3 --test-suite=tiles_mesh)
    khaoz_add_doctest(worlddata.TilesGroundChannels 4 --test-suite=tiles_ground_channels)
    khaoz_add_doctest(worlddata.TilesCatalogChannels 4 --test-suite=tiles_catalog_channels)
    khaoz_add_doctest(worlddata.TilesWalkChannels 4 --test-suite=tiles_walk_channels)
    khaoz_add_doctest(worlddata.TilesObjectChannels 4 --test-suite=tiles_object_channels)
    khaoz_add_doctest(worlddata.TilesCover 4 --test-suite=tiles_cover)
    khaoz_add_doctest(worlddata.TilesCoverChannel 8 --test-suite=tiles_cover_channel)
    khaoz_add_doctest(worlddata.TilesInteriors 11 --test-suite=tiles_interiors)
    khaoz_add_doctest(worlddata.TilesDrawn 4 --test-suite=tiles_drawn)
    khaoz_add_doctest(worlddata.TilesGroundRay 4 --test-suite=tiles_ground_ray)
    khaoz_add_doctest(worlddata.TilesHandles 6 --test-suite=tiles_handles)
    khaoz_add_doctest(worlddata.TilesManifest 3 --test-suite=tiles_manifest)
    khaoz_add_doctest(worlddata.TilesWorldFile 9 --test-suite=tiles_world_file)
    khaoz_add_doctest(worlddata.TilesRegionFile 12 --test-suite=tiles_region_file)
    khaoz_add_doctest(worlddata.TilesDetachedFile 5 --test-suite=tiles_detached_file)
    khaoz_add_doctest(worlddata.TilesSaveRecovery 5 --test-suite=tiles_save_recovery)
    khaoz_add_doctest(worlddata.TilesSavePlan 10 --test-suite=tiles_save_plan)
    khaoz_add_doctest(worlddata.TilesSaveCommit 3 --test-suite=tiles_save_commit)
    khaoz_add_doctest(worlddata.TilesSaveModel 10 --test-suite=tiles_save_model)
    add_executable(khaoz_native_save_kill_child "${PROJECT_SOURCE_DIR}/tests/tiles_save_kill_child.cpp")
    set_target_properties(khaoz_native_save_kill_child PROPERTIES RUNTIME_OUTPUT_DIRECTORY "${PROJECT_BINARY_DIR}")
    target_include_directories(khaoz_native_save_kill_child PRIVATE "${PROJECT_SOURCE_DIR}/src")
    target_link_libraries(khaoz_native_save_kill_child PRIVATE khaoz_native_objects khaoz_native_warnings)
    target_compile_options(khaoz_native_save_kill_child PRIVATE ${worlddata_fp_options})
    if(MSVC)
        target_compile_options(khaoz_native_save_kill_child PRIVATE /EHsc)
    endif()
    add_dependencies(khaoz_native_tests khaoz_native_save_kill_child)
    find_package(Python3 QUIET COMPONENTS Interpreter)
    if(Python3_Interpreter_FOUND)
        add_test(NAME worlddata.TilesSaveKills COMMAND "${Python3_EXECUTABLE}" -B
            "${PROJECT_SOURCE_DIR}/tests/test_tiles_save_kills.py" "$<TARGET_FILE:khaoz_native_save_kill_child>")
    else()
        add_test(NAME worlddata.TilesSaveKills COMMAND khaoz_native_save_kill_child)
    endif()
    set_tests_properties(worlddata.TilesSaveKills PROPERTIES SKIP_RETURN_CODE 77 TIMEOUT 180)
    khaoz_add_doctest(worlddata.TilesMetadata 3 --test-suite=tiles_metadata)
    khaoz_add_doctest(worlddata.TilesRegions 2 --test-suite=tiles_regions)
    khaoz_add_doctest(worlddata.TilesSchema 1 --test-suite=tiles_schema)
    khaoz_add_doctest(worlddata.TilesCatalog 2 --test-suite=tiles_catalog)
    khaoz_add_doctest(worlddata.TilesContract 6 --test-suite=tiles_contract)
    khaoz_add_doctest(worlddata.TilesIdentity 4 --test-suite=tiles_identity)
    khaoz_add_doctest(worlddata.TilesFormat 7 --test-suite=tiles_format)
    khaoz_add_doctest(worlddata.TilesWrite 12 --test-suite=tiles_write)
    khaoz_add_doctest(worlddata.TilesWriteAbi 10 --test-suite=tiles_write_abi)
    foreach(fixture prefab.json world/world.json world/regions/r_0_-1.json)
        configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/saved-worlds/small/${fixture}"
                       "${PROJECT_BINARY_DIR}/fixtures/saved-worlds/small/${fixture}" COPYONLY)
    endforeach()
    khaoz_add_doctest(worlddata.TilesProductRead 13 --test-suite=tiles_product_read)
    khaoz_add_doctest(worlddata.TilesFacts 10 --test-suite=tiles_facts)
    khaoz_add_doctest(worlddata.TilesHandoverReaders 5 --test-suite=tiles_handover_readers)
    khaoz_add_doctest(worlddata.TilesHandover 7 --test-suite=tiles_handover)
    khaoz_add_doctest(worlddata.TilesHandoverAbi 9 --test-suite=tiles_handover_abi)
    khaoz_add_doctest(worlddata.TilesPublication 9 --test-suite=tiles_publication)
    khaoz_add_doctest(worlddata.TilesChannels 4 --test-suite=tiles_channels)
    khaoz_add_doctest(worlddata.TilesCache 9 --test-suite=tiles_cache)
    khaoz_add_doctest(worlddata.TilesRead 1 --test-suite=tiles_read)
    khaoz_add_doctest(worlddata.TilesMap 7 --test-suite=tiles_map)
    khaoz_add_doctest(worlddata.TilesMapAbi 7 --test-suite=tiles_map_abi)
    khaoz_add_doctest(worlddata.TilesMovement 3 --test-suite=tiles_movement)
    khaoz_add_doctest(worlddata.TilesBake 7 --test-suite=tiles_bake)
    khaoz_add_doctest(worlddata.TilesRebake 5 --test-suite=tiles_rebake)
    khaoz_add_doctest(worlddata.TilesPath 6 --test-suite=tiles_path)
    khaoz_add_doctest(worlddata.TilesPathWire 5 --test-suite=tiles_path_wire)
    khaoz_add_doctest(worlddata.TilesPlacement 7 --test-suite=tiles_placement)
    khaoz_add_doctest(worlddata.TilesWalkRows 9 --test-suite=tiles_walk_rows)
    khaoz_add_doctest(worlddata.TilesWalk 2 --test-suite=tiles_walk)
    khaoz_add_doctest(worlddata.TilesWaterMask 3 --test-suite=tiles_water_mask)
    khaoz_add_doctest(worlddata.TilesWater 3 --test-suite=tiles_water)
    khaoz_add_doctest(worlddata.TilesGeometry 5 --test-suite=tiles_geometry)
    khaoz_add_doctest(worlddata.TilesSolid 4 --test-suite=tiles_solid)
    khaoz_add_doctest(worlddata.TilesProbe 2 --test-suite=tiles_probe)
    khaoz_add_doctest(worlddata.TilesPlan 7 --test-suite=tiles_plan)
    khaoz_add_doctest(worlddata.TilesClearanceRules 5 --test-suite=tiles_clearance_rules)
    khaoz_add_doctest(worlddata.TilesClearance 8 --test-suite=tiles_clearance)
    set_tests_properties(worlddata.TilesInventory worlddata.TilesContract worlddata.TilesIdentity worlddata.TilesFormat worlddata.TilesWriteAbi worlddata.TilesCatalog worlddata.TilesManifest worlddata.TilesMetadata worlddata.TilesRegions worlddata.TilesSchema worlddata.TilesProbe
                         PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    khaoz_add_doctest(worlddata.TilesWire 5 --test-suite=tiles_wire)

    add_executable(khaoz_native_tiles_layout_fixture "${PROJECT_SOURCE_DIR}/tests/tiles_layout_fixture.c")
    target_link_libraries(khaoz_native_tiles_layout_fixture PRIVATE khaoz_native khaoz_native_warnings)
    if(CMAKE_CXX_FLAGS MATCHES "(^| )-fsanitize=([^ ]*,)?undefined(,| |$)")
        set_property(TARGET khaoz_native_tiles_layout_fixture PROPERTY LINKER_LANGUAGE CXX)
    endif()
    set_target_properties(khaoz_native_tiles_layout_fixture PROPERTIES
        RUNTIME_OUTPUT_DIRECTORY "$<TARGET_FILE_DIR:khaoz_native>")
    add_test(NAME worlddata.TilesLayout COMMAND khaoz_native_tiles_layout_fixture)
    add_executable(khaoz_native_tiles_ordinal_fixture "${PROJECT_SOURCE_DIR}/tests/tiles_ordinal_fixture.cpp")
    target_include_directories(khaoz_native_tiles_ordinal_fixture PRIVATE "${PROJECT_SOURCE_DIR}/src")
    target_link_libraries(khaoz_native_tiles_ordinal_fixture PRIVATE khaoz_native_objects khaoz_native_warnings)
    target_compile_options(khaoz_native_tiles_ordinal_fixture PRIVATE ${worlddata_fp_options})
    if(MSVC)
        target_compile_options(khaoz_native_tiles_ordinal_fixture PRIVATE /EHsc)
    endif()
    set_target_properties(khaoz_native_tiles_ordinal_fixture PROPERTIES
        RUNTIME_OUTPUT_DIRECTORY "$<TARGET_FILE_DIR:khaoz_native>")

    add_executable(khaoz_native_tiles_channel_costs
        "${PROJECT_SOURCE_DIR}/tests/measure_tiles_channels.cpp" "${PROJECT_SOURCE_DIR}/tests/tiles_region_rows.cpp")
    target_include_directories(khaoz_native_tiles_channel_costs PRIVATE "${PROJECT_SOURCE_DIR}/src")
    target_link_libraries(khaoz_native_tiles_channel_costs PRIVATE
        khaoz_native_objects khaoz_native_warnings Threads::Threads)
    target_compile_options(khaoz_native_tiles_channel_costs PRIVATE ${worlddata_fp_options})
    if(MSVC)
        target_compile_options(khaoz_native_tiles_channel_costs PRIVATE /EHsc)
    endif()

    foreach(fixture numbers-float.txt numbers-double.txt number-read.txt member-read.txt strings.txt
                    canonical-compact.json canonical-indented.json)
        configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/json/${fixture}"
                       "${PROJECT_BINARY_DIR}/fixtures/json/${fixture}" COPYONLY)
    endforeach()
    khaoz_add_doctest(worlddata.Json 18 --test-suite=worlddata_json)
    khaoz_add_doctest(worlddata.TilesTextHash 2 --test-suite=tiles_text_hash)
    set_tests_properties(worlddata.Json PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")

    add_executable(khaoz_native_worldstore_layout_fixture "${PROJECT_SOURCE_DIR}/tests/worldstore_layout_fixture.c")
    target_link_libraries(khaoz_native_worldstore_layout_fixture PRIVATE khaoz_native khaoz_native_warnings)
    if(CMAKE_CXX_FLAGS MATCHES "(^| )-fsanitize=([^ ]*,)?undefined(,| |$)")
        set_property(TARGET khaoz_native_worldstore_layout_fixture PROPERTY LINKER_LANGUAGE CXX)
    endif()
    set_target_properties(khaoz_native_worldstore_layout_fixture PROPERTIES
        RUNTIME_OUTPUT_DIRECTORY "$<TARGET_FILE_DIR:khaoz_native>")
    add_test(NAME worlddata.Layout COMMAND khaoz_native_worldstore_layout_fixture)

    khaoz_add_doctest(worlddata.TerrainField 6 --test-suite=terrain_field)
    khaoz_add_doctest(worlddata.TerrainQueries 3 --test-suite=terrain_queries)
    khaoz_add_doctest(worlddata.TerrainScatter 3 --test-suite=terrain_scatter)
    foreach(fixture terrain.trace terrain.expected)
        configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/terrain/${fixture}"
                       "${PROJECT_BINARY_DIR}/fixtures/terrain/${fixture}" COPYONLY)
    endforeach()
    add_test(NAME worlddata.TerrainTrace COMMAND "${CMAKE_COMMAND}"
        "-Dtest_executable=$<TARGET_FILE:khaoz_native_tests>"
        -P "${PROJECT_SOURCE_DIR}/tests/check-terrain-trace.cmake")
    set_tests_properties(worlddata.TerrainTrace PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")

    add_executable(khaoz_native_tiles_catalog_failure_tests
        "${PROJECT_SOURCE_DIR}/tests/doctest_main.cpp" "${PROJECT_SOURCE_DIR}/tests/test_tiles_catalog_failure.cpp")
    target_include_directories(khaoz_native_tiles_catalog_failure_tests PRIVATE "${PROJECT_SOURCE_DIR}/src")
    target_link_libraries(khaoz_native_tiles_catalog_failure_tests PRIVATE
        khaoz_native_objects khaoz_native_doctest khaoz_native_warnings Threads::Threads)
    target_compile_options(khaoz_native_tiles_catalog_failure_tests PRIVATE ${worlddata_fp_options})
    if(MSVC)
        target_compile_options(khaoz_native_tiles_catalog_failure_tests PRIVATE /EHsc)
    endif()
    khaoz_add_doctest(worlddata.TilesCatalogFailure 5 TARGET khaoz_native_tiles_catalog_failure_tests
        --test-suite=tiles_catalog_failure)

    add_executable(khaoz_native_tiles_allocation_tests
        "${PROJECT_SOURCE_DIR}/tests/doctest_main.cpp" "${PROJECT_SOURCE_DIR}/tests/counted_allocations.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_allocations.cpp" "${PROJECT_SOURCE_DIR}/tests/test_tiles_flights.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_layer.cpp" "${PROJECT_SOURCE_DIR}/tests/test_tiles_layer_abi.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_rows_block.cpp" "${PROJECT_SOURCE_DIR}/tests/tiles_region_rows.cpp")
    target_include_directories(khaoz_native_tiles_allocation_tests PRIVATE "${PROJECT_SOURCE_DIR}/src")
    target_link_libraries(khaoz_native_tiles_allocation_tests PRIVATE
        khaoz_native_objects khaoz_native_doctest khaoz_native_warnings Threads::Threads)
    target_compile_options(khaoz_native_tiles_allocation_tests PRIVATE ${worlddata_fp_options})
    if(MSVC)
        target_compile_options(khaoz_native_tiles_allocation_tests PRIVATE /EHsc)
    endif()
    khaoz_add_doctest(worlddata.TilesAllocations 12 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=tiles_allocations)
    khaoz_add_doctest(worlddata.TilesFlights 15 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=tiles_flights)
    khaoz_add_doctest(worlddata.TilesLayer 10 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=tiles_layer)
    khaoz_add_doctest(worlddata.TilesLayerAbi 11 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=tiles_layer_abi)
    khaoz_add_doctest(worlddata.TilesRowsBlock 6 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=tiles_rows_block)

    add_executable(khaoz_native_terrain_chunk_tests
        "${PROJECT_SOURCE_DIR}/tests/doctest_main.cpp" "${PROJECT_SOURCE_DIR}/tests/test_terrain_chunk_samples.cpp")
    target_include_directories(khaoz_native_terrain_chunk_tests PRIVATE "${PROJECT_SOURCE_DIR}/src")
    target_link_libraries(khaoz_native_terrain_chunk_tests PRIVATE
        khaoz_native_objects khaoz_native_doctest khaoz_native_warnings Threads::Threads)
    target_compile_options(khaoz_native_terrain_chunk_tests PRIVATE ${worlddata_fp_options})
    if(MSVC)
        target_compile_options(khaoz_native_terrain_chunk_tests PRIVATE /EHsc)
    endif()
    khaoz_add_doctest(worlddata.TerrainChunkSamples 13 TARGET khaoz_native_terrain_chunk_tests
        --test-suite=terrain_chunk_samples)

    add_executable(khaoz_native_terrain_layout_fixture "${PROJECT_SOURCE_DIR}/tests/terrain_layout_fixture.c")
    target_link_libraries(khaoz_native_terrain_layout_fixture PRIVATE khaoz_native khaoz_native_warnings)
    if(CMAKE_CXX_FLAGS MATCHES "(^| )-fsanitize=([^ ]*,)?undefined(,| |$)")
        set_property(TARGET khaoz_native_terrain_layout_fixture PROPERTY LINKER_LANGUAGE CXX)
    endif()
    set_target_properties(khaoz_native_terrain_layout_fixture PROPERTIES
        RUNTIME_OUTPUT_DIRECTORY "$<TARGET_FILE_DIR:khaoz_native>")
    add_test(NAME worlddata.TerrainLayout COMMAND khaoz_native_terrain_layout_fixture)
endif()

add_subdirectory(math)
