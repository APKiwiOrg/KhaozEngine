#include "khaoz/khaoz_gpu.h"

#include <stddef.h>

typedef struct fixture_record {
    uint32_t kind;
    uint32_t flags;
    uint64_t handle;
} fixture_record;

typedef struct mismatched_fixture_record {
    uint32_t flags;
    uint32_t kind;
    uint64_t handle;
} mismatched_fixture_record;

#define LAYOUT_VALUES(record)                                                                                          \
    {sizeof(record), offsetof(record, kind), offsetof(record, flags), offsetof(record, handle)}

KHAOZ_API uint32_t KHAOZ_CALL khaoz_test_abi_layout(uint32_t mismatch, uint32_t member) {
    static const uint32_t layouts[][4] = {LAYOUT_VALUES(fixture_record), LAYOUT_VALUES(mismatched_fixture_record)};
    return layouts[mismatch][member];
}

KHAOZ_API uint32_t KHAOZ_CALL khaoz_test_gpu_abi_layout(uint32_t member) {
    static const uint32_t layout[] = {
        sizeof(khaoz_gpu_device_desc),
        offsetof(khaoz_gpu_device_desc, size),
        offsetof(khaoz_gpu_device_desc, version),
        offsetof(khaoz_gpu_device_desc, validation),
        offsetof(khaoz_gpu_device_desc, adapter_name),
        offsetof(khaoz_gpu_device_desc, select_adapter),
        offsetof(khaoz_gpu_device_desc, selection_context),
        offsetof(khaoz_gpu_device_desc, validation_sink),
        offsetof(khaoz_gpu_device_desc, validation_context),
        sizeof(khaoz_gpu_adapter),
        offsetof(khaoz_gpu_adapter, name),
        offsetof(khaoz_gpu_adapter, rejection),
        offsetof(khaoz_gpu_adapter, persistent_id),
        offsetof(khaoz_gpu_adapter, adapter_class),
        offsetof(khaoz_gpu_adapter, software_adapter),
        sizeof(khaoz_gpu_buffer_desc),
        offsetof(khaoz_gpu_buffer_desc, size),
        offsetof(khaoz_gpu_buffer_desc, version),
        offsetof(khaoz_gpu_buffer_desc, size_bytes),
        offsetof(khaoz_gpu_buffer_desc, usage),
        sizeof(khaoz_gpu_refusal),
        offsetof(khaoz_gpu_refusal, reason),
        offsetof(khaoz_gpu_refusal, driver_result),
        offsetof(khaoz_gpu_refusal, subject),
        offsetof(khaoz_gpu_refusal, expected_owner),
        offsetof(khaoz_gpu_refusal, actual_owner),
        offsetof(khaoz_gpu_refusal, expected_kind),
        offsetof(khaoz_gpu_refusal, actual_kind),
        offsetof(khaoz_gpu_refusal, existing_map_mode),
        offsetof(khaoz_gpu_refusal, requested_map_mode),
        offsetof(khaoz_gpu_refusal, invalid_value),
        offsetof(khaoz_gpu_refusal, shader_stage),
        sizeof(khaoz_gpu_device_info),
        offsetof(khaoz_gpu_device_info, adapter_name),
        offsetof(khaoz_gpu_device_info, validation_armed),
        offsetof(khaoz_gpu_device_info, validation_errors),
        offsetof(khaoz_gpu_device_info, software_adapter),
        offsetof(khaoz_gpu_device_info, device_lost),
        offsetof(khaoz_gpu_device_info, sampler_anisotropy),
        offsetof(khaoz_gpu_device_info, sampler_lod_bias),
        offsetof(khaoz_gpu_device_info, shader_float_controls),
        sizeof(khaoz_gpu_texture_desc),
        offsetof(khaoz_gpu_texture_desc, size),
        offsetof(khaoz_gpu_texture_desc, version),
        offsetof(khaoz_gpu_texture_desc, width),
        offsetof(khaoz_gpu_texture_desc, height),
        offsetof(khaoz_gpu_texture_desc, mip_levels),
        offsetof(khaoz_gpu_texture_desc, array_layers),
        offsetof(khaoz_gpu_texture_desc, format),
        offsetof(khaoz_gpu_texture_desc, usage),
        offsetof(khaoz_gpu_texture_desc, sample_count),
        offsetof(khaoz_gpu_texture_desc, is_array),
        sizeof(khaoz_gpu_texture_region),
        offsetof(khaoz_gpu_texture_region, size),
        offsetof(khaoz_gpu_texture_region, version),
        offsetof(khaoz_gpu_texture_region, mip_level),
        offsetof(khaoz_gpu_texture_region, array_layer),
        offsetof(khaoz_gpu_texture_region, x),
        offsetof(khaoz_gpu_texture_region, y),
        offsetof(khaoz_gpu_texture_region, width),
        offsetof(khaoz_gpu_texture_region, height),
        sizeof(khaoz_gpu_texture_copy_desc),
        offsetof(khaoz_gpu_texture_copy_desc, size),
        offsetof(khaoz_gpu_texture_copy_desc, version),
        offsetof(khaoz_gpu_texture_copy_desc, source_mip),
        offsetof(khaoz_gpu_texture_copy_desc, source_layer),
        offsetof(khaoz_gpu_texture_copy_desc, target_mip),
        offsetof(khaoz_gpu_texture_copy_desc, target_layer),
        offsetof(khaoz_gpu_texture_copy_desc, width),
        offsetof(khaoz_gpu_texture_copy_desc, height),
        sizeof(khaoz_gpu_texture_mapping),
        offsetof(khaoz_gpu_texture_mapping, data),
        offsetof(khaoz_gpu_texture_mapping, row_pitch),
        offsetof(khaoz_gpu_texture_mapping, size_bytes),
        sizeof(khaoz_gpu_sampler_desc),
        offsetof(khaoz_gpu_sampler_desc, size),
        offsetof(khaoz_gpu_sampler_desc, version),
        offsetof(khaoz_gpu_sampler_desc, filter),
        offsetof(khaoz_gpu_sampler_desc, address_u),
        offsetof(khaoz_gpu_sampler_desc, address_v),
        offsetof(khaoz_gpu_sampler_desc, address_w),
        offsetof(khaoz_gpu_sampler_desc, max_anisotropy),
        offsetof(khaoz_gpu_sampler_desc, mip_lod_bias),
        sizeof(khaoz_gpu_shader_stage_desc),
        offsetof(khaoz_gpu_shader_stage_desc, size),
        offsetof(khaoz_gpu_shader_stage_desc, version),
        offsetof(khaoz_gpu_shader_stage_desc, spirv),
        offsetof(khaoz_gpu_shader_stage_desc, entry_point),
        offsetof(khaoz_gpu_shader_stage_desc, spirv_bytes),
        offsetof(khaoz_gpu_shader_stage_desc, entry_point_bytes),
        offsetof(khaoz_gpu_shader_stage_desc, precise),
        sizeof(khaoz_gpu_shader_binding),
        offsetof(khaoz_gpu_shader_binding, size),
        offsetof(khaoz_gpu_shader_binding, version),
        offsetof(khaoz_gpu_shader_binding, set),
        offsetof(khaoz_gpu_shader_binding, binding),
        offsetof(khaoz_gpu_shader_binding, kind),
        sizeof(khaoz_gpu_shader_program_desc),
        offsetof(khaoz_gpu_shader_program_desc, size),
        offsetof(khaoz_gpu_shader_program_desc, version),
        offsetof(khaoz_gpu_shader_program_desc, vertex),
        offsetof(khaoz_gpu_shader_program_desc, fragment),
        offsetof(khaoz_gpu_shader_program_desc, bindings),
        offsetof(khaoz_gpu_shader_program_desc, binding_count),
    };
    return member < sizeof(layout) / sizeof(layout[0]) ? layout[member] : 0;
}
