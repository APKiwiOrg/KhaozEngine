add_library(khaoz_native_worlddata_objects OBJECT
    "${PROJECT_SOURCE_DIR}/src/abi/map_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/nav_blocks_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/map_window_tokens.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/nav_drop_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/nav_level_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/nav_map_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/nav_query_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/nav_route_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/nav_world_abi.cpp"
    nav/block.cpp
    nav/block_components.cpp
    nav/block_digest.cpp
    nav/block_reads.cpp
    nav/column_interest.cpp
    nav/descent_check.cpp
    nav/descent_cut.cpp
    nav/descent_file.cpp
    nav/descent_record.cpp
    nav/drop_read.cpp
    nav/endpoint_snap.cpp
    nav/exclusions.cpp
    nav/footprint.cpp
    nav/footprint_geometry.cpp
    nav/goal_blocks.cpp
    nav/goal_cells.cpp
    nav/leg_level.cpp
    nav/level_columns.cpp
    nav/level_heights.cpp
    nav/link_order.cpp
    nav/map.cpp
    nav/map_cut.cpp
    nav/map_ground.cpp
    nav/map_input.cpp
    nav/nav_retirement.cpp
    nav/old_block_tally.cpp
    nav/path_world.cpp
    nav/path_world_store.cpp
    nav/relied_blocks.cpp
    nav/rest_height.cpp
    nav/rest_spread.cpp
    nav/route_blocks.cpp
    nav/route_pull.cpp
    nav/route_query.cpp
    nav/search.cpp
    nav/search_bound.cpp
    nav/search_goal.cpp
    nav/search_topology.cpp
    nav/segment.cpp
    nav/sight_line.cpp
    nav/square_check.cpp
    nav/square_read.cpp
    nav/square_write.cpp
    nav/straightening.cpp
    nav/world_area.cpp
    nav/world_areas.cpp
    nav/world_budget.cpp
    nav/world_change.cpp
    nav/world_columns.cpp
    nav/world_ground.cpp
    nav/world_revisions.cpp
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
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_pick_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_handover_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_identity_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_lattice_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_layer_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_lowest_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_map_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_map_surface_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_path_batch_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_reach_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_live_map_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_mesh_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_movement_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_admission_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_path_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_physics_rows_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_collider_abi.cpp"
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
    json/json_writer.cpp
    json/utf16_text.cpp
    map/asset_graph.cpp
    map/asset_graph_check.cpp
    map/asset_manifest.cpp
    map/asset_manifest_json.cpp
    map/asset_reference.cpp
    map/asset_requests.cpp
    map/exact_affine.cpp
    map/exact_geometry.cpp
    map/exact_interval.cpp
    map/exact_value.cpp
    map/building_codec.cpp
    map/building_intent.cpp
    map/choice_values.cpp
    map/decoded_file.cpp
    map/embedded_patches.cpp
    map/foliage_json.cpp
    map/foliage_read.cpp
    map/foliage_read_layer.cpp
    map/foliage_storage.cpp
    map/foliage_validate.cpp
    map/foliage_write.cpp
    map/json_spans.cpp
    map/json_value.cpp
    map/lattice_values.cpp
    map/map_root.cpp
    map/map_tile_document.cpp
    map/map_tile_file.cpp
    map/map_json_syntax.cpp
    map/map_tile_read.cpp
    map/map_tile_validation.cpp
    map/map_tile_findings.cpp
    map/map_tile_hash.cpp
    map/map_tile_write.cpp
    map/map_tile_storage.cpp
    map/world_hash.cpp
    map/content_digest.cpp
    map/content_digest_file.cpp
    map/authored_identity.cpp
    map/ground_compile.cpp
    map/ground_lattice.cpp
    map/ground_legacy.cpp
    map/ground_query.cpp
    map/ground_surface.cpp
    map/ground_topology.cpp
    map/ground_vertices.cpp
    map/membership_bound_context.cpp
    map/membership_bounds.cpp
    map/membership_cell_index.cpp
    map/membership_cells.cpp
    map/membership_chain.cpp
    map/membership_cold_geometry.cpp
    map/membership_cold_input.cpp
    map/membership_cold_query.cpp
    map/membership_cold_view.cpp
    map/membership_view_cache.cpp
    map/membership_coordinates.cpp
    map/membership_demands.cpp
    map/membership_observer.cpp
    map/membership_observer_input.cpp
    map/membership_occupied.cpp
    map/membership_openings.cpp
    map/membership_patch_geometry.cpp
    map/membership_polygon.cpp
    map/membership_portal.cpp
    map/membership_preflight.cpp
    map/membership_prepared_view.cpp
    map/roof_evaluation.cpp
    map/placement_cells.cpp
    map/placement_routing.cpp
    map/placement_render_rows.cpp
    map/placement_roofs.cpp
    map/placement_row_stamps.cpp
    map/window_placements.cpp
    map/roof_intent.cpp
    map/roof_intent_index.cpp
    map/membership_prism.cpp
    map/membership_prism_preflight.cpp
    map/membership_record_index.cpp
    map/membership_ring.cpp
    map/membership_space_index.cpp
    map/membership_triangle.cpp
    map/space_effective_view.cpp
    map/space_geometry.cpp
    map/space_links.cpp
    map/space_lower_cell.cpp
    map/space_refusal.cpp
    map/member_check.cpp
    map/member_name.cpp
    map/normal_form.cpp
    map/numeric_id_value.cpp
    map/patch_local_findings.cpp
    map/patch_read_records.cpp
    map/patch_read_support.cpp
    map/patch_read_surface.cpp
    map/patch_read_water.cpp
    map/patch_write_records.cpp
    map/patch_write_surface.cpp
    map/plant_cell_cache.cpp
    map/plant_cell_proof.cpp
    map/plant_clearance.cpp
    map/plant_ground.cpp
    map/plant_instances.cpp
    map/plant_normals.cpp
    map/plant_paint.cpp
    map/plant_world_paint.cpp
    map/plant_pose_geometry.cpp
    map/plant_raster.cpp
    map/plant_scan.cpp
    map/plant_space.cpp
    map/paint_clip.cpp
    map/prism_coverage.cpp
    map/prism_coverage_bound.cpp
    map/prism_coverage_domain.cpp
    map/prism_coverage_geometry.cpp
    map/prism_coverage_fragments.cpp
    map/prism_peer_ancestors.cpp
    map/prism_coverage_partition.cpp
    map/prism_coverage_refinement.cpp
    map/paint_regions.cpp
    map/paint_sources.cpp
    map/paint_target_cells.cpp
    map/prefab_asset.cpp
    map/support_payload.cpp
    map/typed_payload.cpp
    map/posed_surface.cpp
    map/posed_surface_height.cpp
    map/prefab_child_codec.cpp
    map/prefab_input.cpp
    map/prefab_override_codec.cpp
    map/prefab_set.cpp
    map/prefab_value_codec.cpp
    map/resource_pose.cpp
    map/resource_transforms.cpp
    map/root_block.cpp
    map/root_digest.cpp
    map/root_manifest.cpp
    map/root_surfaces.cpp
    map/root_table.cpp
    map/string_enum.cpp
    map/support_reach.cpp
    map/support_recipe_block.cpp
    map/support_selection.cpp
    map/water_block.cpp
    map/water_block_write.cpp
    map/resident_pages.cpp
    map/resident_records.cpp
    map/floor_places.cpp map/surface_incidence.cpp
    map/surface_manifest_overlap.cpp
    map/surface_page_json.cpp
    map/surface_page_lookup.cpp
    map/surface_pages.cpp
    map/generation_files.cpp
    map/generation_identity.cpp
    map/open_map.cpp
    map/refusal_record.cpp
    map/paint_window_search.cpp
    map/surface_ranges.cpp
    map/surface_scope.cpp
    map/surface_finding.cpp map/surface_session.cpp
    map/surface_storage.cpp
    map/surface_storage_index.cpp
    map/terrain_overrides_value.cpp
    map/typed_value.cpp
    map/water_aperture.cpp
    map/water_body.cpp
    map/water_body_digest.cpp
    map/water_bound_chunks.cpp
    map/water_bound_plan.cpp
    map/water_bound_read.cpp
    map/water_bound_source.cpp
    map/water_bounds_index.cpp
    map/water_bounds_sweep.cpp
    map/water_cell_rounding.cpp
    map/water_cell_plan.cpp
    map/water_cell_leaf.cpp
    map/water_cell_schedule.cpp
    map/water_cell_union.cpp
    map/water_cell_storage.cpp
    map/water_cell_publish.cpp
    map/water_resource_cell.cpp
    map/water_scope_witness.cpp
    map/water_scoped.cpp
    map/water_query.cpp
    map/water_query_index.cpp
    map/water_query_inventory.cpp
    map/water_column.cpp
    map/water_query_prepare.cpp
    map/water_connectivity.cpp
    map/water_containment.cpp
    map/water_domain.cpp
    map/water_domain_overlap.cpp
    map/water_ears.cpp
    map/water_exact.cpp
    map/water_footprint_rows.cpp
    map/water_footprints.cpp
    map/water_occupied.cpp
    map/water_occupied_geometry.cpp
    map/water_occupied_regions.cpp
    map/water_occupied_rooms.cpp
    map/water_opening.cpp
    map/water_polygon.cpp
    map/water_rational_text.cpp
    map/water_refinement.cpp
    map/water_region_builder.cpp
    map/water_region_cells.cpp
    map/water_region_sweep.cpp
    map/water_region_triangles.cpp
    map/water_work.cpp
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
    tiles/collider_rows.cpp
    tiles/ground_snapshot.cpp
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
    tiles/pick_cut.cpp
    tiles/pick_inputs.cpp
    tiles/pick_surface.cpp
    tiles/pick_objects.cpp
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
    tiles/live_map.cpp
    tiles/movement.cpp
    tiles/pathfinder.cpp
    tiles/reach.cpp
    tiles/placement.cpp
    tiles/walk_rows.cpp
    tiles/walk_queries.cpp
    tiles/water_mask.cpp
    tiles/water_bodies.cpp
    tiles/map_surface.cpp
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
target_sources(khaoz_native_objects INTERFACE $<TARGET_OBJECTS:khaoz_native_worlddata_objects>)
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
set_property(SOURCE "${PROJECT_SOURCE_DIR}/src/abi/nav_blocks_abi.cpp" "${PROJECT_SOURCE_DIR}/src/abi/nav_drop_abi.cpp" "${PROJECT_SOURCE_DIR}/src/abi/nav_level_abi.cpp" "${PROJECT_SOURCE_DIR}/src/abi/nav_map_abi.cpp" "${PROJECT_SOURCE_DIR}/src/abi/nav_query_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/nav_route_abi.cpp" "${PROJECT_SOURCE_DIR}/src/abi/nav_world_abi.cpp"
    map/asset_graph.cpp map/asset_manifest.cpp map/authored_identity.cpp map/building_intent.cpp map/content_digest.cpp map/exact_affine.cpp
    map/exact_geometry.cpp map/exact_interval.cpp map/exact_value.cpp map/foliage_read.cpp map/generation_identity.cpp map/ground_compile.cpp
    map/ground_lattice.cpp map/ground_legacy.cpp map/ground_query.cpp map/ground_vertices.cpp map/map_root.cpp
    map/map_tile_document.cpp map/map_tile_file.cpp map/map_tile_hash.cpp map/map_tile_validation.cpp
    map/membership_bound_context.cpp map/membership_cold_query.cpp map/membership_observer.cpp
    map/paint_regions.cpp map/prefab_asset.cpp map/support_payload.cpp map/typed_payload.cpp map/membership_prepared_view.cpp
    map/prefab_set.cpp map/resource_transforms.cpp map/roof_evaluation.cpp map/placement_cells.cpp map/support_selection.cpp
    map/placement_render_rows.cpp map/placement_row_stamps.cpp
    map/surface_scope.cpp map/water_block.cpp map/wide_integer.cpp map/wide_rational_float.cpp
    "${PROJECT_SOURCE_DIR}/src/abi/map_abi.cpp" map/membership_demands.cpp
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
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_pick_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_handover_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_identity_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_lattice_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_layer_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_lowest_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_map_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_map_surface_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_mesh_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_movement_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_admission_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_path_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_physics_rows_abi.cpp"
    "${PROJECT_SOURCE_DIR}/src/abi/tiles_collider_abi.cpp"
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
    json/json_writer.cpp terrain/chunk_samples.cpp
    tiles/ground_height.cpp
    tiles/save_transaction.cpp
    tiles/ground_lattice.cpp
    tiles/lowest_corner.cpp
    tiles/collision_boxes.cpp
    tiles/physics_rows.cpp
    tiles/collider_rows.cpp
    tiles/ground_snapshot.cpp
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
    tiles/pick_cut.cpp
    tiles/pick_surface.cpp
    tiles/pick_objects.cpp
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
    tiles/map_surface.cpp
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
    "${PROJECT_SOURCE_DIR}/tests/test_tiles_pick.cpp"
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
    "${PROJECT_SOURCE_DIR}/tests/test_map_root.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_map_prefab_blocks.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_map_water.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_map_tile_trace.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_map_foliage.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_map_plant_allocations.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_map_space_allocations.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_map_allocation_sweeps.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_map_interruptions.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_map_space_primitives.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_map_prepared_space.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_map_rings.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_map_space_growth.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_map_space_refusals.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_map_support_reach.cpp"
    "${PROJECT_SOURCE_DIR}/tests/map_prepared_space_fixture.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_map_space_observations.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_map_roofs.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_map_intervals.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_map_bounded.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_map_resource_pose.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_map_posed_surface.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_map_ground.cpp" "${PROJECT_SOURCE_DIR}/tests/map_ground_trace_points.cpp"
    "${PROJECT_SOURCE_DIR}/tests/map_ground_trace_frames.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_map_plant_cell_proof.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_map_plant_cell_edges.cpp"
    "${PROJECT_SOURCE_DIR}/tests/test_map_plants.cpp" "${PROJECT_SOURCE_DIR}/tests/map_plant_scan_case.cpp"
    "${PROJECT_SOURCE_DIR}/tests/map_plant_ground_case.cpp"
    "${PROJECT_SOURCE_DIR}/tests/map_plant_clearance_case.cpp"
    "${PROJECT_SOURCE_DIR}/tests/map_plant_instance_case.cpp"
    APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})

set(worlddata_vendor "${PROJECT_SOURCE_DIR}/third_party")
target_include_directories(khaoz_native_worlddata_objects SYSTEM PRIVATE "${worlddata_vendor}/fast_float/include")
target_link_libraries(khaoz_native_worlddata_objects PRIVATE khaoz_yyjson)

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

set_property(SOURCE map/water_cell_plan.cpp map/water_cell_leaf.cpp map/water_cell_schedule.cpp map/water_scoped.cpp map/water_query.cpp
    APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})
if(BUILD_TESTING)
    # The managed tests start this one, so it stays when the other tests of this folder are left out.
    add_executable(khaoz_native_tiles_ordinal_fixture "${PROJECT_SOURCE_DIR}/tests/tiles_ordinal_fixture.cpp")
    target_include_directories(khaoz_native_tiles_ordinal_fixture PRIVATE "${PROJECT_SOURCE_DIR}/src")
    target_link_libraries(khaoz_native_tiles_ordinal_fixture PRIVATE khaoz_native_objects khaoz_native_warnings)
    target_compile_options(khaoz_native_tiles_ordinal_fixture PRIVATE ${worlddata_fp_options})
    if(MSVC)
        target_compile_options(khaoz_native_tiles_ordinal_fixture PRIVATE /EHsc)
    endif()
    set_target_properties(khaoz_native_tiles_ordinal_fixture PROPERTIES
        RUNTIME_OUTPUT_DIRECTORY "$<TARGET_FILE_DIR:khaoz_native>")
endif()

option(KHAOZ_NATIVE_WORLDDATA_TESTS "Build the native tests of the worlddata domain" ON)
if(NOT KHAOZ_NATIVE_WORLDDATA_TESTS)
    set(BUILD_TESTING OFF)
endif()

if(BUILD_TESTING)
    add_library(khaoz_native_worlddata_tests OBJECT
        "${PROJECT_SOURCE_DIR}/tests/test_nav_answers_diagnostic.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_nav_descents.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_nav_map.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_nav_corpus.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_nav_grids.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_nav_pieces.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_nav_pieces_corpus.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_nav_pieces_diagnostic.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_nav_queries.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_nav_route.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_nav_route_corpus.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_nav_route_diagnostic.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_nav_search.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_nav_search_corpus.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_nav_search_diagnostic.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_nav_search_prices.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_nav_square_file.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_nav_world.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_nav_world_budget.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_nav_world_diagnostic.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_nav_world_drop.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_nav_world_handles.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_nav_world_level_blocks.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_nav_world_level_cases.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_nav_world_level_fields.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_nav_world_level_follow.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_nav_world_levels.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_nav_world_levels_corpus.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_nav_world_levels_diagnostic.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_nav_world_rest.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_nav_world_route.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_nav_world_unload.cpp"
        "${PROJECT_SOURCE_DIR}/tests/nav_answer_judge.cpp"
        "${PROJECT_SOURCE_DIR}/tests/nav_corpus_reader.cpp"
        "${PROJECT_SOURCE_DIR}/tests/nav_piece_judge.cpp"
        "${PROJECT_SOURCE_DIR}/tests/nav_slope_records.cpp"
        "${PROJECT_SOURCE_DIR}/tests/nav_world_calls.cpp"
        "${PROJECT_SOURCE_DIR}/tests/nav_world_judge.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_numbers.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_pages.cpp"
        "${PROJECT_SOURCE_DIR}/tests/map_page_trace.cpp"
        "${PROJECT_SOURCE_DIR}/tests/map_page_rich.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_intervals.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_bounded.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_refusal.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_json_spans.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_root.cpp"
        "${PROJECT_SOURCE_DIR}/tests/map_root_trace.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_foliage.cpp"
        "${PROJECT_SOURCE_DIR}/tests/map_foliage_cases.cpp"
        "${PROJECT_SOURCE_DIR}/tests/map_foliage_rich.cpp"
        "${PROJECT_SOURCE_DIR}/tests/map_root_grammar.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_patch.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_patch_trace.cpp"
        "${PROJECT_SOURCE_DIR}/tests/map_patch_trace_inputs.cpp"
        "${PROJECT_SOURCE_DIR}/tests/map_patch_trace_row.cpp"
        "${PROJECT_SOURCE_DIR}/tests/map_patch_rich.cpp"
        "${PROJECT_SOURCE_DIR}/tests/map_json_damage.cpp"
        "${PROJECT_SOURCE_DIR}/tests/map_water_cases.cpp"
        "${PROJECT_SOURCE_DIR}/tests/map_prefab_cases.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_prefab_blocks.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_prefab_capacity.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_paint_regions.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_asset_requests.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_asset_trace.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_payload_trace.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_water.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_tile.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_tile_hash.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_tile_content_digest.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_tile_authored_identity.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_tile_trace.cpp"
        "${PROJECT_SOURCE_DIR}/tests/map_tile_cases.cpp"
        "${PROJECT_SOURCE_DIR}/tests/map_tile_wide_cases.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_tile_wide_trace.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_tile_storage.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_abi.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_open.cpp"
        "${PROJECT_SOURCE_DIR}/tests/map_session_folder.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_generation_identity.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_session.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_cell_blocks.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_bound_slots.cpp"

        "${PROJECT_SOURCE_DIR}/tests/test_map_tile_world_hash.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_tile_validation.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_ground.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_resource_pose.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_posed_surface.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_space_primitives.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_prepared_space.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_rings.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_space_growth.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_space_refusals.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_support_reach.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_space_observations.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_roofs.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_placement_cells.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_placement_routing.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_placement_rows.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_placement_window.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_plants.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_plant_cell_proof.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_plant_cell_edges.cpp"
        "${PROJECT_SOURCE_DIR}/tests/map_plant_scan_case.cpp"
        "${PROJECT_SOURCE_DIR}/tests/map_plant_ground_case.cpp"
        "${PROJECT_SOURCE_DIR}/tests/map_plant_clearance_case.cpp"
        "${PROJECT_SOURCE_DIR}/tests/map_plant_instance_case.cpp"
        "${PROJECT_SOURCE_DIR}/tests/map_plant_reviewed_case.cpp"
        "${PROJECT_SOURCE_DIR}/tests/map_prepared_space_fixture.cpp"
        "${PROJECT_SOURCE_DIR}/tests/map_ground_trace_case.cpp"
        "${PROJECT_SOURCE_DIR}/tests/map_ground_trace_row.cpp"
        "${PROJECT_SOURCE_DIR}/tests/map_ground_trace_points.cpp"
        "${PROJECT_SOURCE_DIR}/tests/map_ground_trace_frames.cpp"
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
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_colliders.cpp"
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
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_pick.cpp"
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
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_live_map.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_reach.cpp"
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
    target_sources(khaoz_native_worlddata_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_room_doors.cpp")
    set_property(SOURCE "${PROJECT_SOURCE_DIR}/tests/test_map_room_doors.cpp" APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})
    target_sources(khaoz_native_worlddata_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_room_bytes.cpp")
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
    if(WIN32)
        add_executable(khaoz_native_file_lock_child "${PROJECT_SOURCE_DIR}/tests/worlddata_file_lock_child.cpp")
        set_target_properties(khaoz_native_file_lock_child PROPERTIES RUNTIME_OUTPUT_DIRECTORY "${PROJECT_BINARY_DIR}")
        target_include_directories(khaoz_native_file_lock_child PRIVATE "${PROJECT_SOURCE_DIR}/src")
        target_link_libraries(khaoz_native_file_lock_child PRIVATE khaoz_native_objects khaoz_native_warnings)
        target_compile_options(khaoz_native_file_lock_child PRIVATE /EHsc)
        target_link_libraries(khaoz_native_tests PRIVATE advapi32)
        add_dependencies(khaoz_native_tests khaoz_native_file_lock_child)
        khaoz_add_doctest(worlddata.FileRead 6 --test-suite=file_read)
        khaoz_add_doctest(worlddata.FolderRead 10 --test-suite=folder_read)
        khaoz_add_doctest(worlddata.FolderWrite 9 --test-suite=folder_write)
    else()
        khaoz_add_doctest(worlddata.FileRead 5 --test-suite=file_read)
        khaoz_add_doctest(worlddata.FolderRead 11 --test-suite=folder_read)
        khaoz_add_doctest(worlddata.FolderWrite 14 --test-suite=folder_write)
    endif()
    khaoz_add_doctest(worlddata.Math 3 --test-suite=math)
    khaoz_add_doctest(worlddata.MapGround 5 --test-suite=map_ground)
    khaoz_add_doctest(worlddata.MapResourcePose 4 --test-suite=map_resource_pose)
    khaoz_add_doctest(worlddata.MapPaintRegions 3 --test-suite=map_paint_regions)
    khaoz_add_doctest(worlddata.MapPosedSurface 3 --test-suite=map_posed_surface)
    khaoz_add_doctest(worlddata.MapSpaces 17 --test-suite=map_spaces)
    khaoz_add_doctest(worlddata.MapSpaceGrowth 14 --test-suite=map_space_growth)
    khaoz_add_doctest(worlddata.MapRoomDoors 4 --test-suite=map_room_doors)
    khaoz_add_doctest(worlddata.MapSupportReach 2 --test-suite=map_support_reach)
    configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/prism-fragment-work.tsv"
                   "${PROJECT_BINARY_DIR}/fixtures/map/prism-fragment-work.tsv" COPYONLY)
    foreach(fixture prism-intersection-work.tsv prism-difference-work.tsv prism-peer-work.tsv)
        configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/${fixture}"
                       "${PROJECT_BINARY_DIR}/fixtures/map/${fixture}" COPYONLY)
    endforeach()
    khaoz_add_doctest(worlddata.MapRoofs 20 --test-suite=map_roofs)
    khaoz_add_doctest(worlddata.MapPlacementCells 1 --test-suite=map_placement_cells)
    khaoz_add_doctest(worlddata.MapPlacementRouting 1 --test-suite=map_placement_routing)
    khaoz_add_doctest(worlddata.MapPlacementRows 2 --test-suite=map_placement_rows)
    khaoz_add_doctest(worlddata.MapPlants 23 --test-suite=map_plants)
    khaoz_add_doctest(worlddata.MapPatch 11 --test-suite=map_patch)
    khaoz_add_doctest(worlddata.MapRefusals 6 --test-suite=map_refusals)
    khaoz_add_doctest(worlddata.MapPages 12 --test-suite=map_pages)
    khaoz_add_doctest(worlddata.NavDescents 11 --test-suite=nav_descents)
    khaoz_add_doctest(worlddata.NavMap 2 --test-suite=nav_map)
    khaoz_add_doctest(worlddata.NavCorpus 1 --test-suite=nav_corpus)
    khaoz_add_doctest(worlddata.NavGrids 23 --test-suite=nav_grids)
    khaoz_add_doctest(worlddata.NavPieces 11 --test-suite=nav_pieces)
    khaoz_add_doctest(worlddata.NavPiecesCorpus 1 --test-suite=nav_pieces_corpus)
    khaoz_add_doctest(worlddata.NavQueries 12 --test-suite=nav_queries)
    khaoz_add_doctest(worlddata.NavSearch 10 --test-suite=nav_search)
    khaoz_add_doctest(worlddata.NavSearchCorpus 1 --test-suite=nav_search_corpus)
    khaoz_add_doctest(worlddata.NavSearchPrices 3 --test-suite=nav_search_prices)
    khaoz_add_doctest(worlddata.NavRoute 12 --test-suite=nav_route)
    khaoz_add_doctest(worlddata.NavRouteCorpus 1 --test-suite=nav_route_corpus)
    khaoz_add_doctest(worlddata.NavSquareFile 6 --test-suite=nav_square_file)
    khaoz_add_doctest(worlddata.NavWorld 35 --test-suite=nav_world)
    khaoz_add_doctest(worlddata.NavWorldBudget 5 --test-suite=nav_world_budget)
    khaoz_add_doctest(worlddata.NavWorldDrop 5 --test-suite=nav_world_drop)
    khaoz_add_doctest(worlddata.NavWorldHandles 17 --test-suite=nav_world_handles)
    khaoz_add_doctest(worlddata.NavWorldUnload 1 --test-suite=nav_world_unload)
    khaoz_add_doctest(worlddata.NavWorldEnd 1 --test-suite=nav_world_end)
    set_tests_properties(worlddata.NavWorldUnload worlddata.NavWorldEnd PROPERTIES
        ENVIRONMENT "KHAOZ_NAV_TEST_LIBRARY=$<TARGET_FILE:khaoz_native>" TIMEOUT 30)
    # Each load of a library with its own libstdc++ takes a pool for exceptions that no unload gives back:
    # https://gcc.gnu.org/onlinedocs/libstdc++/manual/using_exceptions.html
    set_property(TEST worlddata.NavWorldUnload APPEND PROPERTY
        ENVIRONMENT "GLIBCXX_TUNABLES=glibcxx.eh_pool.obj_count=0")
    if(CMAKE_DL_LIBS)
        target_link_libraries(khaoz_native_tests PRIVATE ${CMAKE_DL_LIBS})
    endif()
    khaoz_add_doctest(worlddata.NavWorldLevelFields 1 --test-suite=nav_world_level_fields)
    khaoz_add_doctest(worlddata.NavWorldLevels 20 --test-suite=nav_world_levels)
    khaoz_add_doctest(worlddata.NavWorldLevelsCorpus 1 --test-suite=nav_world_levels_corpus)
    khaoz_add_doctest(worlddata.NavWorldRest 8 --test-suite=nav_world_rest)
    khaoz_add_doctest(worlddata.NavWorldRoute 12 --test-suite=nav_world_route)
    set_tests_properties(worlddata.NavCorpus worlddata.NavPiecesCorpus worlddata.NavSearchCorpus worlddata.NavRouteCorpus
        worlddata.NavWorldLevelsCorpus PROPERTIES
        WORKING_DIRECTORY "${PROJECT_SOURCE_DIR}/../KhaozEngine.Movement.Tests/GroundCorpus/Sets")
    khaoz_add_doctest(worlddata.MapJsonSpans 5 --test-suite=map_json_spans)
    khaoz_add_doctest(worlddata.MapRoot 7 --test-suite=map_root)
    khaoz_add_doctest(worlddata.MapPrefabBlocks 9 --test-suite=map_prefab_blocks)
    khaoz_add_doctest(worlddata.MapAssetGraph 5 --test-suite=map_asset_graph)
    khaoz_add_doctest(worlddata.MapPayloads 1 --test-suite=map_payloads)
    khaoz_add_doctest(worlddata.MapWater 2 --test-suite=map_water)
    target_sources(khaoz_native_worlddata_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_water_work.cpp")
    khaoz_add_doctest(worlddata.MapWaterWork 1 --test-suite=map_water_work)
    configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/water-work.tsv"
                   "${PROJECT_BINARY_DIR}/fixtures/map/water-work.tsv" COPYONLY)
    set_tests_properties(worlddata.MapWaterWork PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    target_sources(khaoz_native_worlddata_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_water_polygon.cpp")
    khaoz_add_doctest(worlddata.MapWaterPolygon 1 --test-suite=map_water_polygon)
    set_property(SOURCE "${PROJECT_SOURCE_DIR}/tests/test_map_water_polygon.cpp"
        APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})
    configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/water-polygons.tsv"
                   "${PROJECT_BINARY_DIR}/fixtures/map/water-polygons.tsv" COPYONLY)
    set_tests_properties(worlddata.MapWaterPolygon PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    target_sources(khaoz_native_worlddata_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_water_domain.cpp")
    khaoz_add_doctest(worlddata.MapWaterDomain 2 --test-suite=map_water_domain)
    configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/water-domains.tsv"
                   "${PROJECT_BINARY_DIR}/fixtures/map/water-domains.tsv" COPYONLY)
    configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/water-footprint-work.tsv"
                   "${PROJECT_BINARY_DIR}/fixtures/map/water-footprint-work.tsv" COPYONLY)
    set_property(SOURCE "${PROJECT_SOURCE_DIR}/tests/test_map_water_domain.cpp"
        APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})
    set_tests_properties(worlddata.MapWaterDomain PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    target_sources(khaoz_native_worlddata_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_water_footprints.cpp")
    khaoz_add_doctest(worlddata.MapWaterFootprints 1 --test-suite=map_water_footprints)
    configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/water-footprints.tsv"
                   "${PROJECT_BINARY_DIR}/fixtures/map/water-footprints.tsv" COPYONLY)
    set_tests_properties(worlddata.MapWaterFootprints PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    target_sources(khaoz_native_worlddata_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_water_connectivity.cpp")
    khaoz_add_doctest(worlddata.MapWaterConnectivity 1 --test-suite=map_water_connectivity)
    configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/water-connectivity.tsv"
                   "${PROJECT_BINARY_DIR}/fixtures/map/water-connectivity.tsv" COPYONLY)
    set_property(SOURCE "${PROJECT_SOURCE_DIR}/tests/test_map_water_connectivity.cpp"
        APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})
    set_tests_properties(worlddata.MapWaterConnectivity PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    target_sources(khaoz_native_worlddata_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_water_refinement.cpp")
    khaoz_add_doctest(worlddata.MapWaterRefinement 1 --test-suite=map_water_refinement)
    configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/water-refinement.tsv"
                   "${PROJECT_BINARY_DIR}/fixtures/map/water-refinement.tsv" COPYONLY)
    set_tests_properties(worlddata.MapWaterRefinement PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    target_sources(khaoz_native_worlddata_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_water_bound_source.cpp")
    khaoz_add_doctest(worlddata.MapWaterBoundSource 1 --test-suite=map_water_bound_source)
    configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/water-bound-source.tsv"
                   "${PROJECT_BINARY_DIR}/fixtures/map/water-bound-source.tsv" COPYONLY)
    set_property(SOURCE "${PROJECT_SOURCE_DIR}/tests/test_map_water_bound_source.cpp"
        APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})
    set_tests_properties(worlddata.MapWaterBoundSource PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    target_sources(khaoz_native_worlddata_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_water_occupied.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_occupied_room_limit.cpp")
    khaoz_add_doctest(worlddata.MapWaterOccupied 2 --test-suite=map_water_occupied)
    configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/water-occupied.tsv"
                   "${PROJECT_BINARY_DIR}/fixtures/map/water-occupied.tsv" COPYONLY)
    set_property(SOURCE "${PROJECT_SOURCE_DIR}/tests/test_map_water_occupied.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_occupied_room_limit.cpp"
        APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})
    set_tests_properties(worlddata.MapWaterOccupied PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    target_sources(khaoz_native_worlddata_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_water_body.cpp")
    khaoz_add_doctest(worlddata.MapWaterBody 1 --test-suite=map_water_body)
    configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/water-body-compile.tsv"
                   "${PROJECT_BINARY_DIR}/fixtures/map/water-body-compile.tsv" COPYONLY)
    target_sources(khaoz_native_worlddata_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_water_cell_leaves.cpp")
    set_property(SOURCE "${PROJECT_SOURCE_DIR}/tests/test_map_water_cell_leaves.cpp"
        APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})
    configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/water-cell-leaves.tsv"
                   "${PROJECT_BINARY_DIR}/fixtures/map/water-cell-leaves.tsv" COPYONLY)
    target_sources(khaoz_native_worlddata_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_water_dependency_store.cpp")
    set_property(SOURCE "${PROJECT_SOURCE_DIR}/tests/test_map_water_dependency_store.cpp"
        APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})
    foreach(fixture water-dependency-scenarios.tsv water-dependency-files.json water-dependency-public.tsv)
        configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/${fixture}"
                       "${PROJECT_BINARY_DIR}/fixtures/map/${fixture}" COPYONLY)
    endforeach()
    khaoz_add_doctest(worlddata.MapWaterDependencies 1 --test-suite=map_water_dependencies)
    set_tests_properties(worlddata.MapWaterDependencies PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    khaoz_add_doctest(worlddata.MapWaterDependencySeeds 1 TARGET khaoz_native_map_seed_tests
        --test-suite=map_water_dependency_seeds)
    set_tests_properties(worlddata.MapWaterDependencySeeds PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    target_sources(khaoz_native_worlddata_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_water_cell_union.cpp")
    set_property(SOURCE "${PROJECT_SOURCE_DIR}/tests/test_map_water_cell_union.cpp"
        APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})
    foreach(fixture water-cell-union.tsv water-scoped-cells.tsv water-scoped-generated.tsv water-scoped-files.json water-query.tsv water-query-shaped.tsv water-query-refusals.tsv water-query-order.tsv water-query-receipts.tsv water-query-shaped-receipts.tsv water-scoped-receipts.tsv water-scoped-generated-receipts.tsv water-scoped-missing-dependency.json)
        configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/${fixture}"
                       "${PROJECT_BINARY_DIR}/fixtures/map/${fixture}" COPYONLY)
    endforeach()
    target_sources(khaoz_native_worlddata_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_water_scoped.cpp")
    set_property(SOURCE "${PROJECT_SOURCE_DIR}/tests/test_map_water_scoped.cpp"
        APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})
    target_sources(khaoz_native_worlddata_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_water_scoped_refusals.cpp")
    khaoz_add_doctest(worlddata.MapWaterScopedRefusals 1 --test-suite=map_water_scoped_refusals)
    set_tests_properties(worlddata.MapWaterScopedRefusals PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    khaoz_add_doctest(worlddata.MapWaterScopedOwnership 1 --test-suite=map_water_scoped_ownership)
    set_tests_properties(worlddata.MapWaterScopedOwnership PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    khaoz_add_doctest(worlddata.MapWaterScopedSeeds 2 TARGET khaoz_native_map_seed_tests
        --test-suite=map_water_scoped_seeds)
    set_tests_properties(worlddata.MapWaterScopedSeeds PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    target_sources(khaoz_native_worlddata_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_water_query.cpp")
    set_property(SOURCE "${PROJECT_SOURCE_DIR}/tests/test_map_water_query.cpp"
        APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})
    khaoz_add_doctest(worlddata.MapWaterQueryFindings 1 --test-suite=map_water_query_findings)
    set_tests_properties(worlddata.MapWaterQueryFindings PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    khaoz_add_doctest(worlddata.MapWaterQueryAdmissionSeeds 1 TARGET khaoz_native_map_seed_tests
        --test-suite=map_water_query_admission_seeds)
    set_tests_properties(worlddata.MapWaterQueryAdmissionSeeds PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    khaoz_add_doctest(worlddata.MapWaterQuerySeeds 2 TARGET khaoz_native_map_seed_tests
        --test-suite=map_water_query_seeds)
    set_tests_properties(worlddata.MapWaterQuerySeeds PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    khaoz_add_doctest(worlddata.MapWaterCellUnion 1 --test-suite=map_water_cell_union)
    set_tests_properties(worlddata.MapWaterCellUnion PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    khaoz_add_doctest(worlddata.MapWaterCellLeaves 1 --test-suite=map_water_cell_leaves)
    set_tests_properties(worlddata.MapWaterCellLeaves PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    set_property(SOURCE "${PROJECT_SOURCE_DIR}/tests/test_map_water_body.cpp"
        APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})
    set_tests_properties(worlddata.MapWaterBody PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    khaoz_add_doctest(worlddata.MapFoliage 2 --test-suite=map_foliage)
    khaoz_add_doctest(worlddata.MapTiles 21 --test-suite=map_tiles)
    khaoz_add_doctest(worlddata.MapOpen 13 --test-suite=map_open)
    khaoz_add_doctest(worlddata.MapCellBlocks 3 --test-suite=map_cell_blocks)
    khaoz_add_doctest(worlddata.MapAbi 7 --test-suite=map_abi)
    khaoz_add_doctest(worlddata.MapNumbers 8 --test-suite=map_numbers)
    khaoz_add_doctest(worlddata.MapWideNumbers 8 --test-suite=map_wide_numbers)

    # The comparisons over the generated map files take seconds, and minutes under the page heap that Windows gives
    # khaoz_native_tests by its name.
    add_executable(khaoz_native_map_seed_tests
        "${PROJECT_SOURCE_DIR}/tests/doctest_main.cpp"
        $<TARGET_OBJECTS:khaoz_native_worlddata_tests> $<TARGET_OBJECTS:khaoz_native_save_readback_test>)
    target_include_directories(khaoz_native_map_seed_tests PRIVATE "${PROJECT_SOURCE_DIR}/src")
    target_link_libraries(khaoz_native_map_seed_tests PRIVATE
        khaoz_native_objects khaoz_native_doctest khaoz_native_warnings Threads::Threads ${CMAKE_DL_LIBS})
    target_compile_options(khaoz_native_map_seed_tests PRIVATE ${worlddata_fp_options})
    if(MSVC)
        target_compile_options(khaoz_native_map_seed_tests PRIVATE /EHsc)
    endif()
    set(map_random_root "${PROJECT_SOURCE_DIR}/tests")
    target_sources(khaoz_native_map_seed_tests PRIVATE
        "${map_random_root}/map_random_assets.cpp"
        "${map_random_root}/map_random_contracts.cpp"
        "${map_random_root}/map_random_counts.cpp"
        "${map_random_root}/map_random_damage.cpp"
        "${map_random_root}/map_random_edit_digests.cpp"
        "${map_random_root}/map_random_extents.cpp"
        "${map_random_root}/map_random_ground.cpp"
        "${map_random_root}/map_random_mutations.cpp"
        "${map_random_root}/map_random_pages.cpp"
        "${map_random_root}/map_random_plants.cpp"
        "${map_random_root}/map_random_page_seats.cpp"
        "${map_random_root}/map_random_rows.cpp"
        "${map_random_root}/map_random_shapes.cpp"
        "${map_random_root}/map_random_window.cpp"
        "${map_random_root}/map_random_world.cpp"
        "${map_random_root}/test_map_folder_owner_seeds.cpp"
        "${map_random_root}/test_map_folder_paint_windows.cpp"
        "${map_random_root}/test_map_random_seeds.cpp")
    set_property(SOURCE "${map_random_root}/map_random_ground.cpp" "${map_random_root}/map_random_contracts.cpp" "${map_random_root}/map_random_pages.cpp"
        "${map_random_root}/map_random_rows.cpp" "${map_random_root}/map_random_window.cpp" "${map_random_root}/map_random_plants.cpp"
        APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})
    foreach(shard 0 1 2 3 4 5 6 7)
        khaoz_add_doctest(worlddata.MapRandomPart${shard}Seeds 1 TARGET khaoz_native_map_seed_tests
            --test-suite=map_random_seeds "--test-case=map edits shard ${shard}")
        set_tests_properties(worlddata.MapRandomPart${shard}Seeds PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    endforeach()
    khaoz_add_doctest(worlddata.MapFolderOwnerSeeds 1 TARGET khaoz_native_map_seed_tests
        --test-suite=map_folder_owner_seeds)
    khaoz_add_doctest(worlddata.MapFolderPaintWindows 7 TARGET khaoz_native_map_seed_tests
        --test-suite=map_folder_paint_windows)
    set_tests_properties(worlddata.MapFolderOwnerSeeds worlddata.MapFolderPaintWindows PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    khaoz_add_doctest(worlddata.MapRandomFarSeeds 1 TARGET khaoz_native_map_seed_tests
        --test-suite=map_random_seeds "--test-case=map edits far outdoors")
    khaoz_add_doctest(worlddata.MapRandomFullSeeds 1 TARGET khaoz_native_map_seed_tests
        --test-suite=map_random_seeds "--test-case=map edits on ground in every square")
    set_tests_properties(worlddata.MapRandomFarSeeds worlddata.MapRandomFullSeeds PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    khaoz_add_doctest(worlddata.MapRandomContracts 9 TARGET khaoz_native_map_seed_tests --test-suite=map_random_contracts)
    set_tests_properties(worlddata.MapRandomContracts PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    khaoz_add_doctest(worlddata.MapRandomExtents 2 TARGET khaoz_native_map_seed_tests --test-suite=map_random_extents)
    set_tests_properties(worlddata.MapRandomExtents PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    khaoz_add_doctest(worlddata.MapPayloadSeeds 1 TARGET khaoz_native_map_seed_tests --test-suite=map_payload_seeds)
    khaoz_add_doctest(worlddata.MapPatchSeeds 1 TARGET khaoz_native_map_seed_tests --test-suite=map_patch_seeds)
    khaoz_add_doctest(worlddata.MapPageSeeds 1 TARGET khaoz_native_map_seed_tests --test-suite=map_page_seeds)
    khaoz_add_doctest(worlddata.MapRootSeeds 3 TARGET khaoz_native_map_seed_tests --test-suite=map_root_seeds)
    khaoz_add_doctest(worlddata.MapPrefabSeeds 1 TARGET khaoz_native_map_seed_tests --test-suite=map_prefab_seeds)
    khaoz_add_doctest(worlddata.MapAssetGraphSeeds 1 TARGET khaoz_native_map_seed_tests --test-suite=map_asset_graph_seeds)
    khaoz_add_doctest(worlddata.MapWaterSeeds 1 TARGET khaoz_native_map_seed_tests --test-suite=map_water_seeds)
    target_sources(khaoz_native_map_seed_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_water_body.cpp")
    configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/water-body-clip-work.tsv"
                   "${PROJECT_BINARY_DIR}/fixtures/map/water-body-clip-work.tsv" COPYONLY)
    khaoz_add_doctest(worlddata.MapWaterBodyClipSeeds 1 TARGET khaoz_native_map_seed_tests
                     --test-suite=map_water_body_clip_seeds)
    set_tests_properties(worlddata.MapWaterBodyClipSeeds PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    khaoz_add_doctest(worlddata.MapFoliageSeeds 2 TARGET khaoz_native_map_seed_tests --test-suite=map_foliage_seeds)
    khaoz_add_doctest(worlddata.MapTileSeeds 2 TARGET khaoz_native_map_seed_tests --test-suite=map_tile_seeds)
    khaoz_add_doctest(worlddata.MapSessionSeeds 3 TARGET khaoz_native_map_seed_tests --test-suite=map_session_seeds)
    khaoz_add_doctest(worlddata.MapIdentitySeeds 1 TARGET khaoz_native_map_seed_tests
        --test-suite=map_identity_seeds)
    khaoz_add_doctest(worlddata.MapIncidenceSeeds 1 TARGET khaoz_native_map_seed_tests
        --test-suite=map_incidence_seeds)
    khaoz_add_doctest(worlddata.MapGroundSeeds 2 TARGET khaoz_native_map_seed_tests --test-suite=map_ground_seeds)
    khaoz_add_doctest(worlddata.MapPlantSeeds 4 TARGET khaoz_native_map_seed_tests --test-suite=map_plant_seeds)
    khaoz_add_doctest(worlddata.MapResourcePoseSeeds 1 TARGET khaoz_native_map_seed_tests --test-suite=map_resource_pose_seeds)
    khaoz_add_doctest(worlddata.MapPaintRegionSeeds 1 TARGET khaoz_native_map_seed_tests --test-suite=map_paint_regions_seeds)
    khaoz_add_doctest(worlddata.MapPosedSurfaceSeeds 1 TARGET khaoz_native_map_seed_tests --test-suite=map_posed_surface_seeds)
    khaoz_add_doctest(worlddata.MapSpacesSeeds 1 TARGET khaoz_native_map_seed_tests --test-suite=map_spaces_seeds)
    khaoz_add_doctest(worlddata.MapSupportSeeds 1 TARGET khaoz_native_map_seed_tests --test-suite=map_support_seeds)
    khaoz_add_doctest(worlddata.MapRoofSeeds 1 TARGET khaoz_native_map_seed_tests --test-suite=map_roof_seeds)
    khaoz_add_doctest(worlddata.MapPlacementCellSeeds 1 TARGET khaoz_native_map_seed_tests
        --test-suite=map_placement_cells_seeds)
    khaoz_add_doctest(worlddata.MapPlacementWindowSeeds 1 TARGET khaoz_native_map_seed_tests
        --test-suite=map_placement_window_seeds)
    set_tests_properties(worlddata.MapRefusals worlddata.MapPatch worlddata.MapPages worlddata.MapRoot
        worlddata.MapNumbers worlddata.MapWideNumbers worlddata.MapWater worlddata.MapTiles worlddata.MapOpen
        worlddata.MapAbi worlddata.MapPrefabBlocks worlddata.MapFoliage worlddata.MapGround worlddata.MapSpaces
        worlddata.MapRoofs worlddata.MapRoomDoors worlddata.MapPlacementCells worlddata.MapPlacementRouting worlddata.MapPlacementRows
        worlddata.MapPlacementCellSeeds worlddata.MapPlacementWindowSeeds worlddata.MapPlants
        worlddata.MapPayloads worlddata.MapPayloadSeeds
        worlddata.MapPatchSeeds worlddata.MapPageSeeds worlddata.MapRootSeeds worlddata.MapPrefabSeeds
        worlddata.MapWaterSeeds worlddata.MapFoliageSeeds worlddata.MapTileSeeds worlddata.MapSessionSeeds
        worlddata.MapIncidenceSeeds worlddata.MapIdentitySeeds worlddata.MapGroundSeeds worlddata.MapPlantSeeds
        worlddata.MapAssetGraph worlddata.MapAssetGraphSeeds worlddata.MapSpaceGrowth worlddata.MapSupportReach
        worlddata.MapPaintRegions worlddata.MapPaintRegionSeeds
        worlddata.MapResourcePose worlddata.MapPosedSurface worlddata.MapResourcePoseSeeds
        worlddata.MapPosedSurfaceSeeds worlddata.MapSpacesSeeds worlddata.MapSupportSeeds worlddata.MapRoofSeeds
        PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    foreach(fixture map-tile-trace.tsv map-tile-wide.tsv map-tile-member-edits.tsv refusals.tsv patch-inputs.tsv patch-cases.tsv patch-groups.tsv pages-recipes.tsv pages.tsv page-questions.tsv page-killer.tsv storage-roots.tsv numbers.tsv numbers-edges.tsv wide-rationals.tsv wide-rational-edges.tsv
            root-cases.tsv root-answers.tsv water-base.tsv water-directed.tsv water-directed-answers.tsv water-groups.tsv water-rows.tsv
            paint-regions.tsv paint-prepared-bytes.tsv payload-cases.tsv
            prefab-roots.tsv prefab-directed.tsv prefab-capacity.tsv prefab-production-limits.tsv prefab-copy-size.tsv prefab-answers.tsv prefab-groups.tsv prefab-rows.tsv
            foliage-recipes.tsv foliage-rows.tsv foliage-groups.tsv foliage-rich-rows.tsv foliage-rich-groups.tsv
            open-maps.tsv session-folder.tsv session-questions.tsv session-answers.tsv session-scopes.tsv session-document.json session-incidence.tsv generation-identities.tsv refusal-record.tsv root-public.tsv root-grammar.txt root-groups.tsv root-rows.tsv root-seed-groups.tsv
            root-seeds.tsv root-skips.tsv
            ground-cases.tsv ground-groups.tsv resource-pose-groups.tsv posed-surface-groups.tsv space-primitive-cases.tsv space-primitive-groups.tsv
            space-prepared-cases.tsv space-prepared-groups.tsv space-prepared-refusals.tsv space-cold-refusals.tsv space-ring-charges.tsv
            space-refusal-fields.tsv space-point-refusals.tsv
            space-observation-scopes.tsv space-observation-cases.tsv space-observation-groups.tsv
            roof-scenes.tsv roof-cases.tsv roof-groups.tsv roof-byte-limits.tsv room-byte-growth.tsv placement-cell-keys.tsv placement-cell-scenes.tsv
            placement-cell-routing.tsv placement-cell-routing-open.json
            placement-cell-transforms.tsv placement-cell-stamps.tsv placement-cell-windows.tsv placement-cell-roof-union.json
            placement-cell-roof-across.json placement-cell-roof-alone.json placement-cell-roof-border.json placement-cell-roof-gone.json
            placement-cell-roof-inside.json placement-cell-roof-later.json placement-cell-roof-linked.json placement-cell-roof-lost.json placement-cell-roof-nowhere.json
            placement-cell-roof-removed.json placement-cell-roof-scope.json placement-cell-roof-single.json placement-cell-roof-thrice.json
            placement-cell-chain.json placement-cell-shore-two-layers.json placement-cell-shore-moved-member.json placement-cell-shore-painted.json
            scene-roof-groups.json scene-through-line-wall-beside.json window-oracle/solid/seed-neither.json
            window-oracle/solid/seed-unread-moved-wall.json
            plant-scan-cases.tsv plant-scan-groups.tsv
            plant-ground-scopes.tsv plant-ground-cases.tsv plant-ground-groups.tsv
            plant-clearance-scopes.tsv plant-clearance-cases.tsv
            plant-clearance-groups.tsv plant-instance-cases.tsv plant-instance-groups.tsv plant-reviewed-cases.tsv
            plant-cell-ground.tsv plant-cell-clearance.tsv plant-cell-instance.tsv plant-cell-traps.tsv plant-cell-points.tsv plant-cell-ownership.tsv plant-cell-lines.tsv
            space-cold-cases.tsv space-cold-groups.tsv space-cold-scopes.tsv)
        configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/${fixture}"
                       "${PROJECT_BINARY_DIR}/fixtures/map/${fixture}" COPYONLY)
    endforeach()
    foreach(fixture asset-scenes.tsv asset-directed.tsv asset-seeds.tsv)
        configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/${fixture}"
                       "${PROJECT_BINARY_DIR}/fixtures/map/${fixture}" COPYONLY)
    endforeach()
    foreach(asset placement-union-prefab placement-union-root)
        set(path "fixtures/map/placement-cell-union/assets/${asset}")
        configure_file("${PROJECT_SOURCE_DIR}/tests/${path}" "${PROJECT_BINARY_DIR}/${path}" COPYONLY)
    endforeach()
    foreach(map cave fence lamp ledge river rooms shore stacked wing yard)
        file(GLOB_RECURSE map_files CONFIGURE_DEPENDS RELATIVE "${PROJECT_SOURCE_DIR}/tests/fixtures/map/maps/${map}"
            "${PROJECT_SOURCE_DIR}/tests/fixtures/map/maps/${map}/tiled/tiles/*.json"
            "${PROJECT_SOURCE_DIR}/tests/fixtures/map/maps/${map}/tiled/tiles/foliage/*.pack")
        foreach(file whole.json tiled/map.json ${map_files})
            configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/maps/${map}/${file}"
                           "${PROJECT_BINARY_DIR}/fixtures/map/maps/${map}/${file}" COPYONLY)
        endforeach()
    endforeach()
    foreach(map cave fence lamp ledge river rooms shore stacked wing yard)
        file(GLOB assets CONFIGURE_DEPENDS RELATIVE "${PROJECT_SOURCE_DIR}/tests/fixtures/map/maps/${map}"
            "${PROJECT_SOURCE_DIR}/tests/fixtures/map/maps/${map}/assets/*")
        foreach(file IN LISTS assets)
            configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/maps/${map}/${file}"
                           "${PROJECT_BINARY_DIR}/fixtures/map/maps/${map}/${file}" COPYONLY)
        endforeach()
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
    khaoz_add_doctest(worlddata.TilesCoordinates 3 --test-suite=tiles_coordinates)
    khaoz_add_doctest(worlddata.TilesLattice 6 --test-suite=tiles_lattice)
    khaoz_add_doctest(worlddata.TilesLowest 6 --test-suite=tiles_lowest)
    khaoz_add_doctest(worlddata.TilesBoxes 9 --test-suite=tiles_boxes)
    khaoz_add_doctest(worlddata.TilesPhysicsRows 4 --test-suite=tiles_physics_rows)
    khaoz_add_doctest(worlddata.TilesColliders 4 --test-suite=tiles_colliders)
    khaoz_add_doctest(worlddata.TilesCells 6 --test-suite=tiles_cells)
    khaoz_add_doctest(worlddata.TilesMesh 3 --test-suite=tiles_mesh)
    khaoz_add_doctest(worlddata.TilesGroundChannels 4 --test-suite=tiles_ground_channels)
    khaoz_add_doctest(worlddata.TilesCatalogChannels 4 --test-suite=tiles_catalog_channels)
    khaoz_add_doctest(worlddata.TilesWalkChannels 4 --test-suite=tiles_walk_channels)
    khaoz_add_doctest(worlddata.TilesObjectChannels 4 --test-suite=tiles_object_channels)
    khaoz_add_doctest(worlddata.TilesCover 4 --test-suite=tiles_cover)
    khaoz_add_doctest(worlddata.TilesCoverChannel 11 --test-suite=tiles_cover_channel)
    khaoz_add_doctest(worlddata.TilesInteriors 11 --test-suite=tiles_interiors)
    khaoz_add_doctest(worlddata.TilesDrawn 4 --test-suite=tiles_drawn)
    khaoz_add_doctest(worlddata.TilesGroundRay 5 --test-suite=tiles_ground_ray)
    khaoz_add_doctest(worlddata.TilesPick 11 --test-suite=tiles_pick)
    khaoz_add_doctest(worlddata.TilesHandles 6 --test-suite=tiles_handles)
    khaoz_add_doctest(worlddata.TilesManifest 3 --test-suite=tiles_manifest)
    khaoz_add_doctest(worlddata.TilesWorldFile 9 --test-suite=tiles_world_file)
    khaoz_add_doctest(worlddata.TilesRegionFile 12 --test-suite=tiles_region_file)
    khaoz_add_doctest(worlddata.TilesDetachedFile 5 --test-suite=tiles_detached_file)
    khaoz_add_doctest(worlddata.TilesSaveRecovery 6 --test-suite=tiles_save_recovery)
    khaoz_add_doctest(worlddata.TilesSavePlan 13 --test-suite=tiles_save_plan)
    khaoz_add_doctest(worlddata.TilesSaveCommit 3 --test-suite=tiles_save_commit)
    set(tiles_save_retry_case "A stop and a second stop preserve the complete revision selected by the manifest")
    set(tiles_save_barrier_case "Removing each save barrier produces a power-cut witness or a redundant barrier")
    khaoz_add_doctest(worlddata.TilesSaveModelRetries 1 --test-suite=tiles_save_model
        "--test-case=${tiles_save_retry_case}")
    khaoz_add_doctest(worlddata.TilesSaveModelBarriers 1 --test-suite=tiles_save_model
        "--test-case=${tiles_save_barrier_case}")
    khaoz_add_doctest(worlddata.TilesSaveModel 8 --test-suite=tiles_save_model
        "--test-case-exclude=${tiles_save_retry_case},${tiles_save_barrier_case}")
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
    khaoz_add_doctest(worlddata.TilesIdentity 5 --test-suite=tiles_identity)
    khaoz_add_doctest(worlddata.TilesFormat 7 --test-suite=tiles_format)
    khaoz_add_doctest(worlddata.TilesWrite 12 --test-suite=tiles_write)
    khaoz_add_doctest(worlddata.TilesWriteAbi 8 --test-suite=tiles_write_abi)
    foreach(fixture prefab.json world/world.json world/regions/r_0_-1.json)
        configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/saved-worlds/small/${fixture}"
                       "${PROJECT_BINARY_DIR}/fixtures/saved-worlds/small/${fixture}" COPYONLY)
    endforeach()
    khaoz_add_doctest(worlddata.TilesProductRead 13 --test-suite=tiles_product_read)
    khaoz_add_doctest(worlddata.TilesFacts 14 --test-suite=tiles_facts)
    khaoz_add_doctest(worlddata.TilesHandoverReaders 5 --test-suite=tiles_handover_readers)
    khaoz_add_doctest(worlddata.TilesHandover 10 --test-suite=tiles_handover)
    khaoz_add_doctest(worlddata.TilesHandoverAbi 9 --test-suite=tiles_handover_abi)
    khaoz_add_doctest(worlddata.TilesPublication 9 --test-suite=tiles_publication)
    khaoz_add_doctest(worlddata.TilesChannels 4 --test-suite=tiles_channels)
    khaoz_add_doctest(worlddata.TilesCache 9 --test-suite=tiles_cache)
    khaoz_add_doctest(worlddata.TilesRead 1 --test-suite=tiles_read)
    khaoz_add_doctest(worlddata.TilesMap 7 --test-suite=tiles_map)
    khaoz_add_doctest(worlddata.TilesMapAbi 7 --test-suite=tiles_map_abi)
    khaoz_add_doctest(worlddata.TilesLiveMap 9 --test-suite=tiles_live_map)
    khaoz_add_doctest(worlddata.TilesReach 3 --test-suite=tiles_reach)
    khaoz_add_doctest(worlddata.TilesMovement 3 --test-suite=tiles_movement)
    khaoz_add_doctest(worlddata.TilesBake 7 --test-suite=tiles_bake)
    khaoz_add_doctest(worlddata.TilesRebake 5 --test-suite=tiles_rebake)
    khaoz_add_doctest(worlddata.TilesPath 6 --test-suite=tiles_path)
    khaoz_add_doctest(worlddata.TilesPathWire 5 --test-suite=tiles_path_wire)
    khaoz_add_doctest(worlddata.TilesPlacement 7 --test-suite=tiles_placement)
    add_executable(khaoz_native_tiles_whole_number_tests "${PROJECT_SOURCE_DIR}/tests/doctest_main.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_whole_number.cpp")
    target_include_directories(khaoz_native_tiles_whole_number_tests PRIVATE "${PROJECT_SOURCE_DIR}/src")
    target_link_libraries(khaoz_native_tiles_whole_number_tests PRIVATE khaoz_native_doctest khaoz_native_warnings)
    target_compile_options(khaoz_native_tiles_whole_number_tests PRIVATE ${worlddata_fp_options}
        "$<$<CXX_COMPILER_ID:MSVC>:/EHsc>")
    set_property(SOURCE "${PROJECT_SOURCE_DIR}/tests/test_tiles_whole_number.cpp"
        APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})
    khaoz_add_doctest(worlddata.TilesWholeNumber 1 TARGET khaoz_native_tiles_whole_number_tests
        --test-suite=tiles_whole_number)
    khaoz_add_doctest(worlddata.TilesWalkRows 9 --test-suite=tiles_walk_rows)
    khaoz_add_doctest(worlddata.TilesWalk 4 --test-suite=tiles_walk)
    khaoz_add_doctest(worlddata.TilesWaterMask 3 --test-suite=tiles_water_mask)
    khaoz_add_doctest(worlddata.TilesWater 3 --test-suite=tiles_water)
    khaoz_add_doctest(worlddata.TilesMapSurface 2 --test-suite=tiles_map_surface)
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
    khaoz_add_doctest(worlddata.Json 19 --test-suite=worlddata_json)
    khaoz_add_doctest(worlddata.TilesTextHash 2 --test-suite=tiles_text_hash)
    set_tests_properties(worlddata.Json PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")

    add_executable(khaoz_native_map_layout_fixture "${PROJECT_SOURCE_DIR}/tests/map_layout_fixture.c")
    target_link_libraries(khaoz_native_map_layout_fixture PRIVATE khaoz_native khaoz_native_warnings)
    if(CMAKE_CXX_FLAGS MATCHES "(^| )-fsanitize=([^ ]*,)?undefined(,| |$)")
        set_property(TARGET khaoz_native_map_layout_fixture PROPERTY LINKER_LANGUAGE CXX)
    endif()
    set_target_properties(khaoz_native_map_layout_fixture PROPERTIES
        RUNTIME_OUTPUT_DIRECTORY "$<TARGET_FILE_DIR:khaoz_native>")
    add_test(NAME worlddata.MapLayout COMMAND khaoz_native_map_layout_fixture)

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
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_allocations.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_nav_search_allocations.cpp"
        "${PROJECT_SOURCE_DIR}/tests/nav_answer_judge.cpp" "${PROJECT_SOURCE_DIR}/tests/nav_piece_judge.cpp"
        "${PROJECT_SOURCE_DIR}/tests/nav_slope_records.cpp"
        "${PROJECT_SOURCE_DIR}/tests/nav_world_judge.cpp" "${PROJECT_SOURCE_DIR}/tests/test_tiles_flights.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_layer.cpp" "${PROJECT_SOURCE_DIR}/tests/test_tiles_layer_abi.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_rows_block.cpp" "${PROJECT_SOURCE_DIR}/tests/tiles_region_rows.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_tiles_reader_memory.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_root_memory.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_tile_memory.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_open_memory.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_session_memory.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_prefab_memory.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_asset_allocations.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_payload_allocations.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_paint_region_allocations.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_water_memory.cpp" "${PROJECT_SOURCE_DIR}/tests/map_water_cases.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_foliage_memory.cpp" "${PROJECT_SOURCE_DIR}/tests/map_foliage_cases.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_memory.cpp" "${PROJECT_SOURCE_DIR}/tests/map_patch_rich.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_space_allocations.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_allocation_sweeps.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_interruptions.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_roof_allocations.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_placement_window_allocations.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_plant_allocations.cpp"
        "${PROJECT_SOURCE_DIR}/tests/map_plant_reviewed_case.cpp" "${PROJECT_SOURCE_DIR}/tests/map_plant_ground_case.cpp"
        "${PROJECT_SOURCE_DIR}/tests/map_plant_clearance_case.cpp" "${PROJECT_SOURCE_DIR}/tests/map_plant_instance_case.cpp"
        "${PROJECT_SOURCE_DIR}/tests/map_prepared_space_fixture.cpp"
        "${PROJECT_SOURCE_DIR}/tests/map_ground_trace_case.cpp" "${PROJECT_SOURCE_DIR}/tests/map_ground_trace_row.cpp"
        "${PROJECT_SOURCE_DIR}/tests/map_ground_trace_points.cpp"
        "${PROJECT_SOURCE_DIR}/tests/map_ground_trace_frames.cpp"
        "${PROJECT_SOURCE_DIR}/tests/map_json_damage.cpp" "${PROJECT_SOURCE_DIR}/tests/map_page_rich.cpp")
    target_include_directories(khaoz_native_tiles_allocation_tests PRIVATE "${PROJECT_SOURCE_DIR}/src")
    target_link_libraries(khaoz_native_tiles_allocation_tests PRIVATE
        khaoz_native_objects khaoz_native_doctest khaoz_native_warnings Threads::Threads)
    target_compile_options(khaoz_native_tiles_allocation_tests PRIVATE ${worlddata_fp_options})
    if(MSVC)
        target_compile_options(khaoz_native_tiles_allocation_tests PRIVATE /EHsc)
    endif()
    khaoz_add_doctest(worlddata.TilesAllocations 13 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=tiles_allocations)
    khaoz_add_doctest(worlddata.TilesFlights 15 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=tiles_flights)
    khaoz_add_doctest(worlddata.TilesLayer 10 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=tiles_layer)
    khaoz_add_doctest(worlddata.TilesLayerAbi 11 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=tiles_layer_abi)
    khaoz_add_doctest(worlddata.TilesRowsBlock 6 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=tiles_rows_block)
    khaoz_add_doctest(worlddata.JsonAllocations 4 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=json_allocations)
    khaoz_add_doctest(worlddata.MapRootAllocations 7 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=map_root_allocations)
    khaoz_add_doctest(worlddata.MapTileAllocations 4 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=map_tile_allocations)
    khaoz_add_doctest(worlddata.MapSessionAllocations 2 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=map_session_allocations)
    khaoz_add_doctest(worlddata.MapOpenAllocations 3 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=map_open_allocations)
    khaoz_add_doctest(worlddata.MapPayloadAllocations 3 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=map_payload_allocations)
    khaoz_add_doctest(worlddata.MapPrefabAllocations 5 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=map_prefab_allocations)
    khaoz_add_doctest(worlddata.MapAssetAllocations 4 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=map_asset_allocations)
    target_sources(khaoz_native_tiles_allocation_tests PRIVATE
        "${PROJECT_SOURCE_DIR}/tests/test_map_water_scoped_allocations.cpp")
    set_property(SOURCE "${PROJECT_SOURCE_DIR}/tests/test_map_water_scoped_allocations.cpp"
        APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})
    khaoz_add_doctest(worlddata.MapWaterScopedAllocations 3 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=map_water_scoped_allocations)
    set_tests_properties(worlddata.MapWaterScopedAllocations PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    khaoz_add_doctest(worlddata.MapWaterAllocations 2 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=map_water_allocations)
    khaoz_add_doctest(worlddata.MapMemory 7 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=map_memory)
    khaoz_add_doctest(worlddata.MapPlantAllocations 11 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=map_plant_allocations)
    khaoz_add_doctest(worlddata.MapPaintRegionAllocations 3 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=map_paint_region_allocations)
    set_tests_properties(worlddata.MapPaintRegionAllocations PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    khaoz_add_doctest(worlddata.NavSearchAllocations 5 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=nav_search_allocations)
    khaoz_add_doctest(worlddata.MapSpaceAllocations 21 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=map_space_allocations)
    khaoz_add_doctest(worlddata.MapRoofAllocations 7 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=map_roof_allocations)
    khaoz_add_doctest(worlddata.MapPlacementWindowAllocations 3 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=map_placement_window_allocations)
    set_tests_properties(worlddata.MapPlacementWindowAllocations PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")

    khaoz_add_doctest(worlddata.MapFoliageAllocations 2 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=map_foliage_allocations)
    set_tests_properties(worlddata.MapRoofAllocations worlddata.MapFoliageAllocations worlddata.MapOpenAllocations worlddata.MapSessionAllocations PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")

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

target_sources(khaoz_native_worlddata_objects PRIVATE
    map/acquisition_facts.cpp map/native_bound_slots.cpp map/scoped_acquisition.cpp map/scene_native.cpp
    map/window_expansion.cpp map/room_rings.cpp map/scene_lone_records.cpp map/scene_reach.cpp map/scene_slots.cpp
    map/stored_records.cpp)
set_property(SOURCE map/scoped_acquisition.cpp map/scene_native.cpp map/window_expansion.cpp map/scene_reach.cpp
    map/scene_slots.cpp APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})
if(BUILD_TESTING)
    khaoz_add_doctest(worlddata.MapAcquisition 2 --test-suite=map_acquisition)
    khaoz_add_doctest(worlddata.MapAcquisitionSeeds 1 TARGET khaoz_native_map_seed_tests
        --test-suite=map_acquisition_seeds)
    khaoz_add_doctest(worlddata.MapAcquisitionAllocations 1 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=map_acquisition_allocations)
    set_tests_properties(worlddata.MapAcquisition worlddata.MapAcquisitionSeeds worlddata.MapAcquisitionAllocations
        PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    foreach(fixture acquisition-directed.tsv acquisition-seeds.tsv window-ground.json window-parted.json
        window-smallest.json)
        configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/${fixture}"
                       "${PROJECT_BINARY_DIR}/fixtures/map/${fixture}" COPYONLY)
    endforeach()
endif()

if(BUILD_TESTING)
    target_sources(khaoz_native_worlddata_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_scene_native.cpp")
    target_sources(khaoz_native_tiles_allocation_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_scene_native_memory.cpp")
    khaoz_add_doctest(worlddata.MapSceneNative 2 --test-suite=map_scene_native)
    khaoz_add_doctest(worlddata.MapSceneNativeAllocations 2 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=map_scene_native_allocations)
    set_tests_properties(worlddata.MapSceneNative worlddata.MapSceneNativeAllocations
        PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    foreach(fixture scene-native.tsv scene-native-ladder.tsv)
        configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/${fixture}"
                       "${PROJECT_BINARY_DIR}/fixtures/map/${fixture}" COPYONLY)
    endforeach()
endif()

target_sources(khaoz_native_worlddata_objects PRIVATE map/prefab_walk.cpp map/prefab_walk_record.cpp)
if(BUILD_TESTING)
    target_sources(khaoz_native_tiles_allocation_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_prefab_walk_memory.cpp")
    khaoz_add_doctest(worlddata.MapPrefabWalkAllocations 2 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=map_prefab_walk_allocations)
    target_sources(khaoz_native_worlddata_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_prefab_walk.cpp")
    set_property(SOURCE "${PROJECT_SOURCE_DIR}/tests/test_map_prefab_walk.cpp" APPEND PROPERTY
        COMPILE_OPTIONS ${worlddata_fp_environment_options})
    khaoz_add_doctest(worlddata.MapPrefabWalk 1 --test-suite=map_prefab_walk)
    khaoz_add_doctest(worlddata.MapPrefabWalkSeeds 1 TARGET khaoz_native_map_seed_tests --test-suite=map_prefab_walk_seeds)
    set_tests_properties(worlddata.MapPrefabWalk worlddata.MapPrefabWalkSeeds
        PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    foreach(fixture prefab-walk.tsv prefab-walk-seeds.tsv)
        configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/${fixture}"
                       "${PROJECT_BINARY_DIR}/fixtures/map/${fixture}" COPYONLY)
    endforeach()
endif()

target_sources(khaoz_native_worlddata_objects PRIVATE map/prefab_identity.cpp map/numeric_ownership.cpp)
if(BUILD_TESTING)
    target_sources(khaoz_native_worlddata_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_prefab_ownership.cpp")
    target_sources(khaoz_native_tiles_allocation_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_prefab_ownership_memory.cpp")
    khaoz_add_doctest(worlddata.MapPrefabOwnership 1 --test-suite=map_prefab_ownership)
    khaoz_add_doctest(worlddata.MapPrefabOwnershipSeeds 1 TARGET khaoz_native_map_seed_tests
        --test-suite=map_prefab_ownership_seeds)
    khaoz_add_doctest(worlddata.MapPrefabOwnershipAllocations 2 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=map_prefab_ownership_allocations)
    set_tests_properties(worlddata.MapPrefabOwnership worlddata.MapPrefabOwnershipSeeds
        PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    foreach(fixture prefab-ownership.tsv prefab-ownership-seeds.tsv)
        configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/${fixture}"
                       "${PROJECT_BINARY_DIR}/fixtures/map/${fixture}" COPYONLY)
    endforeach()
endif()

target_sources(khaoz_native_worlddata_objects PRIVATE
    map/prefab_inventory.cpp map/prefab_inventory_assets.cpp map/prefab_inventory_count.cpp)
target_sources(khaoz_native_worlddata_objects PRIVATE map/prefab_inventory_measure.cpp map/patch_write_sink.cpp)
set_property(SOURCE map/prefab_inventory_measure.cpp APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})
if(BUILD_TESTING)
    target_sources(khaoz_native_worlddata_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_prefab_inventory.cpp")
    target_sources(khaoz_native_tiles_allocation_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_prefab_inventory_memory.cpp")
    set_property(SOURCE "${PROJECT_SOURCE_DIR}/tests/test_map_prefab_inventory.cpp" APPEND PROPERTY
        COMPILE_OPTIONS ${worlddata_fp_environment_options})
    khaoz_add_doctest(worlddata.MapPrefabInventory 2 --test-suite=map_prefab_inventory)
    khaoz_add_doctest(worlddata.MapPrefabInventorySeeds 1 TARGET khaoz_native_map_seed_tests
        --test-suite=map_prefab_inventory_seeds)
    khaoz_add_doctest(worlddata.MapPrefabInventoryAllocations 2 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=map_prefab_inventory_allocations)
    set_tests_properties(worlddata.MapPrefabInventory worlddata.MapPrefabInventorySeeds worlddata.MapPrefabInventoryAllocations
        PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    foreach(fixture prefab-inventory.tsv prefab-inventory-seeds.tsv prefab-inventory-child.tsv prefab-inventory-files.json)
        configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/${fixture}"
                       "${PROJECT_BINARY_DIR}/fixtures/map/${fixture}" COPYONLY)
    endforeach()
endif()
target_sources(khaoz_native_worlddata_objects PRIVATE map/annotation_rules.cpp map/prefab_child_rules.cpp)
set_property(SOURCE map/annotation_rules.cpp map/prefab_child_rules.cpp APPEND PROPERTY
    COMPILE_OPTIONS ${worlddata_fp_environment_options})
if(BUILD_TESTING)
    target_sources(khaoz_native_worlddata_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_prefab_child_rules.cpp")
    target_sources(khaoz_native_tiles_allocation_tests PRIVATE
        "${PROJECT_SOURCE_DIR}/tests/test_map_prefab_child_rule_memory.cpp")
    set_property(SOURCE "${PROJECT_SOURCE_DIR}/tests/test_map_prefab_child_rules.cpp" APPEND PROPERTY
        COMPILE_OPTIONS ${worlddata_fp_environment_options})
    khaoz_add_doctest(worlddata.MapPrefabChildRules 4 --test-suite=map_prefab_child_rules)
    khaoz_add_doctest(worlddata.MapPrefabChildRuleSeeds 1 TARGET khaoz_native_map_seed_tests
        --test-suite=map_prefab_child_rule_seeds)
    khaoz_add_doctest(worlddata.MapPrefabChildRuleAllocations 2 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=map_prefab_child_rule_allocations)
    set_tests_properties(worlddata.MapPrefabChildRules worlddata.MapPrefabChildRuleSeeds
        PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    foreach(fixture prefab-child-rules.tsv prefab-child-rule-seeds.tsv)
        configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/${fixture}"
                       "${PROJECT_BINARY_DIR}/fixtures/map/${fixture}" COPYONLY)
    endforeach()
endif()

target_sources(khaoz_native_worlddata_objects PRIVATE map/prefab_slots.cpp)
target_sources(khaoz_native_worlddata_objects PRIVATE map/prefab_payload_bytes.cpp map/prefab_remap.cpp
    map/prefab_value_edit.cpp map/support_children.cpp)

if(BUILD_TESTING)
    target_sources(khaoz_native_worlddata_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_prefab_remap.cpp")
    set_property(SOURCE "${PROJECT_SOURCE_DIR}/tests/test_map_prefab_remap.cpp" APPEND PROPERTY
        COMPILE_OPTIONS ${worlddata_fp_environment_options})
    khaoz_add_doctest(worlddata.MapPrefabRemap 1 --test-suite=map_prefab_remap)
    khaoz_add_doctest(worlddata.MapPrefabRemapSeeds 1 TARGET khaoz_native_map_seed_tests --test-suite=map_prefab_remap_seeds)
    khaoz_add_doctest(worlddata.MapPrefabRemapAllocations 3 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=map_prefab_remap_allocations)
    set_tests_properties(worlddata.MapPrefabRemap worlddata.MapPrefabRemapSeeds
        PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/prefab-remap.tsv"
                   "${PROJECT_BINARY_DIR}/fixtures/map/prefab-remap.tsv" COPYONLY)
endif()

target_sources(khaoz_native_worlddata_objects PRIVATE
    map/scene_bounds.cpp map/scene_dependencies.cpp map/scene_metadata.cpp map/scene_metadata_bytes.cpp
    map/scene_metadata_rows.cpp map/scene_shape_reach.cpp)
set_property(SOURCE map/scene_bounds.cpp map/scene_shape_reach.cpp APPEND PROPERTY
    COMPILE_OPTIONS ${worlddata_fp_environment_options})

if(BUILD_TESTING)
    target_sources(khaoz_native_worlddata_tests PRIVATE
        "${PROJECT_SOURCE_DIR}/tests/test_map_scene_discovery.cpp" "${PROJECT_SOURCE_DIR}/tests/test_map_scene_tiles.cpp")
    target_sources(khaoz_native_tiles_allocation_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_scene_memory.cpp")
    khaoz_add_doctest(worlddata.MapSceneDiscovery 3 --test-suite=map_scene)
    khaoz_add_doctest(worlddata.MapSceneDiscoverySeeds 1 TARGET khaoz_native_map_seed_tests
        --test-suite=map_scene_seeds)
    khaoz_add_doctest(worlddata.MapSceneDiscoveryAllocations 3 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=map_scene_allocations)
    set_tests_properties(worlddata.MapSceneDiscovery worlddata.MapSceneDiscoverySeeds worlddata.MapSceneDiscoveryAllocations
        PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    foreach(fixture scene-discovery.tsv scene-metadata.tsv scene-shape-seeds.tsv scene-tile-metadata.tsv)
        configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/${fixture}"
                       "${PROJECT_BINARY_DIR}/fixtures/map/${fixture}" COPYONLY)
    endforeach()
endif()

target_sources(khaoz_native_worlddata_objects PRIVATE map/prefab_document_rules.cpp map/prefab_overrides.cpp
    map/prefab_bindings.cpp map/prism_storeys.cpp)
set_property(SOURCE map/prefab_document_rules.cpp APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})
if(BUILD_TESTING)
    target_sources(khaoz_native_worlddata_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_prefab_document.cpp")
    target_sources(khaoz_native_tiles_allocation_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_prefab_document_memory.cpp")
    khaoz_add_doctest(worlddata.MapPrefabDocument 1 --test-suite=map_prefab_document)
    khaoz_add_doctest(worlddata.MapPrefabDocumentSeeds 1 TARGET khaoz_native_map_seed_tests
        --test-suite=map_prefab_document_seeds)
    khaoz_add_doctest(worlddata.MapPrefabDocumentAllocations 2 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=map_prefab_document_allocations)
    set_tests_properties(worlddata.MapPrefabDocument worlddata.MapPrefabDocumentSeeds worlddata.MapPrefabDocumentAllocations
        PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/prefab-document.tsv"
                   "${PROJECT_BINARY_DIR}/fixtures/map/prefab-document.tsv" COPYONLY)
endif()

target_sources(khaoz_native_worlddata_objects PRIVATE
    map/prefab_digest.cpp map/prefab_materialization.cpp map/prefab_asset_rules.cpp map/prefab_asset_targets.cpp map/verified_assets.cpp)
set_property(SOURCE map/prefab_digest.cpp APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})

target_sources(khaoz_native_worlddata_objects PRIVATE
    map/prefab_child_set.cpp map/prefab_reconcile.cpp map/prefab_instance_rules.cpp)

if(BUILD_TESTING)
    target_sources(khaoz_native_worlddata_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_prefab_instances.cpp")
    khaoz_add_doctest(worlddata.MapPrefabInstances 5 --test-suite=map_prefab_instances)
    khaoz_add_doctest(worlddata.MapPrefabInstanceSeeds 1 TARGET khaoz_native_map_seed_tests
        --test-suite=map_prefab_instance_seeds)
    set_tests_properties(worlddata.MapPrefabInstances worlddata.MapPrefabInstanceSeeds
        PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    foreach(fixture prefab-instance.tsv prefab-instance-files.json)
        configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/${fixture}"
                       "${PROJECT_BINARY_DIR}/fixtures/map/${fixture}" COPYONLY)
    endforeach()
endif()

if(BUILD_TESTING)
    target_sources(khaoz_native_worlddata_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_verified_assets.cpp")
    target_sources(khaoz_native_tiles_allocation_tests PRIVATE
        "${PROJECT_SOURCE_DIR}/tests/test_map_verified_assets_memory.cpp")
    khaoz_add_doctest(worlddata.MapVerifiedAssets 1 --test-suite=map_verified_assets)
    khaoz_add_doctest(worlddata.MapVerifiedAssetSeeds 1 TARGET khaoz_native_map_seed_tests
        --test-suite=map_verified_asset_seeds)
    khaoz_add_doctest(worlddata.MapVerifiedAssetAllocations 2 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=map_verified_asset_allocations)
    set_tests_properties(worlddata.MapVerifiedAssets worlddata.MapVerifiedAssetSeeds worlddata.MapVerifiedAssetAllocations
        PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/verified-assets.tsv"
                   "${PROJECT_BINARY_DIR}/fixtures/map/verified-assets.tsv" COPYONLY)
endif()

target_sources(khaoz_native_worlddata_objects PRIVATE
    map/composed_scope.cpp map/composed_source.cpp map/effective_record_index.cpp
    map/effective_source.cpp map/effective_source_geometry.cpp map/leased_ground.cpp)
set_property(SOURCE map/composed_scope.cpp map/composed_source.cpp map/effective_source.cpp map/paint_window_search.cpp APPEND PROPERTY
    COMPILE_OPTIONS ${worlddata_fp_environment_options})

target_sources(khaoz_native_worlddata_objects PRIVATE
    map/bound_slot_inventory.cpp map/effective_bound_slots.cpp map/effective_acquire.cpp)
set_property(SOURCE map/effective_bound_slots.cpp APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})

if(BUILD_TESTING)
    target_sources(khaoz_native_worlddata_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_effective_acquisition.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_record_places.cpp" "${PROJECT_SOURCE_DIR}/tests/test_map_window_records.cpp")
    set_property(SOURCE "${PROJECT_SOURCE_DIR}/tests/test_map_effective_acquisition.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_record_places.cpp" APPEND PROPERTY
        COMPILE_OPTIONS ${worlddata_fp_environment_options})
    target_sources(khaoz_native_tiles_allocation_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_effective_memory.cpp")
    khaoz_add_doctest(worlddata.MapEffectiveAcquisitionAllocations 3 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=map_effective_allocations)
    khaoz_add_doctest(worlddata.MapEffectiveAcquisition 11 --test-suite=map_effective)
    khaoz_add_doctest(worlddata.MapEffectiveAcquisitionSeeds 1 TARGET khaoz_native_map_seed_tests
        --test-suite=map_effective_seeds)
    set_tests_properties(worlddata.MapEffectiveAcquisition worlddata.MapEffectiveAcquisitionSeeds
        worlddata.MapEffectiveAcquisitionAllocations
        PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    foreach(fixture effective-contexts.tsv effective-windows.tsv effective-window-seeds.tsv effective-local-scopes.tsv
            effective-seats.tsv paint-search/soft-paint-floor-025.json paint-search/soft-paint-floor-100.json
            paint-search/paint-on-moved-floor.json paint-search/moved-paint-windows.tsv paint-search/fine-paint-fade.json)
        configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/${fixture}"
                       "${PROJECT_BINARY_DIR}/fixtures/map/${fixture}" COPYONLY)
    endforeach()
endif()

target_sources(khaoz_native_worlddata_objects PRIVATE map/effective_attachments.cpp map/effective_authored.cpp map/effective_children.cpp)
set_property(SOURCE map/effective_children.cpp APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})
target_sources(khaoz_native_worlddata_objects PRIVATE map/effective_context.cpp map/effective_patches.cpp)
set_property(SOURCE map/effective_context.cpp APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})
if(BUILD_TESTING)
    target_sources(khaoz_native_worlddata_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_effective_children.cpp")
    target_sources(khaoz_native_tiles_allocation_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_effective_children_memory.cpp")
    khaoz_add_doctest(worlddata.MapEffectiveChildren 1 --test-suite=map_effective_children)
    khaoz_add_doctest(worlddata.MapEffectiveChildrenSeeds 1 TARGET khaoz_native_map_seed_tests --test-suite=map_effective_children_seeds)
    khaoz_add_doctest(worlddata.MapEffectiveChildrenAllocations 1 TARGET khaoz_native_tiles_allocation_tests --test-suite=map_effective_children_allocations)
    set_tests_properties(worlddata.MapEffectiveChildren worlddata.MapEffectiveChildrenSeeds
        worlddata.MapEffectiveChildrenAllocations PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/effective-children.tsv"
                   "${PROJECT_BINARY_DIR}/fixtures/map/effective-children.tsv" COPYONLY)
endif()

target_sources(khaoz_native_worlddata_objects PRIVATE map/effective_annotations.cpp)
set_property(SOURCE map/effective_annotations.cpp APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})
target_sources(khaoz_native_worlddata_objects PRIVATE map/effective_roofs.cpp map/effective_markers.cpp)
set_property(SOURCE map/effective_roofs.cpp APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})
target_sources(khaoz_native_worlddata_objects PRIVATE map/effective_annotation_digest.cpp)
set_property(SOURCE map/effective_annotation_digest.cpp APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})
if(BUILD_TESTING)
    target_sources(khaoz_native_worlddata_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_effective_annotations.cpp")
    khaoz_add_doctest(worlddata.MapEffectiveAnnotations 3 --test-suite=map_effective_annotations)
    set_tests_properties(worlddata.MapEffectiveAnnotations PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
endif()

target_sources(khaoz_native_worlddata_objects PRIVATE map/effective_seat_support.cpp map/effective_seats.cpp)
set_property(SOURCE map/effective_seats.cpp APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})
target_sources(khaoz_native_worlddata_objects PRIVATE map/effective_marker_resolution.cpp
    map/effective_product.cpp map/effective_product_paint.cpp map/effective_product_views.cpp)
set_property(SOURCE map/effective_marker_resolution.cpp map/effective_product_paint.cpp
    APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})
if(BUILD_TESTING)
    target_sources(khaoz_native_worlddata_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_effective_product.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_published_markers.cpp")
    target_sources(khaoz_native_tiles_allocation_tests PRIVATE
        "${PROJECT_SOURCE_DIR}/tests/test_map_effective_product_memory.cpp")
    khaoz_add_doctest(worlddata.MapEffectiveProduct 10 --test-suite=map_effective_product)
    khaoz_add_doctest(worlddata.MapEffectiveProductSeeds 1 TARGET khaoz_native_map_seed_tests
        --test-suite=map_effective_product_seeds)
    khaoz_add_doctest(worlddata.MapEffectiveProductAllocations 1 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=map_effective_product_allocations)
    set_tests_properties(worlddata.MapEffectiveProduct worlddata.MapEffectiveProductSeeds worlddata.MapEffectiveProductAllocations
        PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/effective-products.tsv"
                   "${PROJECT_BINARY_DIR}/fixtures/map/effective-products.tsv" COPYONLY)
    configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/published-markers.tsv"
                   "${PROJECT_BINARY_DIR}/fixtures/map/published-markers.tsv" COPYONLY)
    configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/scene-water-dependency-lifetime.tsv"
                   "${PROJECT_BINARY_DIR}/fixtures/map/scene-water-dependency-lifetime.tsv" COPYONLY)
endif()

target_sources(khaoz_native_worlddata_objects PRIVATE map/terrain_boundary.cpp map/terrain_canonical.cpp)
set_property(SOURCE map/terrain_canonical.cpp APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})
if(BUILD_TESTING)
    target_sources(khaoz_native_worlddata_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_terrain_canonical.cpp")
    target_sources(khaoz_native_tiles_allocation_tests PRIVATE
        "${PROJECT_SOURCE_DIR}/tests/test_map_terrain_canonical_memory.cpp")
    khaoz_add_doctest(worlddata.MapTerrainCanonicalAllocations 1 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=map_terrain_canonical_allocations)
    khaoz_add_doctest(worlddata.MapTerrainCanonicalSeeds 4 TARGET khaoz_native_map_seed_tests
        --test-suite=map_terrain_canonical_seeds)
    set_tests_properties(worlddata.MapTerrainCanonicalSeeds PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/terrain-canonical-directed.tsv"
                   "${PROJECT_BINARY_DIR}/fixtures/map/terrain-canonical-directed.tsv" COPYONLY)
    configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/terrain-canonical.tsv"
                   "${PROJECT_BINARY_DIR}/fixtures/map/terrain-canonical.tsv" COPYONLY)
endif()

target_sources(khaoz_native_worlddata_objects PRIVATE
    map/terrain_feather_index.cpp map/terrain_line.cpp map/terrain_outlines.cpp map/terrain_seam.cpp map/terrain_sheets.cpp)
if(BUILD_TESTING)
    set(terrain_outline_test "${PROJECT_SOURCE_DIR}/tests/test_map_terrain_outlines.cpp")
    target_sources(khaoz_native_worlddata_tests PRIVATE "${terrain_outline_test}")
    set_property(SOURCE "${terrain_outline_test}" APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})
    khaoz_add_doctest(worlddata.MapTerrainOutlines 5 --test-suite=map_terrain_outlines)
    set_tests_properties(worlddata.MapTerrainOutlines PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/terrain-outlines.tsv"
                   "${PROJECT_BINARY_DIR}/fixtures/map/terrain-outlines.tsv" COPYONLY)
endif()

target_sources(khaoz_native_worlddata_objects PRIVATE map/terrain_mesh.cpp)
if(BUILD_TESTING)
    set(terrain_mesh_test "${PROJECT_SOURCE_DIR}/tests/test_map_terrain_mesh.cpp")
    target_sources(khaoz_native_worlddata_tests PRIVATE "${terrain_mesh_test}")
    set_property(SOURCE "${terrain_mesh_test}" APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})
    khaoz_add_doctest(worlddata.MapTerrainMesh 3 --test-suite=map_terrain_mesh)
    set_tests_properties(worlddata.MapTerrainMesh PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/terrain-mesh-rows.tsv"
                   "${PROJECT_BINARY_DIR}/fixtures/map/terrain-mesh-rows.tsv" COPYONLY)
    configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/terrain-feather-work.tsv"
                   "${PROJECT_BINARY_DIR}/fixtures/map/terrain-feather-work.tsv" COPYONLY)
endif()

target_sources(khaoz_native_worlddata_objects PRIVATE map/terrain_window.cpp)
set_property(SOURCE map/terrain_window.cpp APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})
if(BUILD_TESTING)
    target_sources(khaoz_native_worlddata_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_terrain_window.cpp")
    set_property(SOURCE "${PROJECT_SOURCE_DIR}/tests/test_map_terrain_window.cpp" APPEND PROPERTY
        COMPILE_OPTIONS ${worlddata_fp_environment_options})
    target_sources(khaoz_native_tiles_allocation_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_terrain_window_memory.cpp")
    khaoz_add_doctest(worlddata.MapTerrainWindow 8 --test-suite=map_terrain_window)
    khaoz_add_doctest(worlddata.MapTerrainWindowAllocations 1 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=map_terrain_window_allocations)
    set_tests_properties(worlddata.MapTerrainWindow PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/terrain-window.tsv"
                   "${PROJECT_BINARY_DIR}/fixtures/map/terrain-window.tsv" COPYONLY)
endif()

target_sources(khaoz_native_worlddata_objects PRIVATE map/terrain_partition.cpp)
set_property(SOURCE map/terrain_partition.cpp APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})
if(BUILD_TESTING)
    target_sources(khaoz_native_worlddata_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_terrain_partition.cpp")
    target_sources(khaoz_native_tiles_allocation_tests PRIVATE
        "${PROJECT_SOURCE_DIR}/tests/test_map_terrain_partition.cpp")
    khaoz_add_doctest(worlddata.MapTerrainPartition 1 --test-suite=map_terrain_partition)
    khaoz_add_doctest(worlddata.MapTerrainPartitionAllocations 1 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=map_terrain_partition_allocations)
    set_tests_properties(worlddata.MapTerrainPartition PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/terrain-partitions.tsv"
                   "${PROJECT_BINARY_DIR}/fixtures/map/terrain-partitions.tsv" COPYONLY)
endif()

target_sources(khaoz_native_worlddata_objects PRIVATE
    map/scene_capture_checks.cpp map/scene_demand.cpp map/scene_foliage_capture.cpp map/scene_generation.cpp
    map/scene_foliage_index.cpp map/scene_foliage_metadata.cpp map/scene_foliage_window.cpp
    map/scene_ground_search.cpp map/scene_merge.cpp map/scene_owner_capture.cpp map/scene_owners.cpp
    map/scene_roofs.cpp map/scene_spatial_index.cpp)
foreach(source map/scene_demand.cpp map/scene_foliage_capture.cpp map/scene_generation.cpp map/scene_ground_search.cpp
               map/scene_owner_capture.cpp map/scene_spatial_index.cpp map/scene_foliage_window.cpp)
    set_property(SOURCE "${source}" APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})
endforeach()
if(BUILD_TESTING)
    target_sources(khaoz_native_worlddata_tests PRIVATE
        "${PROJECT_SOURCE_DIR}/tests/test_map_scene_generation.cpp" "${PROJECT_SOURCE_DIR}/tests/test_map_scene_demand.cpp")
    target_sources(khaoz_native_tiles_allocation_tests PRIVATE
        "${PROJECT_SOURCE_DIR}/tests/test_map_scene_generation_memory.cpp")
    khaoz_add_doctest(worlddata.MapSceneGeneration 1 --test-suite=map_scene_generation)
    khaoz_add_doctest(worlddata.MapSceneDemand 2 --test-suite=map_scene_demand)
    khaoz_add_doctest(worlddata.MapSceneGenerationAllocations 5 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=map_scene_generation_allocations)
    khaoz_add_doctest(worlddata.MapScenePlantChunkAllocations 2 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=map_scene_plant_chunk_allocations)
    set_tests_properties(worlddata.MapSceneGeneration worlddata.MapSceneDemand worlddata.MapSceneGenerationAllocations
        worlddata.MapScenePlantChunkAllocations
        PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    foreach(fixture scene-generation.tsv scene-demand.tsv)
        configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/${fixture}"
                       "${PROJECT_BINARY_DIR}/fixtures/map/${fixture}" COPYONLY)
    endforeach()
endif()

if(BUILD_TESTING)
    set(foliage_metadata_test "${PROJECT_SOURCE_DIR}/tests/test_map_scene_foliage_metadata.cpp")
    target_sources(khaoz_native_map_seed_tests PRIVATE "${foliage_metadata_test}")
    set_property(SOURCE "${foliage_metadata_test}" APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})
    khaoz_add_doctest(worlddata.MapSceneFoliageMetadataSeeds 1 TARGET khaoz_native_map_seed_tests
        --test-suite=map_scene_foliage_metadata_seeds)
    set_tests_properties(worlddata.MapSceneFoliageMetadataSeeds PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/scene-foliage-metadata.tsv"
                   "${PROJECT_BINARY_DIR}/fixtures/map/scene-foliage-metadata.tsv" COPYONLY)
endif()

if(BUILD_TESTING)
    set(foliage_window_test "${PROJECT_SOURCE_DIR}/tests/test_map_scene_foliage_window.cpp")
    target_sources(khaoz_native_map_seed_tests PRIVATE "${foliage_window_test}")
    set_property(SOURCE "${foliage_window_test}" APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})
    khaoz_add_doctest(worlddata.MapSceneFoliageWindowSeeds 3 TARGET khaoz_native_map_seed_tests
        --test-suite=map_scene_foliage_window_seeds)
    set_tests_properties(worlddata.MapSceneFoliageWindowSeeds PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/scene-foliage-demand.tsv"
                   "${PROJECT_BINARY_DIR}/fixtures/map/scene-foliage-demand.tsv" COPYONLY)
endif()

target_sources(khaoz_native_worlddata_objects PRIVATE
    map/foliage_pack.cpp map/foliage_pack_source.cpp map/scene_foliage_acquire.cpp)
set_property(SOURCE map/scene_foliage_acquire.cpp APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})
if(BUILD_TESTING)
    target_sources(khaoz_native_worlddata_tests PRIVATE
        "${PROJECT_SOURCE_DIR}/tests/test_map_foliage_pack.cpp" "${PROJECT_SOURCE_DIR}/tests/test_map_scene_foliage.cpp")
    target_sources(khaoz_native_tiles_allocation_tests PRIVATE
        "${PROJECT_SOURCE_DIR}/tests/test_map_foliage_pack_memory.cpp")
    khaoz_add_doctest(worlddata.MapFoliagePack 2 --test-suite=map_foliage_pack)
    khaoz_add_doctest(worlddata.MapFoliagePackSeeds 1 TARGET khaoz_native_map_seed_tests --test-suite=map_foliage_pack_seeds)
    khaoz_add_doctest(worlddata.MapFoliagePackAllocations 1 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=map_foliage_pack_allocations)
    khaoz_add_doctest(worlddata.MapSceneFoliage 3 --test-suite=map_scene_foliage)
    set_tests_properties(worlddata.MapFoliagePack worlddata.MapFoliagePackSeeds worlddata.MapFoliagePackAllocations
        worlddata.MapSceneFoliage
        PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    foreach(fixture foliage-packs.tsv scene-foliage.tsv foliage-continuation-map.tsv foliage-continuation.tsv)
        configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/${fixture}"
                       "${PROJECT_BINARY_DIR}/fixtures/map/${fixture}" COPYONLY)
    endforeach()
endif()

target_sources(khaoz_native_worlddata_objects PRIVATE
    map/map_expansion.cpp map/map_expansion_input.cpp map/map_foliage_owners.cpp)
set_property(SOURCE map/map_expansion.cpp APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})
if(BUILD_TESTING)
    target_sources(khaoz_native_worlddata_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_expansion.cpp")
    khaoz_add_doctest(worlddata.MapExpansion 4 --test-suite=map_expansion)
    set_tests_properties(worlddata.MapExpansion PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    foreach(fixture complete-expansion.tsv complete-expansion-refusals.tsv)
        configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/${fixture}"
                       "${PROJECT_BINARY_DIR}/fixtures/map/${fixture}" COPYONLY)
    endforeach()
endif()

target_sources(khaoz_native_worlddata_objects PRIVATE map/scene_acquisition.cpp map/scene_effective_input.cpp map/scene_paint.cpp
    map/scene_witness.cpp map/scoped_scene.cpp
    map/scene_acquisition_admission.cpp map/scene_preparation_inventory.cpp map/scene_dependency_store.cpp
    map/scene_bound_preparation.cpp)
target_sources(khaoz_native_worlddata_objects PRIVATE map/placement_cell_scene.cpp)
set_property(SOURCE map/scene_acquisition.cpp map/placement_cell_scene.cpp APPEND PROPERTY COMPILE_OPTIONS
    ${worlddata_fp_environment_options})
if(BUILD_TESTING)
    target_sources(khaoz_native_worlddata_tests PRIVATE
        "${PROJECT_SOURCE_DIR}/tests/map_scene_window_trace.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_scene_acquisition.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_scene_stored_windows.cpp")
    target_sources(khaoz_native_tiles_allocation_tests PRIVATE
        "${PROJECT_SOURCE_DIR}/tests/test_map_scene_acquisition_memory.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_scene_growth.cpp")
    set_property(SOURCE "${PROJECT_SOURCE_DIR}/tests/map_scene_window_trace.cpp"
        APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})
    khaoz_add_doctest(worlddata.MapSceneAcquisition 10 --test-suite=map_scene_acquisition)
    khaoz_add_doctest(worlddata.MapSceneAcquisitionSeeds 23 TARGET khaoz_native_map_seed_tests
        --test-suite=map_scene_acquisition_seeds)
    khaoz_add_doctest(worlddata.MapSceneSharedByteCeilings 1 TARGET khaoz_native_map_seed_tests
        --test-suite=map_scene_shared_byte_ceilings)
    set_tests_properties(worlddata.MapSceneSharedByteCeilings PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    foreach(fixture cave river rooms shore stacked yard)
        configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/scene-shared-bytes-${fixture}.tsv"
                       "${PROJECT_BINARY_DIR}/fixtures/map/scene-shared-bytes-${fixture}.tsv" COPYONLY)
    endforeach()
    khaoz_add_doctest(worlddata.MapSceneAcquisitionAllocations 5 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=map_scene_acquisition_allocations)
    configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/scene-growth.tsv"
                   "${PROJECT_BINARY_DIR}/fixtures/map/scene-growth.tsv" COPYONLY)
    file(GLOB_RECURSE scene_growth CONFIGURE_DEPENDS RELATIVE "${PROJECT_SOURCE_DIR}/tests/fixtures/map/scene-growth"
        "${PROJECT_SOURCE_DIR}/tests/fixtures/map/scene-growth/*")
    foreach(file IN LISTS scene_growth)
        configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/scene-growth/${file}"
                       "${PROJECT_BINARY_DIR}/fixtures/map/scene-growth/${file}" COPYONLY)
    endforeach()
    set_tests_properties(worlddata.MapSceneAcquisition worlddata.MapSceneAcquisitionSeeds
        worlddata.MapSceneAcquisitionAllocations PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    foreach(fixture border cave far-record ledge localized-admission parted porch river rooms rows seats slot-bytes slot-selected-resources slots shore stacked tower
        uneven-cells yard damage foliage limits village)
        configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/scene-windows-${fixture}.tsv"
                       "${PROJECT_BINARY_DIR}/fixtures/map/scene-windows-${fixture}.tsv" COPYONLY)
    endforeach()
    target_sources(khaoz_native_worlddata_tests PRIVATE
        "${PROJECT_SOURCE_DIR}/tests/test_map_scene_shared_admission.cpp")
    khaoz_add_doctest(worlddata.MapSceneSharedAdmission 5 --test-suite=map_scene_shared_admission)
    set_tests_properties(worlddata.MapSceneSharedAdmission PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/scene-shared-admission.tsv"
                   "${PROJECT_BINARY_DIR}/fixtures/map/scene-shared-admission.tsv" COPYONLY)
endif()

target_sources(khaoz_native_worlddata_objects PRIVATE
    map/scene_foliage_kernel.cpp map/scene_foliage_clearance.cpp
    map/plant_binding_band.cpp map/plant_compact_budget.cpp map/plant_dependencies.cpp
    map/plant_ledger.cpp map/scene_plant_area.cpp map/scene_plant_chunk.cpp map/scene_plant_input.cpp
    map/folder_density.cpp map/folder_ground.cpp map/folder_plant_chunks.cpp map/folder_plant_rows.cpp map/folder_plants.cpp map/folder_read_files.cpp map/folder_reading.cpp map/folder_root.cpp map/folder_scene_loads.cpp
    map/folder_scene_owners.cpp map/folder_scene_paint.cpp map/folder_scene_rows.cpp map/folder_scene_source.cpp
    map/folder_square_ground.cpp
    map/folder_square_capture.cpp map/folder_standing_records.cpp map/room_outline.cpp
    map/scene_manifest.cpp map/window_inputs.cpp map/window_owner.cpp map/window_plants.cpp map/window_preparation.cpp
    map/plant_chunk_summary.cpp map/plant_row_bounds.cpp
    map/flat_array_digest.cpp)
set_property(SOURCE map/scene_foliage_kernel.cpp map/scene_foliage_clearance.cpp map/scene_plant_area.cpp map/scene_plant_chunk.cpp
    map/plant_chunk_summary.cpp map/plant_row_bounds.cpp map/window_plants.cpp
    APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})
if(BUILD_TESTING)
    set(foliage_kernel_test "${PROJECT_SOURCE_DIR}/tests/test_map_scene_foliage_kernel.cpp")
    target_sources(khaoz_native_map_seed_tests PRIVATE "${foliage_kernel_test}")
    set_property(SOURCE "${foliage_kernel_test}" APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})
    khaoz_add_doctest(worlddata.MapSceneFoliageKernelSeeds 1 TARGET khaoz_native_map_seed_tests
        --test-suite=map_scene_foliage_kernel_seeds)
    khaoz_add_doctest(worlddata.MapScenePlantChunkSeeds 2 TARGET khaoz_native_map_seed_tests
        --test-suite=map_scene_plant_chunk_seeds)
    set(plant_window_test "${PROJECT_SOURCE_DIR}/tests/test_map_scene_plant_window.cpp")
    target_sources(khaoz_native_worlddata_tests PRIVATE "${plant_window_test}")
    khaoz_add_doctest(worlddata.MapScenePlantWindowSeeds 1 TARGET khaoz_native_map_seed_tests
        --test-suite=map_scene_plant_window_seeds)
    khaoz_add_doctest(worlddata.MapScenePlantWindow 7 --test-suite=map_scene_plant_window)
    set(plant_summary_test "${PROJECT_SOURCE_DIR}/tests/test_map_plant_chunk_summary.cpp")
    target_sources(khaoz_native_worlddata_tests PRIVATE "${plant_summary_test}")
    khaoz_add_doctest(worlddata.MapPlantChunkSummary 1 --test-suite=map_plant_chunk_summary)
    set(plant_bounds_test "${PROJECT_SOURCE_DIR}/tests/test_map_plant_row_bounds.cpp")
    target_sources(khaoz_native_worlddata_tests PRIVATE "${plant_bounds_test}")
    set_property(SOURCE "${plant_bounds_test}" APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})
    khaoz_add_doctest(worlddata.MapPlantRowBounds 1 --test-suite=map_plant_row_bounds)
    target_sources(khaoz_native_worlddata_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_flat_array_digest.cpp")
    khaoz_add_doctest(worlddata.MapFlatArrayDigest 1 --test-suite=map_flat_array_digest)
    target_sources(khaoz_native_tiles_allocation_tests PRIVATE
        "${PROJECT_SOURCE_DIR}/tests/test_map_scene_plant_window_memory.cpp")
    khaoz_add_doctest(worlddata.MapScenePlantWindowAllocations 2 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=map_scene_plant_window_allocations)
    target_sources(khaoz_native_worlddata_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_prepared_window.cpp")
    khaoz_add_doctest(worlddata.MapPreparedWindow 4 --test-suite=map_prepared_window)
    target_sources(khaoz_native_tiles_allocation_tests PRIVATE
        "${PROJECT_SOURCE_DIR}/tests/test_map_prepared_window_memory.cpp")
    khaoz_add_doctest(worlddata.MapPreparedWindowAllocations 2 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=map_prepared_window_allocations)
    set_tests_properties(worlddata.MapSceneFoliageKernelSeeds worlddata.MapScenePlantChunkSeeds
        worlddata.MapScenePlantWindowAllocations worlddata.MapScenePlantWindowSeeds worlddata.MapScenePlantWindow
        worlddata.MapPlantChunkSummary worlddata.MapPreparedWindow worlddata.MapPreparedWindowAllocations
        PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    # CTest starts these two first, because otherwise the longest tests run alone at the end.
    set_tests_properties(worlddata.MapSceneGenerationAllocations worlddata.MapScenePlantWindowAllocations PROPERTIES COST 100)
    foreach(fixture scene-foliage-kernel.tsv scene-plant-chunks.tsv scene-plant-keys.tsv scene-plant-window.tsv
            plant-chunk-summary.tsv)
        configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/${fixture}"
                       "${PROJECT_BINARY_DIR}/fixtures/map/${fixture}" COPYONLY)
    endforeach()
endif()

target_sources(khaoz_native_worlddata_objects PRIVATE
    map/folder_convert.cpp map/folder_convert_rows.cpp map/folder_convert_ground.cpp map/folder_convert_things.cpp
    map/folder_convert_outlines.cpp map/folder_convert_files.cpp map/folder_check_pins.cpp
    map/folder_check.cpp map/folder_check_files.cpp map/folder_check_links.cpp map/folder_links.cpp
    map/folder_link_texts.cpp map/folder_check_products.cpp map/folder_check_rows.cpp
    map/folder_check_paint.cpp map/folder_check_rooms.cpp map/folder_check_squares.cpp map/folder_check_types.cpp map/folder_check_values.cpp
    map/folder_back_links.cpp map/folder_plant_geometry.cpp map/folder_plant_links.cpp
    map/folder_reach_forms.cpp map/folder_reach_sources.cpp map/folder_paint_reach.cpp
    map/folder_convert_paint.cpp map/folder_ground_weight.cpp map/folder_paint_homes.cpp)
set_property(SOURCE map/folder_convert.cpp map/folder_check.cpp map/folder_check_rooms.cpp map/folder_links.cpp APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})

target_sources(khaoz_native_worlddata_objects PRIVATE map/canonical_text.cpp map/folder_answers.cpp map/folder_areas.cpp map/folder_buildings.cpp map/folder_child_links.cpp map/folder_homes.cpp map/folder_page_set.cpp map/folder_page_sources.cpp map/folder_reach.cpp map/folder_wide_records.cpp map/folder_refusal.cpp
    map/folder_digests.cpp map/folder_lines.cpp map/folder_name_pages.cpp map/folder_names.cpp map/folder_pages.cpp map/folder_pieces.cpp map/folder_row_form.cpp map/folder_settings.cpp
    map/folder_shapes.cpp map/folder_source.cpp map/folder_squares.cpp map/folder_writing.cpp map/map_folder.cpp map/model_digests.cpp map/thing_digests.cpp
    map/folder_library.cpp map/folder_square_plants.cpp map/folder_window_reach.cpp
    map/opened_folder.cpp map/reach_rows.cpp map/shared_pieces.cpp map/square_store.cpp)
set_property(SOURCE map/folder_lines.cpp map/folder_name_pages.cpp map/folder_row_form.cpp map/folder_settings.cpp map/folder_writing.cpp
        map/folder_buildings.cpp map/folder_page_set.cpp map/folder_pages.cpp map/folder_plant_rows.cpp map/folder_square_capture.cpp map/folder_scene_owners.cpp map/folder_scene_rows.cpp map/folder_scene_source.cpp map/folder_standing_records.cpp map/floor_places.cpp map/map_folder.cpp
    APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})
if(BUILD_TESTING)
    target_sources(khaoz_native_worlddata_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_folder_digests.cpp" "${PROJECT_SOURCE_DIR}/tests/test_map_folder_border.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_folder_damage.cpp" "${PROJECT_SOURCE_DIR}/tests/test_map_folder_dense.cpp" "${PROJECT_SOURCE_DIR}/tests/test_map_folder_names.cpp"
        "${PROJECT_SOURCE_DIR}/tests/map_window_plants.cpp" "${PROJECT_SOURCE_DIR}/tests/map_window_product.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_folder_clearing.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_folder_walls.cpp" "${PROJECT_SOURCE_DIR}/tests/test_map_folder_over_no_ground.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_folder_stored_windows.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_folder_ends.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_folder_owners.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_folder_pages.cpp" "${PROJECT_SOURCE_DIR}/tests/test_map_folder_read.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_folder_library.cpp" "${PROJECT_SOURCE_DIR}/tests/test_map_folder_plants.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_folder_sharing.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_folder_squares.cpp" "${PROJECT_SOURCE_DIR}/tests/test_map_folder_window.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_folder_writing.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_folder_convert.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_folder_convert_outlines.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_folder_convert_homes.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_folder_paint_homes.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_folder_convert_scene.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_folder_check.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_folder_check_rooms.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_folder_links.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_folder_convert_refusals.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_folder_convert_files.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_folder_forms.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_folder_record_borders.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_folder_search_boxes.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_folder_plant_pages.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_folder_convert_plants.cpp")
    set_property(SOURCE "${PROJECT_SOURCE_DIR}/tests/test_map_folder_digests.cpp" "${PROJECT_SOURCE_DIR}/tests/test_map_folder_border.cpp" "${PROJECT_SOURCE_DIR}/tests/test_map_folder_check.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_folder_search_boxes.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_folder_convert_scene.cpp" "${PROJECT_SOURCE_DIR}/tests/test_map_folder_plant_pages.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_folder_links.cpp" "${PROJECT_SOURCE_DIR}/tests/test_map_folder_values.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_folder_memory.cpp" "${PROJECT_SOURCE_DIR}/tests/test_map_folder_over_no_ground.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_folder_plants.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_folder_names.cpp" "${PROJECT_SOURCE_DIR}/tests/test_map_folder_read.cpp"
        "${PROJECT_SOURCE_DIR}/tests/map_window_product.cpp" APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})
    khaoz_add_doctest(worlddata.MapFolderDigests 10 --test-suite=map_folder_digests)
    khaoz_add_doctest(worlddata.MapFolderRead 12 --test-suite=map_folder_read)
    khaoz_add_doctest(worlddata.MapFolderLibrary 12 --test-suite=map_folder_library)
    khaoz_add_doctest(worlddata.MapFolderDamage 9 --test-suite=map_folder_damage)
    khaoz_add_doctest(worlddata.MapFolderSquares 16 --test-suite=map_folder_squares)
    khaoz_add_doctest(worlddata.MapFolderWriting 4 --test-suite=map_folder_writing)
    khaoz_add_doctest(worlddata.MapFolderForms 5 --test-suite=map_folder_forms)
    khaoz_add_doctest(worlddata.MapFolderPlantPages 4 --test-suite=map_folder_plant_pages)
    khaoz_add_doctest(worlddata.MapFolderRecordBorders 6 --test-suite=map_folder_record_borders)
    khaoz_add_doctest(worlddata.MapFolderSearchBoxes 7 --test-suite=map_folder_search_boxes)
    set_tests_properties(worlddata.MapFolderForms worlddata.MapFolderPlantPages worlddata.MapFolderRecordBorders worlddata.MapFolderSearchBoxes PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    khaoz_add_doctest(worlddata.MapFolderConvert 21 --test-suite=map_folder_convert)
    khaoz_add_doctest(worlddata.MapFolderPaintHomes 12 --test-suite=map_folder_paint_homes)
    khaoz_add_doctest(worlddata.MapFolderConvertPlants 5 --test-suite=map_folder_convert_plants)
    khaoz_add_doctest(worlddata.MapFolderConvertFiles 4 --test-suite=map_folder_convert_files)
    khaoz_add_doctest(worlddata.MapFolderCheck 7 --test-suite=map_folder_check)
    khaoz_add_doctest(worlddata.MapFolderCheckRooms 5 --test-suite=map_folder_check_rooms)
    khaoz_add_doctest(worlddata.MapFolderConvertScene 8 --test-suite=map_folder_convert_scene)
    khaoz_add_doctest(worlddata.MapFolderLinks 20 --test-suite=map_folder_links)
    set_tests_properties(worlddata.MapFolderPaintHomes worlddata.MapFolderConvertFiles worlddata.MapFolderConvertPlants worlddata.MapFolderCheck worlddata.MapFolderCheckRooms worlddata.MapFolderConvertScene worlddata.MapFolderLinks PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    target_sources(khaoz_native_map_seed_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_map_folder_convert_seeds.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_folder_values.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_reach_rows_seeds.cpp")
    khaoz_add_doctest(worlddata.MapReachRowsSeeds 2 TARGET khaoz_native_map_seed_tests
        --test-suite=map_reach_rows_seeds)
    set_tests_properties(worlddata.MapReachRowsSeeds PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    khaoz_add_doctest(worlddata.MapFolderValueSeeds 1 TARGET khaoz_native_map_seed_tests
        --test-suite=map_folder_value_seeds)
    set_tests_properties(worlddata.MapFolderValueSeeds PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    khaoz_add_doctest(worlddata.MapFolderConvertSeeds 1 TARGET khaoz_native_map_seed_tests
        --test-suite=map_folder_convert_seeds)
    set_tests_properties(worlddata.MapFolderConvertSeeds PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/format-10-conversion-seeds.tsv"
        "${PROJECT_BINARY_DIR}/fixtures/map/format-10-conversion-seeds.tsv" COPYONLY)
    khaoz_add_doctest(worlddata.MapFolderPages 15 --test-suite=map_folder_pages)
    khaoz_add_doctest(worlddata.MapFolderBorder 11 --test-suite=map_folder_border)
    khaoz_add_doctest(worlddata.MapFolderDense 2 --test-suite=map_folder_dense)
    khaoz_add_doctest(worlddata.MapFolderNames 7 --test-suite=map_folder_names)
    khaoz_add_doctest(worlddata.MapFolderEnds 7 --test-suite=map_folder_ends)
    khaoz_add_doctest(worlddata.MapFolderOwners 13 --test-suite=map_folder_owners)
    khaoz_add_doctest(worlddata.MapFolderPlants 12 --test-suite=map_folder_plants)
    khaoz_add_doctest(worlddata.MapFolderClearing 6 --test-suite=map_folder_clearing)
    khaoz_add_doctest(worlddata.MapFolderWalls 4 --test-suite=map_folder_walls)
    khaoz_add_doctest(worlddata.MapFolderOverNoGround 14 --test-suite=map_folder_over_no_ground)
    khaoz_add_doctest(worlddata.MapFolderStoredWindows 2 --test-suite=map_folder_stored_windows)
    khaoz_add_doctest(worlddata.MapFolderSharing 8 --test-suite=map_folder_sharing)
    khaoz_add_doctest(worlddata.MapFolderWindow 31 --test-suite=map_folder_window)
    target_sources(khaoz_native_tiles_allocation_tests PRIVATE
        "${PROJECT_SOURCE_DIR}/tests/test_map_folder_memory.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_folder_library_memory.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_folder_sharing_memory.cpp"
        "${PROJECT_SOURCE_DIR}/tests/map_window_product.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_reach_rows_memory.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_map_folder_convert_allocations.cpp")
    set_property(SOURCE "${PROJECT_SOURCE_DIR}/tests/test_map_folder_convert_allocations.cpp"
        APPEND PROPERTY COMPILE_OPTIONS ${worlddata_fp_environment_options})
    khaoz_add_doctest(worlddata.MapFolderConvertAllocations 4 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=map_folder_convert_allocations)
    set_tests_properties(worlddata.MapFolderConvertAllocations PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    khaoz_add_doctest(worlddata.MapFolderMemory 26 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=map_folder_memory)
    khaoz_add_doctest(worlddata.MapFolderLibraryMemory 7 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=map_folder_library_memory)
    khaoz_add_doctest(worlddata.MapReachRowsMemory 4 TARGET khaoz_native_tiles_allocation_tests
        --test-suite=map_reach_rows_memory)
    set_tests_properties(worlddata.MapFolderLibraryMemory worlddata.MapReachRowsMemory PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    set_tests_properties(worlddata.MapFolderDigests worlddata.MapFolderRead worlddata.MapFolderLibrary worlddata.MapFolderDamage
        worlddata.MapFolderSquares worlddata.MapFolderWriting worlddata.MapFolderConvert worlddata.MapFolderPages worlddata.MapFolderBorder worlddata.MapFolderDense worlddata.MapFolderNames worlddata.MapFolderEnds worlddata.MapFolderOwners worlddata.MapFolderPlants worlddata.MapFolderClearing worlddata.MapFolderWalls worlddata.MapFolderOverNoGround worlddata.MapFolderStoredWindows worlddata.MapFolderSharing worlddata.MapFolderWindow worlddata.MapFolderMemory PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/unpacked-marker.tsv"
        "${PROJECT_BINARY_DIR}/fixtures/map/unpacked-marker.tsv" COPYONLY)
    configure_file("${PROJECT_SOURCE_DIR}/../docs/design/MAP-FOLDER-FORMAT.md"
        "${PROJECT_BINARY_DIR}/docs/MAP-FOLDER-FORMAT.md" COPYONLY)
    foreach(fixture folder-border.tsv folder-names.tsv)
        configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/${fixture}"
            "${PROJECT_BINARY_DIR}/fixtures/map/${fixture}" COPYONLY)
    endforeach()
    file(GLOB_RECURSE folder_files CONFIGURE_DEPENDS RELATIVE "${PROJECT_SOURCE_DIR}/tests/fixtures/map/format-10"
        "${PROJECT_SOURCE_DIR}/tests/fixtures/map/format-10/*")
    foreach(file IN LISTS folder_files)
        configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/map/format-10/${file}"
                       "${PROJECT_BINARY_DIR}/fixtures/map/format-10/${file}" COPYONLY)
    endforeach()
endif()
