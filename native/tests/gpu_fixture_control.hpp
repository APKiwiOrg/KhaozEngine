#pragma once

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
};
