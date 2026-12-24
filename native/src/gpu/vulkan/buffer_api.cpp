#include "dispatch.hpp"
#include "gpu/legacy_vulkan.hpp"

#include <algorithm>
#include <limits>

using namespace khaoz::gpu;
using namespace khaoz::vulkan;

khaoz_status khaoz::vulkan::legacy::buffer_create(khaoz_gpu_handle owner, const khaoz_gpu_buffer_desc* desc,
                                                  khaoz_gpu_handle* id, khaoz_gpu_refusal* refusal) {
    return with_device(owner, refusal, [&](auto& device, auto& lock) {
        output(id) = 0;
        const auto& request = descriptor(desc);
        if (request.size_bytes == 0 || (request.usage & ~uint32_t{255}) != 0) {
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT, "Invalid buffer size or usage");
        }
        khaoz::vulkan::buffer_allocation allocation{request.size_bytes, request.usage, false};
        if ((request.usage & abi_u32(KHAOZ_GPU_BUFFER_UNIFORM)) != 0) {
            constexpr auto other_bindings = abi_u32(KHAOZ_GPU_BUFFER_VERTEX) | abi_u32(KHAOZ_GPU_BUFFER_INDEX) |
                                            abi_u32(KHAOZ_GPU_BUFFER_STRUCTURED_READ) |
                                            abi_u32(KHAOZ_GPU_BUFFER_STRUCTURED_WRITE) |
                                            abi_u32(KHAOZ_GPU_BUFFER_INDIRECT);
            if ((request.usage & other_bindings) != 0)
                refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT,
                       "Ring-backed uniforms cannot use another buffer binding");
            const auto alignment =
                std::max(VkDeviceSize{256}, device.physical.properties.limits.minUniformBufferOffsetAlignment);
            const auto stride = (request.size_bytes + alignment - 1) & ~(alignment - 1);
            allocation.uniform_frames = device.uniforms.count();
            if (stride > std::numeric_limits<uint32_t>::max() / allocation.uniform_frames)
                refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_RANGE,
                       "The uniform frame allocation is too large");
            allocation.uniform_stride = static_cast<uint32_t>(stride);
        }
        device.require_live();
        auto value = std::make_shared<khaoz::vulkan::buffer>(device.allocator, device.memory(), allocation);
        const bool staging = value->staging;
        *id = publish_child(device, lock, std::move(value), [&](const auto& child) {
            return registry().add_memory(owner, KHAOZ_GPU_KIND_BUFFER, child, request.size_bytes, staging);
        });
    });
}

khaoz_status khaoz::vulkan::legacy::buffer_update(khaoz_gpu_handle owner, khaoz_gpu_handle id, uint32_t offset,
                                                  const void* data, uint32_t length, khaoz_gpu_refusal* refusal) {
    return with_submission(owner, refusal, [&](auto& device, submission_admission admission) {
        auto target = buffer_for(owner, id);
        require_data(data, length);
        require_range(target->size, {offset, length}, id);
        require_unmapped(*target, id);
        if (length == 0)
            return;
        device.require_live();

        auto work = std::make_shared<khaoz::vulkan::recording>(device);
        try {
            work->upload_all_uniform_frames(target, offset, data, length);
            work->end();
            device.flush_texture_setup(admission.state);
            registry().inspect(owner, id, KHAOZ_GPU_KIND_BUFFER);
            require_unmapped(*target, id);
            device.submit(admission, work);
        } catch (...) {
            target.reset();
            admission.queue.unlock();
            device.release_child(admission.state, std::move(work));
            throw;
        }
        target.reset();
        admission.queue.unlock();
        device.release_completed(admission.state, device.completed(), {}, std::move(work));
    });
}

// The C ABI passes fixed-width handles and checks their kind and owner before use.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status khaoz::vulkan::legacy::buffer_map(khaoz_gpu_handle owner, khaoz_gpu_handle id, uint32_t mode, void** data,
                                               khaoz_gpu_refusal* refusal) {
    return with_owner(owner, refusal, [&] {
        output(data) = nullptr;
        const auto device = device_for(owner);
        const deliver_validation_on_exit delivery{*device, true};
        std::unique_lock queue(device->submission_gate);
        device->require_queue_available();
        std::unique_lock lock(device->mutex);
        device->require_live();
        auto target = buffer_for(owner, id);
        require_map_mode(mode);
        require_staging(*target, id);
        *data = device->map_staging({queue, lock}, std::move(target), {id, KHAOZ_GPU_KIND_BUFFER, mode});
    });
}

khaoz_status khaoz::vulkan::legacy::buffer_unmap(khaoz_gpu_handle owner, khaoz_gpu_handle id,
                                                 khaoz_gpu_refusal* refusal) {
    return with_work(owner, refusal, [&](auto&, auto&) {
        auto target = buffer_for(owner, id);
        require_staging(*target, id);
        if (!target->has_mapping()) {
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_NOT_MAPPED, "The buffer is not mapped", id);
        }
        registry().set_map(id, std::nullopt);
        target->unmap();
    });
}

// The C ABI passes fixed-width handles and checks their kind and owner before use.
// NOLINTBEGIN(bugprone-easily-swappable-parameters)
khaoz_status khaoz::vulkan::legacy::buffer_try_read(khaoz_gpu_handle owner, khaoz_gpu_handle id,
                                                    khaoz_gpu_handle fence_id, uint32_t offset, void* data,
                                                    uint32_t length, uint32_t* completed, khaoz_gpu_refusal* refusal) {
    // NOLINTEND(bugprone-easily-swappable-parameters)
    return with_owner(owner, refusal, [&] {
        output(completed) = 0;
        require_data(data, length);
        require_unfaulted(owner);
        const auto buffer_record = registry().inspect(owner, id, KHAOZ_GPU_KIND_BUFFER);
        registry().inspect(owner, fence_id, KHAOZ_GPU_KIND_FENCE);
        require_range(buffer_record.payload(), {offset, length}, id);
        if (!buffer_record.has(handle_flag::staging))
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_STAGING, "The buffer requires staging usage", id);
        constexpr auto read = abi_u32(KHAOZ_GPU_MAP_READ);
        require_map_closed(buffer_record.map_mode(), {id, read});
        if (offset % 4 != 0)
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_ALIGNMENT, "The read offset must be aligned", id);

        const auto device = try_device_for(owner);
        if (device == nullptr)
            return;
        std::unique_lock lock(device->mutex, std::try_to_lock);
        if (!lock)
            return;
        const auto target = registry().try_get<khaoz::vulkan::buffer>(owner, id, KHAOZ_GPU_KIND_BUFFER);
        if (target == nullptr)
            return;
        const auto completion = registry().try_get<khaoz::vulkan::fence>(owner, fence_id, KHAOZ_GPU_KIND_FENCE);
        if (completion == nullptr)
            return;
        require_map_closed(target->mapping_mode(), {id, read});

        require_unfaulted(owner);
        if (device->is_closing())
            return;
        const auto through = device->poll();
        if (completion->completion == 0 || completion->completion > through || target->submission_pending ||
            target->last_use > through)
            return;
        if (length != 0)
            translate_device_loss(*device, [&] { target->read(offset, data, length); });
        *completed = 1;
    });
}
