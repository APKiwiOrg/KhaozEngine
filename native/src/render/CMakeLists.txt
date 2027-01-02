if(NOT "gpu" IN_LIST KHAOZ_NATIVE_DOMAINS)
    message(FATAL_ERROR "The render native domain requires the gpu domain")
endif()

add_library(khaoz_render_objects OBJECT
    ambient_occlusion_fallback.cpp
    ambient_occlusion_images.cpp
    ambient_occlusion_pass.cpp
    beam_images.cpp
    billboard_images.cpp
    asset_staging.cpp
    asset_store.cpp
    asset_textures.cpp
    assets_abi.cpp
    cascade_depth_routes.cpp
    cascade_foliage.cpp
    cascade_skins.cpp
    compute_pipeline.cpp
    deformed_skin_pass.cpp
    directional_cascade_images.cpp
    directional_cascade_math.cpp
    directional_shadow_casters.cpp
    directional_shadow_pass.cpp
    effect_rows.cpp
    fogged_effect_pass.cpp
    environment_images.cpp
    foliage_anchors.cpp
    foliage_batches.cpp
    foliage_images.cpp
    foliage_pass.cpp
    foliage_rest_pose.cpp
    frame_feature_admission.cpp
    frame_output_signature.cpp
    frame_packers.cpp
    debug_vertex_pass.cpp
    frame_packet.cpp
    frame_packet_digest.cpp
    frame_pipelines.cpp
    frame_recording.cpp
    frame_recording_passes.cpp
    frame_targets.cpp
    trail_images.cpp
    gfx/device.cpp
    gfx/readback.cpp
    gfx/recorder.cpp
    gltf/gltf_abi.cpp
    gltf/gltf_abi_layout.cpp
    gltf/gltf_read.cpp
    gltf/gltf_result.cpp
    gltf/gltf_surfaces.cpp
    gltf/accessor_layout.cpp
    gltf/accessor_scans.cpp
    gltf/accessor_values.cpp
    gltf/animations.cpp
    gltf/content_checks.cpp
    gltf/document.cpp
    gltf/geometry.cpp
    gltf/geometry_budget.cpp
    gltf/geometry_streams.cpp
    gltf/glb.cpp
    gltf/json_tree_checks.cpp
    gltf/json_values.cpp
    gltf/materials.cpp
    gltf/matrix_checks.cpp
    gltf/node_checks.cpp
    gltf/primitive_checks.cpp
    gltf/read_geometry.cpp
    gltf/read_scene.cpp
    gltf/read_surfaces.cpp
    gltf/rig_checks.cpp
    gltf/skeleton.cpp
    gltf/skeleton_sort.cpp
    gltf/skin_budget.cpp
    gltf/skinned_geometry.cpp
    gltf/skinned_plan.cpp
    gltf/tangent_directions.cpp
    gltf/uri.cpp
    gltf/weld_key.cpp
    gltf/weld_mesh.cpp
    gltf/world_matrices.cpp
    ground_decal_images.cpp
    ground_decal_pass.cpp
    ground_materials.cpp
    ground_pass.cpp
    interior_cut_image.cpp
    interior_cut_pass.cpp
    interior_fields.cpp
    lighting_clusters.cpp
    material_sets.cpp
    mesh_water_domain.cpp
    motion_poses.cpp
    outline_images.cpp
    outline_masks.cpp
    outline_pass.cpp
    outline_pose_buffers.cpp
    outline_poses.cpp
    outline_rows.cpp
    overlay_mesh_images.cpp
    overlay_mesh_pass.cpp
    pass_resources.cpp
    p1_display_lines.cpp
    p1_post_passes.cpp
    p1_world_passes.cpp
    p4_environment_passes.cpp
    p4_output_passes.cpp
    p4_screen_effects.cpp
    screen_effect_images.cpp
    temporal_count_probe.cpp
    temporal_debug_view.cpp
    temporal_fine_route.cpp
    temporal_history.cpp
    temporal_resolve_images.cpp
    temporal_resolve_passes.cpp
    temporal_state.cpp
    texture_arrays.cpp
    textured_billboard_images.cpp
    textured_billboard_pass.cpp
    particle_images.cpp
    particle_pass.cpp
    water_bounded_draws.cpp
    water_bounded_images.cpp
    water_caustic_images.cpp
    water_caustic_plan.cpp
    water_clipmap.cpp
    water_clipmap_buffers.cpp
    water_caustic_pass.cpp
    water_column_copy.cpp
    water_fields.cpp
    water_images.cpp
    water_ocean_pass.cpp
    water_pass.cpp
    water_surface_window.cpp
    water_volume_bounds.cpp
    water_volume_clusters.cpp
    point_caster_index.cpp
    point_cluster_grid.cpp
    point_cluster_ranges.cpp
    point_light_clusters.cpp
    point_light_images.cpp
    point_light_pass.cpp
    point_shadow_atlases.cpp
    point_shadow_casters.cpp
    point_shadow_faces.cpp
    point_shadow_foliage.cpp
    point_shadow_geometry.cpp
    point_shadow_pass.cpp
    point_shadow_schedule.cpp
    point_shadow_signatures.cpp
    point_shadow_skins.cpp
    point_shadow_slots.cpp
    post_chain_targets.cpp
    post_filter_images.cpp
    p4_post_chain.cpp
    program_layouts.cpp
    program_table.cpp
    recorded_frame_diagnostics.cpp
    recording_meshes.cpp
    renderer_abi.cpp
    resource_registry.cpp
    rigid_binding_table.cpp
    rigid_packer.cpp
    rigid_resources.cpp
    rigid_run_draws.cpp
    silhouette_images.cpp
    silhouette_pass.cpp
    skin_deform.cpp
    skin_motion_upload.cpp
    skin_pass.cpp
    skinned_assets.cpp
    skinned_geometry_pass.cpp
    skinned_material_sets.cpp
    skinned_packer.cpp
    skinned_rows.cpp
    skinned_upload.cpp
    staged_assets.cpp
    staged_buffer.cpp
    transparent_model_pipeline.cpp
    vertex_scan.cpp
    animation/animation_abi.cpp
    animation/clocks.cpp
    animation/evaluate.cpp
    animation/pose_math.cpp
    animation/pose_passes.cpp
    animation/registry.cpp
    animation/step.cpp
    animation/storage.cpp)
if(MSVC)
    set(render_packer_fp /fp:precise)
else()
    set(render_packer_fp -fno-fast-math -ffp-contract=off)
endif()
set_source_files_properties(temporal_state.cpp temporal_resolve_images.cpp ambient_occlusion_images.cpp frame_packers.cpp ground_decal_images.cpp water_images.cpp water_clipmap.cpp screen_effect_images.cpp rigid_packer.cpp environment_images.cpp directional_cascade_images.cpp directional_cascade_math.cpp
    directional_shadow_casters.cpp point_cluster_grid.cpp point_cluster_ranges.cpp point_light_clusters.cpp
    point_light_images.cpp point_caster_index.cpp point_shadow_geometry.cpp point_shadow_casters.cpp point_shadow_pass.cpp
    skin_deform.cpp skinned_packer.cpp cascade_skins.cpp lighting_clusters.cpp water_volume_bounds.cpp
    water_caustic_images.cpp water_caustic_plan.cpp water_surface_window.cpp
    beam_images.cpp billboard_images.cpp trail_images.cpp overlay_mesh_images.cpp textured_billboard_images.cpp particle_images.cpp
    silhouette_images.cpp outline_images.cpp foliage_anchors.cpp foliage_images.cpp cascade_foliage.cpp point_shadow_foliage.cpp
    gltf/geometry_streams.cpp gltf/tangent_directions.cpp gltf/weld_key.cpp gltf/weld_mesh.cpp
    animation/clocks.cpp animation/evaluate.cpp animation/pose_math.cpp animation/storage.cpp animation/step.cpp
    animation/pose_passes.cpp animation/pose_passes_fma.cpp
    "${PROJECT_SOURCE_DIR}/tests/test_render_animation.cpp" "${PROJECT_SOURCE_DIR}/tests/test_render_animation_trig.cpp"
    "${PROJECT_SOURCE_DIR}/tests/render_animation_trig_probe.cpp"
    PROPERTIES COMPILE_OPTIONS "${render_packer_fp}")
if(MSVC)
    set(render_fp_environment /fp:precise "/FI${PROJECT_SOURCE_DIR}/src/common/fp_environment.hpp")
else()
    set(render_fp_environment -ffp-contract=off -frounding-math)
endif()
set_source_files_properties(gltf/accessor_scans.cpp gltf/accessor_values.cpp gltf/animations.cpp gltf/document.cpp
    gltf/geometry.cpp gltf/json_values.cpp gltf/materials.cpp gltf/matrix_checks.cpp gltf/node_checks.cpp
    gltf/primitive_checks.cpp gltf/skeleton.cpp gltf/skinned_geometry.cpp gltf/world_matrices.cpp
    point_shadow_signatures.cpp
    PROPERTIES COMPILE_OPTIONS "${render_fp_environment}")

target_sources(khaoz_render_objects PRIVATE mesh_outline_normals.cpp)
set_source_files_properties(mesh_outline_normals.cpp PROPERTIES COMPILE_OPTIONS "${render_fp_environment}")
if(BUILD_TESTING)
    target_sources(khaoz_native_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_render_mesh_outline_normals.cpp")
    khaoz_add_doctest(render.Cpu.MeshOutlineNormals 2 --test-suite=RenderMeshOutlineNormals)
endif()

include(producers/producers.cmake)
include(canvas/canvas.cmake)
include(text/text.cmake)

set_target_properties(khaoz_render_objects PROPERTIES POSITION_INDEPENDENT_CODE ON)
target_include_directories(khaoz_render_objects PRIVATE "${PROJECT_SOURCE_DIR}/include" "${PROJECT_SOURCE_DIR}/src")
target_link_libraries(khaoz_render_objects PRIVATE khaoz_native_warnings Threads::Threads)
target_sources(khaoz_native_objects INTERFACE $<TARGET_OBJECTS:khaoz_render_objects>)
target_link_libraries(khaoz_native_objects INTERFACE Threads::Threads)

# cl makes the fused pose loops slower than C#, so Windows builds their file, and the trig probe, with clang-cl.
if(MSVC)
    include("${PROJECT_SOURCE_DIR}/cmake/ClangClSubBuild.cmake")
    khaoz_add_clang_cl_sub_build(render-pose-passes "${CMAKE_CURRENT_LIST_DIR}/animation/windows" CXX
        khaoz_pose_passes khaoz_pose_passes_probe)
    target_link_libraries(khaoz_native_objects INTERFACE khaoz_pose_passes)
else()
    target_sources(khaoz_render_objects PRIVATE animation/pose_passes_fma.cpp)
endif()

if(BUILD_TESTING)
    target_sources(khaoz_native_tests PRIVATE
        "${PROJECT_SOURCE_DIR}/tests/test_render_ambient_occlusion.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_assets.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_directional_cascades.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_environment_packet.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_foliage.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_foliage_shadows.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_frame_outputs.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_gfx.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_gltf_abi.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_gltf_accessors.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_gltf_animations.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_gltf_container.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_gltf_content.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_gltf_coverage.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_gltf_damage.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_gltf_document.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_gltf_geometry.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_gltf_material_parity.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_gltf_parity.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_gltf_refusal_files.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_gltf_skin_budget.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_gltf_skin_parity.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_gltf_skeleton.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_gltf_skinned.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_ground_decals.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_ground_materials.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_highlights.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_interior_cut.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_material_generations.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_material_packet.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_outline_poses.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_packers.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_packet.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_point_lights.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_point_shadow_casters.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_point_shadow_faces.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_point_shadows.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_programs.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_recording_pass.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_recording_slots.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_renderer.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_rigid_binding_table.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_particles.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_screen_effects.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_skin_deform.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_skin_motion.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_skinned_assets.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_skinned_packer.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_staged_assets.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_staged_foliage.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_staged_ground.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_temporal.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_temporal_resolve.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_water.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_water_clipmap.cpp")

    add_executable(khaoz_render_frame_storage_tests
        "${PROJECT_SOURCE_DIR}/tests/doctest_main.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_frame_storage.cpp")
    set_target_properties(khaoz_render_frame_storage_tests PROPERTIES RUNTIME_OUTPUT_DIRECTORY "${PROJECT_BINARY_DIR}")
    target_include_directories(khaoz_render_frame_storage_tests PRIVATE "${PROJECT_SOURCE_DIR}/src")
    target_link_libraries(khaoz_render_frame_storage_tests PRIVATE
        khaoz_native_objects khaoz_native_doctest khaoz_native_warnings)

    add_executable(khaoz_render_animation_tests
        "${PROJECT_SOURCE_DIR}/tests/doctest_main.cpp"
        "${PROJECT_SOURCE_DIR}/tests/counted_allocations.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_animation.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_animation_trig.cpp")
    set_target_properties(khaoz_render_animation_tests PROPERTIES RUNTIME_OUTPUT_DIRECTORY "${PROJECT_BINARY_DIR}")
    target_include_directories(khaoz_render_animation_tests PRIVATE "${PROJECT_SOURCE_DIR}/src")
    target_link_libraries(khaoz_render_animation_tests PRIVATE
        khaoz_native_objects khaoz_native_doctest khaoz_native_warnings)
    if(MSVC)
        target_link_libraries(khaoz_render_animation_tests PRIVATE khaoz_pose_passes_probe)
    else()
        target_sources(khaoz_render_animation_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/render_animation_trig_probe.cpp")
    endif()
    khaoz_add_doctest(render.Cpu.Animation 8 TARGET khaoz_render_animation_tests --test-suite=RenderAnimation)

    khaoz_add_doctest(render.Cpu.RecordingSlots 2 --test-suite=RenderRecordingSlots)
    khaoz_add_doctest(render.Cpu.OutputLayout 2 --test-suite=RenderOutputLayout)
    khaoz_add_doctest(render.Cpu.RigidBindingTable 3 --test-suite=RenderRigidBindingTable)
    khaoz_add_doctest(render.Cpu.Packers 21 --test-suite=RenderPackers)
    khaoz_add_doctest(render.Cpu.SkinnedPacker 6 --test-suite=RenderSkinnedPacker)
    khaoz_add_doctest(render.Cpu.SkinDeform 2 --test-suite=RenderSkinDeform)
    khaoz_add_doctest(render.Cpu.SkinMotion 5 --test-suite=RenderSkinMotion)
    khaoz_add_doctest(render.Cpu.GroundDecals 3 --test-suite=RenderGroundDecals)
    khaoz_add_doctest(render.Cpu.Highlights 7 --test-suite=RenderHighlights)
    khaoz_add_doctest(render.Cpu.InteriorCut 1 --test-suite=RenderInteriorCut)
    khaoz_add_doctest(render.Cpu.Foliage 3 --test-suite=RenderFoliage)
    khaoz_add_doctest(render.Cpu.FoliageShadows 3 --test-suite=RenderFoliageShadows)
    khaoz_add_doctest(render.Cpu.OutlinePoses 6 --test-suite=RenderOutlinePoses)
    khaoz_add_doctest(render.Cpu.AmbientOcclusion 4 --test-suite=RenderAmbientOcclusion)
    khaoz_add_doctest(render.Cpu.Water 15 --test-suite=RenderWater)
    khaoz_add_doctest(render.Cpu.PointLights 4 --test-suite=RenderPointLights)
    khaoz_add_doctest(render.Cpu.PointShadows 6 --test-suite=RenderPointShadows)
    khaoz_add_doctest(render.Cpu.DirectionalCascades 5 --test-suite=RenderDirectionalCascades)
    khaoz_add_doctest(render.Abi.Descriptors 3 --test-suite=RenderAbi)
    khaoz_add_doctest(render.Cpu.GltfAbi 15 --test-suite=RenderGltfAbi)
    khaoz_add_doctest(render.Cpu.GltfAccessors 8 --test-suite=RenderGltfAccessors)
    khaoz_add_doctest(render.Cpu.GltfContainer 6 --test-suite=RenderGltfContainer)
    khaoz_add_doctest(render.Cpu.GltfContent 16 --test-suite=RenderGltfContent)
    khaoz_add_doctest(render.Cpu.GltfCoverage 3 --test-suite=RenderGltfCoverage)
    khaoz_add_doctest(render.Cpu.GltfDamage 3 --test-suite=RenderGltfDamage)
    khaoz_add_doctest(render.Cpu.GltfDocument 9 --test-suite=RenderGltfDocument)
    khaoz_add_doctest(render.Cpu.GltfGeometry 19 --test-suite=RenderGltfGeometry)
    khaoz_add_doctest(render.Cpu.GltfAnimations 6 --test-suite=RenderGltfAnimations)
    khaoz_add_doctest(render.Cpu.GltfSkinBudget 2 --test-suite=RenderGltfSkinBudget)
    khaoz_add_doctest(render.Cpu.GltfSkinParity 1 --test-suite=RenderGltfSkinParity)
    khaoz_add_doctest(render.Cpu.GltfSkinRepositoryModels 1 --test-suite=RenderGltfSkinRepositoryModels)
    khaoz_add_doctest(render.Cpu.GltfSkeleton 5 --test-suite=RenderGltfSkeleton)
    khaoz_add_doctest(render.Cpu.GltfSkinned 6 --test-suite=RenderGltfSkinned)
    khaoz_add_doctest(render.Cpu.GltfGeometryParity 1 --test-suite=RenderGltfGeometryParity)
    khaoz_add_doctest(render.Cpu.GltfGeometryRepositoryModels 1 --test-suite=RenderGltfGeometryRepositoryModels)
    khaoz_add_doctest(render.Cpu.GltfMaterialParity 1 --test-suite=RenderGltfMaterialParity)
    khaoz_add_doctest(render.Cpu.GltfMaterialRepositoryModels 1 --test-suite=RenderGltfMaterialRepositoryModels)

    # Its own program, because it replaces operator new to make allocations fail.
    add_executable(khaoz_render_gltf_memory_tests
        "${PROJECT_SOURCE_DIR}/tests/doctest_main.cpp" "${PROJECT_SOURCE_DIR}/tests/counted_allocations.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_gltf_memory.cpp")
    set_target_properties(khaoz_render_gltf_memory_tests PROPERTIES RUNTIME_OUTPUT_DIRECTORY "${PROJECT_BINARY_DIR}")
    target_include_directories(khaoz_render_gltf_memory_tests PRIVATE "${PROJECT_SOURCE_DIR}/src")
    target_link_libraries(khaoz_render_gltf_memory_tests PRIVATE
        khaoz_native_objects khaoz_native_doctest khaoz_native_warnings)
    khaoz_add_doctest(render.Cpu.GltfMemory 3 TARGET khaoz_render_gltf_memory_tests --test-suite=RenderGltfMemory)

    foreach(fixture built.txt repository-models.txt arm-fused.txt sse-fused.txt sse-plain.txt
                    textures/white-pixel.png models/cubic.glb
                    models/external-image.glb models/indices-u32.glb models/normalised.glb models/numbers.glb
                    models/sparse.glb models/geometry-colors.glb models/geometry-modes.glb
                    models/geometry-placement.glb models/geometry-quantized.glb models/geometry-unused-node.glb
                    models/geometry-vec3-tangents.glb
                    skin-arm-fused.txt skin-sse-fused.txt skin-sse-plain.txt
                    skin-models/clips-pointer-missing.glb skin-models/clips-pointer.glb skin-models/skin-sparse-binds.glb
                    skin-models/clips.glb skin-models/skeleton-17.glb skin-models/skeleton-300.glb
                    skin-models/skeleton-40.glb skin-models/skeleton-fallback.glb skin-models/skeleton-heap.glb
                    skin-models/skeleton-reflection.glb skin-models/skeleton-small-scales.glb
                    skin-models/skin-different-skins.glb skin-models/skin-float.glb skin-models/skin-no-node-skin.glb
                    skin-models/skin-u16.glb skin-models/skin-u8.glb skin-models/skin-zero.glb
                    refused.txt refusal-models/index-restart.glb
                    materials.txt material-models/material-channels.glb material-models/material-images.glb
                    material-models/material-invalid.glb material-models/material-overrides.glb
                    material-models/material-single.glb material-models/material-skinned.glb
                    material-models/material-untextured.glb material-models/material-texture.png
                    "material-models/files/wood a.png")
        configure_file("${PROJECT_SOURCE_DIR}/tests/fixtures/gltf/${fixture}"
                       "${PROJECT_BINARY_DIR}/fixtures/gltf/${fixture}" COPYONLY)
    endforeach()
    khaoz_add_doctest(render.Cpu.GltfParity 1 --test-suite=RenderGltfParity)
    khaoz_add_doctest(render.Cpu.GltfRefusalFiles 1 --test-suite=RenderGltfRefusalFiles)
    khaoz_add_doctest(render.Cpu.GltfRepositoryModels 1 --test-suite=RenderGltfRepositoryModels)
    set_tests_properties(render.Cpu.GltfGeometryParity render.Cpu.GltfGeometryRepositoryModels
                         render.Cpu.GltfSkinParity render.Cpu.GltfSkinRepositoryModels
                         render.Cpu.GltfMaterialParity render.Cpu.GltfMaterialRepositoryModels
                         render.Cpu.GltfParity render.Cpu.GltfRepositoryModels render.Cpu.GltfRefusalFiles
                         PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
    # A build without the models skips, which the required tests refuse on a hosted job.
    set_tests_properties(render.Cpu.GltfRepositoryModels render.Cpu.GltfGeometryRepositoryModels
                         render.Cpu.GltfSkinRepositoryModels render.Cpu.GltfMaterialRepositoryModels
                         PROPERTIES SKIP_RETURN_CODE 77)
    set_source_files_properties("${PROJECT_SOURCE_DIR}/tests/test_render_gltf_parity.cpp"
                                "${PROJECT_SOURCE_DIR}/tests/test_render_gltf_skin_parity.cpp"
                                "${PROJECT_SOURCE_DIR}/tests/test_render_gltf_material_parity.cpp"
                                "${PROJECT_SOURCE_DIR}/tests/test_render_gltf_refusal_files.cpp"
        TARGET_DIRECTORY khaoz_native_tests PROPERTIES COMPILE_DEFINITIONS "KHAOZ_REPOSITORY_ROOT=\"${PROJECT_SOURCE_DIR}/..\"")

    function(khaoz_add_render_driver_tests)
        set(portable)
        if(CMAKE_SYSTEM_NAME STREQUAL "Linux")
            set(portable PORTABLE "${PROJECT_BINARY_DIR}/gpu-ctest/CTestTestfile.cmake")
        endif()

        khaoz_add_doctest(render.Device.TargetPipelines 12 ${portable} --test-suite=RenderTargetPipelines)
        khaoz_add_doctest(render.Device.MaterialGenerations 3 ${portable} --test-suite=RenderMaterialGenerations)
        khaoz_add_doctest(render.Device.RecordingPass 7 ${portable} --test-suite=RenderRecordingPass)
        khaoz_add_doctest(render.Device.PointCasterIndex 6 ${portable} --test-suite=RenderPointCasterIndex)
        khaoz_add_doctest(render.Device.PointFaceRing 1 ${portable} --test-suite=RenderPointFaceRing)
        set_tests_properties(render.Device.TargetPipelines render.Device.MaterialGenerations render.Device.RecordingPass
            render.Device.PointCasterIndex render.Device.PointFaceRing PROPERTIES LABELS gpu-driver)

        khaoz_add_doctest(render.Device.Assets 18 ${portable} --test-suite=RenderAssets)
        khaoz_add_doctest(render.Device.SkinnedAssets 5 ${portable} --test-suite=RenderSkinnedAssets)
        khaoz_add_doctest(render.Device.GroundMaterials 7 ${portable} --test-suite=RenderGroundMaterials)
        khaoz_add_doctest(render.Device.StagedAssets 7 ${portable} --test-suite=RenderStagedAssets)
        khaoz_add_doctest(render.Device.StagedFoliage 4 ${portable} --test-suite=RenderStagedFoliage)
        khaoz_add_doctest(render.Device.StagedGround 4 ${portable} --test-suite=RenderStagedGround)
        set_tests_properties(render.Device.Assets render.Device.SkinnedAssets render.Device.GroundMaterials
            render.Device.StagedAssets render.Device.StagedFoliage render.Device.StagedGround PROPERTIES LABELS gpu-driver)
        khaoz_add_doctest(render.Device.Lifetime 8 ${portable} --test-suite=RenderDevice)
        khaoz_add_doctest(render.Device.FramePacket 22 ${portable} --test-suite=RenderPacket)
        khaoz_add_doctest(render.Device.FrameStorage 7 ${portable} TARGET khaoz_render_frame_storage_tests
            --test-suite=RenderFrameStorage)
        khaoz_add_doctest(render.Device.Gfx 10 ${portable} --test-suite=RenderGfx)
        khaoz_add_doctest(render.Device.CanvasInputs 2 ${portable} --test-suite=CanvasDeviceInputs)
        khaoz_add_doctest(render.Device.CanvasMemory 1 ${portable} TARGET khaoz_render_frame_storage_tests
            --test-suite=CanvasAllocation)
        khaoz_add_doctest(render.Device.CanvasLifetime 10 ${portable} --test-suite=CanvasLifetime)
        set_tests_properties(render.Device.CanvasInputs render.Device.CanvasMemory render.Device.CanvasLifetime
            PROPERTIES LABELS gpu-driver)
        khaoz_add_doctest(render.Device.Programs 7 ${portable} --test-suite=RenderPrograms)
        khaoz_add_doctest(render.Device.Resources 2 ${portable} --test-suite=RenderResources)
        set_tests_properties(render.Device.Lifetime render.Device.FramePacket render.Device.FrameStorage render.Device.Gfx
            render.Device.Programs render.Device.Resources PROPERTIES LABELS gpu-driver)
        if(UNIX)
            khaoz_add_doctest(render.Device.Loss 1 ${portable} --test-suite=RenderDeviceLoss)
            khaoz_add_doctest(render.Device.Destroy 1 ${portable} --test-suite=RenderDeviceDestroy)
            khaoz_add_doctest(render.Device.Limits 2 ${portable} --test-suite=RenderDeviceLimits)
            set_tests_properties(render.Device.Loss render.Device.Destroy render.Device.Limits PROPERTIES LABELS gpu-driver
                ENVIRONMENT "KHAOZ_NATIVE_VULKAN_LOADER=$<TARGET_FILE:khaoz_gpu_wait_fixture>")
            if(portable)
                file(APPEND "${PROJECT_BINARY_DIR}/gpu-ctest/CTestTestfile.cmake"
                    "set_tests_properties(render.Device.Loss render.Device.Destroy render.Device.Limits PROPERTIES ENVIRONMENT \"KHAOZ_NATIVE_VULKAN_LOADER=./libkhaoz_gpu_wait_fixture.so\")\n")
            endif()
        endif()
        if(APPLE)
            target_sources(khaoz_native_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_render_recording_meshes_metal.cpp")
            khaoz_add_doctest(render.Metal.RecordingMeshes 4 --test-suite=RenderRecordingMeshesMetal)
            set_tests_properties(render.Metal.RecordingMeshes PROPERTIES ENVIRONMENT
                "MTL_DEBUG_LAYER=1;MTL_DEBUG_LAYER_ERROR_MODE=assert;MTL_CAPTURE_ENABLED=0;MTL_SHADER_VALIDATION=0")
            khaoz_add_doctest(render.Metal.Assets 6 --test-suite=RenderAssetsMetal)
            set_tests_properties(render.Metal.Assets PROPERTIES ENVIRONMENT
                "MTL_DEBUG_LAYER=1;MTL_DEBUG_LAYER_ERROR_MODE=assert;MTL_CAPTURE_ENABLED=0;MTL_SHADER_VALIDATION=0")
            khaoz_add_doctest(render.Metal.Gfx 7 --test-suite=RenderGfxMetal)
            set_tests_properties(render.Metal.Gfx PROPERTIES ENVIRONMENT
                "MTL_DEBUG_LAYER=1;MTL_DEBUG_LAYER_ERROR_MODE=assert;MTL_CAPTURE_ENABLED=0;MTL_SHADER_VALIDATION=0")
        endif()
    endfunction()

    # The GPU domain initializes the portable CTest roster before other domains can append.
    cmake_language(DEFER DIRECTORY "${PROJECT_SOURCE_DIR}" CALL khaoz_add_render_driver_tests)
endif()
