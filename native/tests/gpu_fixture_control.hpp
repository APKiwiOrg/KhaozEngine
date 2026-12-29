#pragma once

#include <array>
#include <cstdint>

struct gpu_fixture_pipeline_info {
    uint64_t layout;
    uint32_t dynamic_rendering;
    uint32_t color_format;
    uint32_t depth_format;
    uint32_t stencil_format;
};

struct gpu_fixture_depth_rendering {
    float clear_depth;
    uint32_t clear_stencil;
    uint32_t depth_layout;
    uint32_t stencil_layout;
    uint32_t depth_load;
    uint32_t stencil_load;
    uint32_t depth_store;
    uint32_t stencil_store;
    bool attachment_live;
};

struct gpu_fixture_attachment_initialization {
    std::array<float, 4> color;
    float depth;
    uint32_t stencil;
    uint32_t aspects;
    uint32_t base_mip;
    uint32_t mip_count;
    uint32_t base_layer;
    uint32_t layer_count;
};

struct gpu_fixture_buffer_write {
    uint64_t offset;
    uint64_t length;
    bool ordered;
};

struct gpu_fixture_geometry_lifetime {
    bool vertex_live;
    bool index_live;
};

struct gpu_fixture_mipmap_state {
    bool live;
    bool ordered;
    bool pass_broken;
    bool adjacent_blits_ordered;
};

struct gpu_fixture_setup_lifetime {
    bool clear_recorded;
    bool upload_recorded;
    bool submitted;
    bool live;
};

struct gpu_fixture_live_objects {
    uint32_t images;
    uint32_t descriptor_sets;
};

// Every request a renderer made of the device, a refused one included. A delayed failure counts the same requests.
struct gpu_fixture_creations {
    uint32_t images;
    uint32_t buffers;
    uint32_t descriptor_sets;
    uint32_t pipelines;
};

struct gpu_fixture_upload_state {
    bool pool_live;
    bool staging_live;
    bool target_live;
    bool released_by_submitter;
    uint32_t pool_destroys;
    uint32_t staging_destroys;
    uint32_t target_destroys;
    uint32_t device_destroys;
    bool teardown_waited;
    bool released_before_retirement;
};

enum class gpu_fixture_command : uint8_t {
    lose_next_submit,
    fail_next_idle,
    hold_blocking_wait,
    await_blocking_wait,
    release_blocking_wait,
    report_validation_error,
    no_devices,
    reject_adapters,
    require_sync_validation,
    require_validation_off,
    hold_submit,
    await_submit,
    release_submit,
    report_during_submit,
    release_only_waited_submissions,
    disable_float_controls,
    hold_shader_creation,
    await_shader_creation,
    release_shader_creation,
    fail_next_shader_creation,
    observe_shader_modes,
    hold_descriptor_allocation,
    await_descriptor_allocation,
    release_descriptor_allocation,
    fail_next_descriptor_free,
    limit_pipeline_descriptors,
    disable_bgra8_blending,
    attachment_profile,
    observe_next_buffer_write,
    observe_next_vertex_write,
    observe_next_index_write,
    observe_geometry_lifetime,
    vertex_layout_profile,
    observe_transfer_source,
    limit_fragment_storage,
    deny_linear_mipmap_filter,
    deny_mip_transfer_chain,
    observe_mipmap_view,
    deny_mipmap_blit_source,
    deny_mipmap_blit_destination,
    fail_next_device_creation,
    fail_instance_version,
    omit_instance_version,
    limit_instance_version,
    omit_create_instance,
    omit_instance_extensions,
    fail_next_instance_creation,
    omit_instance_layers,
    lose_next_counter_read,
    hold_compute_recording,
    await_compute_recording,
    release_compute_recording,
    limit_compute_dynamic_uniforms,
    limit_compute_stage_images,
    limit_compute_layout_images,
    observe_setup_texture,
    observe_upload_target,
    enable_legacy_dispatch,
    disable_legacy_dispatch,
    portability_bias_on,
    portability_bias_off,
    deny_sampled_storage_combination,
    deny_cube_arrays,
    hold_setup_end,
    await_setup_end,
    release_setup_end,
    hold_staging_destroy,
    await_staging_destroy,
    release_staging_destroy,
    hold_staging_map,
    await_staging_map,
    release_staging_map,
    allow_null_device_lookups,
    permit_sampled_storage_queries,
    advertise_four_samples,
    fail_next_image_creation,
    fail_next_buffer_creation,
    witness_recorded_commands,
    observe_recorded_commands,
    disable_timestamps,
    advertise_pipeline_executables,
    omit_pipeline_executable_feature,
    require_idle_for_timestamp_queries,
    observe_timestamp_tail,
    hold_fault_counter,
    await_fault_counter,
    release_fault_counter,
    lose_next_timestamp_read,
    zero_executable_statistics,
    malformed_executable_statistic,
    hold_buffer_destroy,
    await_buffer_destroy,
    release_buffer_destroy,
    observe_upload,
    reject_host_oom,
    reject_device_oom,
    update_returned,
    await_cleanup_or_return,
    watch_teardown,
    teardown_waiting,
    await_wait_or_retirement,
    permit_retirement,
    hold_completion_counter,
    hold_device_idle,
    await_device_idle,
    release_device_idle,
    fail_next_descriptor_allocation,
    fail_third_image_creation,
    fail_second_buffer_creation,
    fail_fourth_descriptor_allocation,
    // Each of these moves its failure one creation later, from none to the next one.
    delay_image_failure,
    delay_descriptor_failure,
    delay_pipeline_failure,
    limit_color_attachments,
    // Appended, because the managed fault tests name the commands by number.
    delay_buffer_failure,
    refuse_next_pipeline_cache_seed,
    lose_next_command_pool,
    limit_adapter_version,
    empty_device_list,
    fail_next_two_buffer_creations,
    fail_next_two_image_creations,
    delay_sampler_failure,
    delay_submission_failure,
    observe_readback_copy,
    hide_coherent_memory,
    show_coherent_memory,
};
