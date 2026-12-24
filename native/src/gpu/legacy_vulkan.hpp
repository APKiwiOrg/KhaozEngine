#pragma once

#include "khaoz/khaoz_gpu.h"

namespace khaoz::vulkan::legacy {

khaoz_status buffer_create(khaoz_gpu_handle owner, const khaoz_gpu_buffer_desc* desc, khaoz_gpu_handle* id,
                           khaoz_gpu_refusal* refusal);
khaoz_status buffer_update(khaoz_gpu_handle owner, khaoz_gpu_handle id, uint32_t offset, const void* data,
                           uint32_t length, khaoz_gpu_refusal* refusal);
khaoz_status buffer_map(khaoz_gpu_handle owner, khaoz_gpu_handle id, uint32_t mode, void** data,
                        khaoz_gpu_refusal* refusal);
khaoz_status buffer_unmap(khaoz_gpu_handle owner, khaoz_gpu_handle id, khaoz_gpu_refusal* refusal);
khaoz_status buffer_try_read(khaoz_gpu_handle owner, khaoz_gpu_handle id, khaoz_gpu_handle fence_id, uint32_t offset,
                             void* data, uint32_t length, uint32_t* completed, khaoz_gpu_refusal* refusal);
khaoz_status commands_set_pipeline(khaoz_gpu_handle owner, khaoz_gpu_handle commands, khaoz_gpu_handle pipeline,
                                   khaoz_gpu_refusal* refusal);
khaoz_status commands_set_graphics_resource_set(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                khaoz_gpu_handle set_id, uint32_t slot, uint32_t dynamic_offset,
                                                khaoz_gpu_refusal* refusal);
khaoz_status commands_set_scissor(khaoz_gpu_handle owner, khaoz_gpu_handle commands, const khaoz_gpu_scissor_desc* rect,
                                  khaoz_gpu_refusal* refusal);
khaoz_status commands_set_full_scissor(khaoz_gpu_handle owner, khaoz_gpu_handle commands, khaoz_gpu_refusal* refusal);
khaoz_status commands_draw(khaoz_gpu_handle owner, khaoz_gpu_handle commands, const khaoz_gpu_draw_desc* draw,
                           khaoz_gpu_refusal* refusal);
khaoz_status framebuffer_create(khaoz_gpu_handle owner, const khaoz_gpu_framebuffer_desc* desc, khaoz_gpu_handle* id,
                                khaoz_gpu_refusal* refusal);
khaoz_status commands_require_recording(khaoz_gpu_handle owner, khaoz_gpu_handle commands, khaoz_gpu_refusal* refusal);
khaoz_status commands_set_framebuffer(khaoz_gpu_handle owner, khaoz_gpu_handle commands, khaoz_gpu_handle id,
                                      const khaoz_gpu_attachment_store_desc* stores, khaoz_gpu_refusal* refusal);
khaoz_status commands_clear_color(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                  const khaoz_gpu_color_clear_desc* clear, khaoz_gpu_refusal* refusal);
khaoz_status commands_clear_depth(khaoz_gpu_handle owner, khaoz_gpu_handle commands, float depth,
                                  khaoz_gpu_refusal* refusal);
khaoz_status commands_set_vertex_buffer(khaoz_gpu_handle owner, khaoz_gpu_handle commands, khaoz_gpu_handle id,
                                        uint32_t slot, uint32_t offset, khaoz_gpu_refusal* refusal);
khaoz_status commands_set_index_buffer(khaoz_gpu_handle owner, khaoz_gpu_handle commands, khaoz_gpu_handle id,
                                       uint32_t format, uint32_t offset, khaoz_gpu_refusal* refusal);
khaoz_status commands_draw_indexed(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                   const khaoz_gpu_draw_indexed_desc* draw, khaoz_gpu_refusal* refusal);
khaoz_status device_describe(khaoz_gpu_handle id, khaoz_gpu_device_info* info, khaoz_gpu_refusal* refusal);
khaoz_status device_describe_v2(khaoz_gpu_handle id, khaoz_gpu_device_info_v2* info, khaoz_gpu_refusal* refusal);
khaoz_status device_read_counters(khaoz_gpu_handle id, khaoz_gpu_device_counters* counters, khaoz_gpu_refusal* refusal);
khaoz_status device_wait(khaoz_gpu_handle id, uint64_t timeout_ns, uint32_t* completed, khaoz_gpu_refusal* refusal);
khaoz_status device_drain_for_close(khaoz_gpu_handle id, uint64_t timeout_ns, khaoz_gpu_refusal* refusal);
khaoz_status device_destroy(khaoz_gpu_handle id, khaoz_gpu_refusal* refusal);
khaoz_status resource_destroy(khaoz_gpu_handle owner, khaoz_gpu_handle id, khaoz_gpu_refusal* refusal);
khaoz_status graphics_pipeline_create(khaoz_gpu_handle owner, const khaoz_gpu_graphics_pipeline_desc* desc,
                                      khaoz_gpu_handle* pipeline, khaoz_gpu_refusal* refusal);
khaoz_status graphics_pipeline_create_v2(khaoz_gpu_handle owner, const khaoz_gpu_graphics_pipeline_desc* desc,
                                         const khaoz_gpu_pipeline_witness_desc* witness, khaoz_gpu_handle* pipeline,
                                         khaoz_gpu_refusal* refusal);
khaoz_status device_describe_diagnostics(khaoz_gpu_handle owner, khaoz_gpu_device_diagnostic_info* result,
                                         khaoz_gpu_refusal* refusal);
khaoz_status device_seed_pipeline_cache(khaoz_gpu_handle owner, const uint8_t* bytes, uint64_t byte_count,
                                        khaoz_gpu_refusal* refusal);
khaoz_status device_read_pipeline_cache(khaoz_gpu_handle owner, uint8_t* bytes, uint64_t byte_capacity,
                                        khaoz_gpu_pipeline_cache_info* result, khaoz_gpu_refusal* refusal);
khaoz_status commands_create(khaoz_gpu_handle owner, khaoz_gpu_handle* id, khaoz_gpu_refusal* refusal);
khaoz_status fence_create(khaoz_gpu_handle owner, khaoz_gpu_handle* id, khaoz_gpu_refusal* refusal);
khaoz_status commands_begin(khaoz_gpu_handle owner, khaoz_gpu_handle id, khaoz_gpu_refusal* refusal);
khaoz_status commands_end(khaoz_gpu_handle owner, khaoz_gpu_handle id, khaoz_gpu_refusal* refusal);
khaoz_status commands_update_buffer(khaoz_gpu_handle owner, khaoz_gpu_handle list, khaoz_gpu_handle id, uint32_t offset,
                                    const void* data, uint32_t length, khaoz_gpu_refusal* refusal);
khaoz_status commands_copy_buffer(khaoz_gpu_handle owner, khaoz_gpu_handle list, khaoz_gpu_handle source_id,
                                  uint32_t source_offset, khaoz_gpu_handle target_id, uint32_t target_offset,
                                  uint32_t length, khaoz_gpu_refusal* refusal);
khaoz_status submit(khaoz_gpu_handle owner, khaoz_gpu_handle id, const khaoz_gpu_handle* fences, uint32_t fence_count,
                    khaoz_gpu_refusal* refusal);
khaoz_status fence_signaled(khaoz_gpu_handle owner, khaoz_gpu_handle id, uint32_t* signaled,
                            khaoz_gpu_refusal* refusal);
khaoz_status fence_reset(khaoz_gpu_handle owner, khaoz_gpu_handle id, khaoz_gpu_refusal* refusal);
khaoz_status resource_layout_create(khaoz_gpu_handle owner, const khaoz_gpu_resource_layout_desc* desc,
                                    khaoz_gpu_handle* layout, khaoz_gpu_refusal* refusal);
khaoz_status resource_set_create(khaoz_gpu_handle owner, const khaoz_gpu_resource_set_desc* desc, khaoz_gpu_handle* set,
                                 khaoz_gpu_refusal* refusal);
khaoz_status sampler_create(khaoz_gpu_handle owner, const khaoz_gpu_sampler_desc* desc, khaoz_gpu_handle* id,
                            khaoz_gpu_refusal* refusal);
khaoz_status shader_program_create(khaoz_gpu_handle owner, const khaoz_gpu_shader_program_desc* desc,
                                   khaoz_gpu_handle* program, khaoz_gpu_refusal* refusal);
khaoz_status texture_create(khaoz_gpu_handle owner, const khaoz_gpu_texture_desc* desc, khaoz_gpu_handle* id,
                            khaoz_gpu_refusal* refusal);
khaoz_status texture_update(khaoz_gpu_handle owner, khaoz_gpu_handle id, const khaoz_gpu_texture_region* region,
                            const void* data, uint32_t length, khaoz_gpu_refusal* refusal);
khaoz_status commands_copy_texture(khaoz_gpu_handle owner, khaoz_gpu_handle commands, khaoz_gpu_handle source_id,
                                   khaoz_gpu_handle target_id, const khaoz_gpu_texture_copy_desc* region,
                                   khaoz_gpu_refusal* refusal);
khaoz_status commands_copy_swapchain_color(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                           khaoz_gpu_handle destination, khaoz_gpu_refusal* refusal);
khaoz_status texture_try_map(khaoz_gpu_handle owner, khaoz_gpu_handle id, khaoz_gpu_handle fence_id, uint32_t mode,
                             khaoz_gpu_texture_mapping* mapping, khaoz_gpu_refusal* refusal);
khaoz_status texture_unmap(khaoz_gpu_handle owner, khaoz_gpu_handle id, khaoz_gpu_refusal* refusal);
khaoz_status commands_generate_mipmaps(khaoz_gpu_handle owner, khaoz_gpu_handle commands, khaoz_gpu_handle target_id,
                                       khaoz_gpu_refusal* refusal);

} // namespace khaoz::vulkan::legacy
