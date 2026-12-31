#include "device_open.hpp"
#include "dispatch.hpp"
#include "handles.hpp"
#include "legacy_vulkan.hpp"
#include "recording_lifetime.hpp"
#include "texture_release.hpp"
#include "validation_delivery.hpp"

#if defined(__APPLE__)
#include "metal/legacy.hpp"
#define KHAOZ_LEGACY_BACKENDS(name) khaoz::vulkan::legacy::name, khaoz::metal::legacy::name
#else
#define KHAOZ_LEGACY_BACKENDS(name) khaoz::vulkan::legacy::name
#endif

using namespace khaoz::gpu;

namespace {

legacy_backend legacy_for(khaoz_gpu_handle owner) noexcept {
    // Cold probes leave Vulkan argument admission ahead of registry allocation.
    const auto* published = published_registry();
    return published != nullptr ? published->legacy_route(owner) : legacy_backend::vulkan;
}

template <class Prepare>
khaoz_status unsupported_metal_operation(khaoz_gpu_handle owner, khaoz_gpu_refusal* refusal, Prepare prepare) noexcept {
    const auto status = call(refusal, [&] {
        validation_delivery::require_outside(owner);
        prepare();
    });
    if (status != KHAOZ_OK)
        return status;
    if (refusal != nullptr) {
        khaoz_gpu_refusal details{};
        details.reason = abi_u32(KHAOZ_GPU_REASON_UNSUPPORTED);
        details.subject = owner;
        *refusal = details;
    }
    khaoz::abi::set_last_error("This Metal operation is unavailable");
    return KHAOZ_ERROR_UNSUPPORTED;
}

template <auto Vulkan, auto Metal = nullptr, class... Args>
khaoz_status route(khaoz_gpu_handle owner, khaoz_gpu_refusal* refusal, Args... args) noexcept {
    const auto backend = legacy_for(owner);
    if (backend == legacy_backend::vulkan)
        return Vulkan(owner, args..., refusal);
    if constexpr (Metal != nullptr) {
        if (backend == legacy_backend::metal_native)
            return Metal(owner, args..., refusal);
    }
    return unsupported_metal_operation(owner, refusal, [] {});
}

template <auto Vulkan, auto Metal = nullptr, class T, class... Args>
khaoz_status route_output(khaoz_gpu_handle owner, khaoz_gpu_refusal* refusal, T* result, Args... args) noexcept {
    const auto backend = legacy_for(owner);
    if (backend == legacy_backend::vulkan)
        return Vulkan(owner, args..., result, refusal);
    if constexpr (Metal != nullptr) {
        if (backend == legacy_backend::metal_native)
            return Metal(owner, args..., result, refusal);
    }
    return unsupported_metal_operation(owner, refusal, [&] {
        if (result != nullptr)
            *result = {};
    });
}

} // namespace

recording_lifetime_info khaoz::gpu::recording_lifetime(command_recording_query query) {
    const auto backend = legacy_for(query.owner);
#if defined(__APPLE__)
    if (backend == legacy_backend::metal_native)
        return {khaoz::metal::recording_lifetime(query), true};
#endif
    if (backend == legacy_backend::vulkan)
        return {khaoz::vulkan::recording_lifetime(query), false};
    return {};
}

// The C ABI fixes the parameter order for distinct opaque handles and offsets.
// NOLINTBEGIN(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_gpu_buffer_create(khaoz_gpu_handle owner, const khaoz_gpu_buffer_desc* desc,
                                                khaoz_gpu_handle* id, khaoz_gpu_refusal* refusal) {
    return route_output<KHAOZ_LEGACY_BACKENDS(buffer_create)>(owner, refusal, id, desc);
}

khaoz_status KHAOZ_CALL khaoz_gpu_buffer_update(khaoz_gpu_handle owner, khaoz_gpu_handle id, uint32_t offset,
                                                const void* data, uint32_t length, khaoz_gpu_refusal* refusal) {
    return route<KHAOZ_LEGACY_BACKENDS(buffer_update)>(owner, refusal, id, offset, data, length);
}

khaoz_status KHAOZ_CALL khaoz_gpu_buffer_map(khaoz_gpu_handle owner, khaoz_gpu_handle id, uint32_t mode, void** data,
                                             khaoz_gpu_refusal* refusal) {
    return route_output<KHAOZ_LEGACY_BACKENDS(buffer_map)>(owner, refusal, data, id, mode);
}

khaoz_status KHAOZ_CALL khaoz_gpu_buffer_unmap(khaoz_gpu_handle owner, khaoz_gpu_handle id,
                                               khaoz_gpu_refusal* refusal) {
    return route<KHAOZ_LEGACY_BACKENDS(buffer_unmap)>(owner, refusal, id);
}

khaoz_status KHAOZ_CALL khaoz_gpu_buffer_try_read(khaoz_gpu_handle owner, khaoz_gpu_handle id,
                                                  khaoz_gpu_handle fence_id, uint32_t offset, void* data,
                                                  uint32_t length, uint32_t* completed, khaoz_gpu_refusal* refusal) {
    return route_output<KHAOZ_LEGACY_BACKENDS(buffer_try_read)>(owner, refusal, completed, id, fence_id, offset, data,
                                                                length);
}

khaoz_status KHAOZ_CALL khaoz_gpu_commands_set_pipeline(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                        khaoz_gpu_handle pipeline, khaoz_gpu_refusal* refusal) {
    return route<KHAOZ_LEGACY_BACKENDS(commands_set_pipeline)>(owner, refusal, commands, pipeline);
}

khaoz_status KHAOZ_CALL khaoz_gpu_commands_set_graphics_resource_set(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                                     khaoz_gpu_handle set_id, uint32_t slot,
                                                                     uint32_t dynamic_offset,
                                                                     khaoz_gpu_refusal* refusal) {
    return route<KHAOZ_LEGACY_BACKENDS(commands_set_graphics_resource_set)>(owner, refusal, commands, set_id, slot,
                                                                            dynamic_offset);
}

khaoz_status KHAOZ_CALL khaoz_gpu_commands_set_scissor(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                       const khaoz_gpu_scissor_desc* rect, khaoz_gpu_refusal* refusal) {
    return route<KHAOZ_LEGACY_BACKENDS(commands_set_scissor)>(owner, refusal, commands, rect);
}

khaoz_status KHAOZ_CALL khaoz_gpu_commands_set_full_scissor(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                            khaoz_gpu_refusal* refusal) {
    return route<KHAOZ_LEGACY_BACKENDS(commands_set_full_scissor)>(owner, refusal, commands);
}

khaoz_status KHAOZ_CALL khaoz_gpu_commands_draw(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                const khaoz_gpu_draw_desc* draw, khaoz_gpu_refusal* refusal) {
    return route<KHAOZ_LEGACY_BACKENDS(commands_draw)>(owner, refusal, commands, draw);
}

khaoz_status KHAOZ_CALL khaoz_gpu_framebuffer_create(khaoz_gpu_handle owner, const khaoz_gpu_framebuffer_desc* desc,
                                                     khaoz_gpu_handle* id, khaoz_gpu_refusal* refusal) {
    return route_output<KHAOZ_LEGACY_BACKENDS(framebuffer_create)>(owner, refusal, id, desc);
}

khaoz_status KHAOZ_CALL khaoz_gpu_commands_require_recording(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                             khaoz_gpu_refusal* refusal) {
    return route<KHAOZ_LEGACY_BACKENDS(commands_require_recording)>(owner, refusal, commands);
}

khaoz_status KHAOZ_CALL khaoz_gpu_commands_set_framebuffer(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                           khaoz_gpu_handle id,
                                                           const khaoz_gpu_attachment_store_desc* stores,
                                                           khaoz_gpu_refusal* refusal) {
    return route<KHAOZ_LEGACY_BACKENDS(commands_set_framebuffer)>(owner, refusal, commands, id, stores);
}

khaoz_status KHAOZ_CALL khaoz_gpu_commands_clear_color(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                       const khaoz_gpu_color_clear_desc* clear,
                                                       khaoz_gpu_refusal* refusal) {
    return route<KHAOZ_LEGACY_BACKENDS(commands_clear_color)>(owner, refusal, commands, clear);
}

khaoz_status KHAOZ_CALL khaoz_gpu_commands_clear_depth(khaoz_gpu_handle owner, khaoz_gpu_handle commands, float depth,
                                                       khaoz_gpu_refusal* refusal) {
    return route<KHAOZ_LEGACY_BACKENDS(commands_clear_depth)>(owner, refusal, commands, depth);
}

khaoz_status KHAOZ_CALL khaoz_gpu_commands_set_vertex_buffer(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                             khaoz_gpu_handle id, uint32_t slot, uint32_t offset,
                                                             khaoz_gpu_refusal* refusal) {
    return route<KHAOZ_LEGACY_BACKENDS(commands_set_vertex_buffer)>(owner, refusal, commands, id, slot, offset);
}

khaoz_status KHAOZ_CALL khaoz_gpu_commands_set_index_buffer(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                            khaoz_gpu_handle id, uint32_t format, uint32_t offset,
                                                            khaoz_gpu_refusal* refusal) {
    return route<KHAOZ_LEGACY_BACKENDS(commands_set_index_buffer)>(owner, refusal, commands, id, format, offset);
}

khaoz_status KHAOZ_CALL khaoz_gpu_commands_draw_indexed(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                        const khaoz_gpu_draw_indexed_desc* draw,
                                                        khaoz_gpu_refusal* refusal) {
    return route<KHAOZ_LEGACY_BACKENDS(commands_draw_indexed)>(owner, refusal, commands, draw);
}

khaoz_status KHAOZ_CALL khaoz_gpu_device_describe(khaoz_gpu_handle id, khaoz_gpu_device_info* info,
                                                  khaoz_gpu_refusal* refusal) {
    return route<khaoz::vulkan::legacy::device_describe>(id, refusal, info);
}

khaoz_status KHAOZ_CALL khaoz_gpu_device_describe_v2(khaoz_gpu_handle id, khaoz_gpu_device_info_v2* info,
                                                     khaoz_gpu_refusal* refusal) {
    return route<khaoz::vulkan::legacy::device_describe_v2>(id, refusal, info);
}

khaoz_status KHAOZ_CALL khaoz_gpu_device_read_counters(khaoz_gpu_handle id, khaoz_gpu_device_counters* counters,
                                                       khaoz_gpu_refusal* refusal) {
    return call(refusal, [&] {
        validation_delivery::require_outside(id);
        static_cast<void>(descriptor(counters));
        *counters = registry().read_counters(id);
    });
}

khaoz_status KHAOZ_CALL khaoz_gpu_device_wait(khaoz_gpu_handle id, uint64_t timeout_ns, uint32_t* completed,
                                              khaoz_gpu_refusal* refusal) {
    return route_output<KHAOZ_LEGACY_BACKENDS(device_wait)>(id, refusal, completed, timeout_ns);
}

khaoz_status KHAOZ_CALL khaoz_gpu_device_drain_for_close(khaoz_gpu_handle id, uint64_t timeout_ns,
                                                         khaoz_gpu_refusal* refusal) {
    return route<KHAOZ_LEGACY_BACKENDS(device_drain_for_close)>(id, refusal, timeout_ns);
}

khaoz_status KHAOZ_CALL khaoz_gpu_device_destroy(khaoz_gpu_handle id, khaoz_gpu_refusal* refusal) {
#if defined(__APPLE__)
    const auto backend = legacy_for(id);
    if (backend != legacy_backend::vulkan) {
        return call(refusal, [&] {
            validation_delivery::require_outside(id);
            if (backend == legacy_backend::metal_native) {
                const auto loss = khaoz::metal::destroy_gpu_device(id);
                if (loss && refusal != nullptr)
                    *refusal = *loss;
            } else {
                const auto device = registry().get<backend_device>(0, id, KHAOZ_GPU_KIND_DEVICE);
                registry().detach_device(id);
            }
        });
    }
#endif
    return khaoz::vulkan::legacy::device_destroy(id, refusal);
}

khaoz_status KHAOZ_CALL khaoz_gpu_resource_destroy(khaoz_gpu_handle owner, khaoz_gpu_handle id,
                                                   khaoz_gpu_refusal* refusal) {
    return khaoz::abi::guard([&] {
        const texture_release_target target{.owner = owner, .texture = id};
        const bool notify = tracked_texture_release(target);
        const auto status = route<KHAOZ_LEGACY_BACKENDS(resource_destroy)>(owner, refusal, id);
        if (notify && status == KHAOZ_OK)
            notify_texture_release(target);
        return status;
    });
}

khaoz_status KHAOZ_CALL khaoz_gpu_graphics_pipeline_create(khaoz_gpu_handle owner,
                                                           const khaoz_gpu_graphics_pipeline_desc* desc,
                                                           khaoz_gpu_handle* pipeline, khaoz_gpu_refusal* refusal) {
    return route_output<KHAOZ_LEGACY_BACKENDS(graphics_pipeline_create)>(owner, refusal, pipeline, desc);
}

khaoz_status KHAOZ_CALL khaoz_gpu_graphics_pipeline_create_v2(khaoz_gpu_handle owner,
                                                              const khaoz_gpu_graphics_pipeline_desc* desc,
                                                              const khaoz_gpu_pipeline_witness_desc* witness,
                                                              khaoz_gpu_handle* pipeline, khaoz_gpu_refusal* refusal) {
    return route_output<KHAOZ_LEGACY_BACKENDS(graphics_pipeline_create_v2)>(owner, refusal, pipeline, desc, witness);
}

khaoz_status KHAOZ_CALL khaoz_gpu_device_describe_diagnostics(khaoz_gpu_handle owner,
                                                              khaoz_gpu_device_diagnostic_info* result,
                                                              khaoz_gpu_refusal* refusal) {
    return route<khaoz::vulkan::legacy::device_describe_diagnostics>(owner, refusal, result);
}

khaoz_status KHAOZ_CALL khaoz_gpu_device_seed_pipeline_cache(khaoz_gpu_handle owner, const uint8_t* bytes,
                                                             uint64_t byte_count, khaoz_gpu_refusal* refusal) {
    return route<khaoz::vulkan::legacy::device_seed_pipeline_cache>(owner, refusal, bytes, byte_count);
}

khaoz_status KHAOZ_CALL khaoz_gpu_device_read_pipeline_cache(khaoz_gpu_handle owner, uint8_t* bytes,
                                                             uint64_t byte_capacity,
                                                             khaoz_gpu_pipeline_cache_info* result,
                                                             khaoz_gpu_refusal* refusal) {
    return route<khaoz::vulkan::legacy::device_read_pipeline_cache>(owner, refusal, bytes, byte_capacity, result);
}

khaoz_status KHAOZ_CALL khaoz_gpu_commands_create(khaoz_gpu_handle owner, khaoz_gpu_handle* id,
                                                  khaoz_gpu_refusal* refusal) {
    return route_output<KHAOZ_LEGACY_BACKENDS(commands_create)>(owner, refusal, id);
}

khaoz_status KHAOZ_CALL khaoz_gpu_fence_create(khaoz_gpu_handle owner, khaoz_gpu_handle* id,
                                               khaoz_gpu_refusal* refusal) {
    return route_output<KHAOZ_LEGACY_BACKENDS(fence_create)>(owner, refusal, id);
}

khaoz_status KHAOZ_CALL khaoz_gpu_commands_begin(khaoz_gpu_handle owner, khaoz_gpu_handle id,
                                                 khaoz_gpu_refusal* refusal) {
    return route<KHAOZ_LEGACY_BACKENDS(commands_begin)>(owner, refusal, id);
}

khaoz_status KHAOZ_CALL khaoz_gpu_commands_end(khaoz_gpu_handle owner, khaoz_gpu_handle id,
                                               khaoz_gpu_refusal* refusal) {
    return route<KHAOZ_LEGACY_BACKENDS(commands_end)>(owner, refusal, id);
}

khaoz_status KHAOZ_CALL khaoz_gpu_commands_update_buffer(khaoz_gpu_handle owner, khaoz_gpu_handle list,
                                                         khaoz_gpu_handle id, uint32_t offset, const void* data,
                                                         uint32_t length, khaoz_gpu_refusal* refusal) {
    return route<KHAOZ_LEGACY_BACKENDS(commands_update_buffer)>(owner, refusal, list, id, offset, data, length);
}

khaoz_status KHAOZ_CALL khaoz_gpu_commands_copy_buffer(khaoz_gpu_handle owner, khaoz_gpu_handle list,
                                                       khaoz_gpu_handle source_id, uint32_t source_offset,
                                                       khaoz_gpu_handle target_id, uint32_t target_offset,
                                                       uint32_t length, khaoz_gpu_refusal* refusal) {
    return route<KHAOZ_LEGACY_BACKENDS(commands_copy_buffer)>(owner, refusal, list, source_id, source_offset, target_id,
                                                              target_offset, length);
}

khaoz_status KHAOZ_CALL khaoz_gpu_submit(khaoz_gpu_handle owner, khaoz_gpu_handle id, const khaoz_gpu_handle* fences,
                                         uint32_t fence_count, khaoz_gpu_refusal* refusal) {
    return route<KHAOZ_LEGACY_BACKENDS(submit)>(owner, refusal, id, fences, fence_count);
}

khaoz_status KHAOZ_CALL khaoz_gpu_fence_signaled(khaoz_gpu_handle owner, khaoz_gpu_handle id, uint32_t* signaled,
                                                 khaoz_gpu_refusal* refusal) {
    return route_output<KHAOZ_LEGACY_BACKENDS(fence_signaled)>(owner, refusal, signaled, id);
}

khaoz_status KHAOZ_CALL khaoz_gpu_fence_reset(khaoz_gpu_handle owner, khaoz_gpu_handle id, khaoz_gpu_refusal* refusal) {
    return route<KHAOZ_LEGACY_BACKENDS(fence_reset)>(owner, refusal, id);
}

khaoz_status KHAOZ_CALL khaoz_gpu_resource_layout_create(khaoz_gpu_handle owner,
                                                         const khaoz_gpu_resource_layout_desc* desc,
                                                         khaoz_gpu_handle* layout, khaoz_gpu_refusal* refusal) {
    return route_output<KHAOZ_LEGACY_BACKENDS(resource_layout_create)>(owner, refusal, layout, desc);
}

khaoz_status KHAOZ_CALL khaoz_gpu_resource_set_create(khaoz_gpu_handle owner, const khaoz_gpu_resource_set_desc* desc,
                                                      khaoz_gpu_handle* set, khaoz_gpu_refusal* refusal) {
    return route_output<KHAOZ_LEGACY_BACKENDS(resource_set_create)>(owner, refusal, set, desc);
}

khaoz_status KHAOZ_CALL khaoz_gpu_sampler_create(khaoz_gpu_handle owner, const khaoz_gpu_sampler_desc* desc,
                                                 khaoz_gpu_handle* id, khaoz_gpu_refusal* refusal) {
    return route_output<KHAOZ_LEGACY_BACKENDS(sampler_create)>(owner, refusal, id, desc);
}

khaoz_status KHAOZ_CALL khaoz_gpu_shader_program_create(khaoz_gpu_handle owner,
                                                        const khaoz_gpu_shader_program_desc* desc,
                                                        khaoz_gpu_handle* program, khaoz_gpu_refusal* refusal) {
    return route_output<khaoz::vulkan::legacy::shader_program_create>(owner, refusal, program, desc);
}

khaoz_status KHAOZ_CALL khaoz_gpu_texture_create(khaoz_gpu_handle owner, const khaoz_gpu_texture_desc* desc,
                                                 khaoz_gpu_handle* id, khaoz_gpu_refusal* refusal) {
    return route_output<KHAOZ_LEGACY_BACKENDS(texture_create)>(owner, refusal, id, desc);
}

khaoz_status KHAOZ_CALL khaoz_gpu_texture_update(khaoz_gpu_handle owner, khaoz_gpu_handle id,
                                                 const khaoz_gpu_texture_region* region, const void* data,
                                                 uint32_t length, khaoz_gpu_refusal* refusal) {
    return route<KHAOZ_LEGACY_BACKENDS(texture_update)>(owner, refusal, id, region, data, length);
}

khaoz_status KHAOZ_CALL khaoz_gpu_commands_copy_texture(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                        khaoz_gpu_handle source_id, khaoz_gpu_handle target_id,
                                                        const khaoz_gpu_texture_copy_desc* region,
                                                        khaoz_gpu_refusal* refusal) {
    return route<KHAOZ_LEGACY_BACKENDS(commands_copy_texture)>(owner, refusal, commands, source_id, target_id, region);
}

khaoz_status KHAOZ_CALL khaoz_gpu_commands_copy_swapchain_color(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                                khaoz_gpu_handle destination,
                                                                khaoz_gpu_refusal* refusal) {
    return route<KHAOZ_LEGACY_BACKENDS(commands_copy_swapchain_color)>(owner, refusal, commands, destination);
}

khaoz_status KHAOZ_CALL khaoz_gpu_texture_try_map(khaoz_gpu_handle owner, khaoz_gpu_handle id,
                                                  khaoz_gpu_handle fence_id, uint32_t mode,
                                                  khaoz_gpu_texture_mapping* mapping, khaoz_gpu_refusal* refusal) {
    return route_output<KHAOZ_LEGACY_BACKENDS(texture_try_map)>(owner, refusal, mapping, id, fence_id, mode);
}

khaoz_status KHAOZ_CALL khaoz_gpu_texture_unmap(khaoz_gpu_handle owner, khaoz_gpu_handle id,
                                                khaoz_gpu_refusal* refusal) {
    return route<KHAOZ_LEGACY_BACKENDS(texture_unmap)>(owner, refusal, id);
}

khaoz_status KHAOZ_CALL khaoz_gpu_commands_generate_mipmaps(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                                            khaoz_gpu_handle target_id, khaoz_gpu_refusal* refusal) {
    return route<KHAOZ_LEGACY_BACKENDS(commands_generate_mipmaps)>(owner, refusal, commands, target_id);
}
// NOLINTEND(bugprone-easily-swappable-parameters)
