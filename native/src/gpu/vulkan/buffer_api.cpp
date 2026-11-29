#include "dispatch.hpp"

using namespace khaoz::gpu;
using namespace khaoz::vulkan;

khaoz_status KHAOZ_CALL khaoz_gpu_buffer_create(khaoz_gpu_handle owner, const khaoz_gpu_buffer_desc* desc,
                                                khaoz_gpu_handle* id, khaoz_gpu_refusal* refusal) {
    return with_device(owner, refusal, [&](auto& device, auto& lock) {
        output(id) = 0;
        const auto& request = descriptor(desc);
        if (request.size_bytes == 0 || (request.usage & ~uint32_t{255}) != 0) {
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT, "Invalid buffer size or usage");
        }
        if ((request.usage & abi_u32(KHAOZ_GPU_BUFFER_STRUCTURED_WRITE)) != 0) {
            refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_UNSUPPORTED, "Writable storage buffers require compute");
        }

        auto value = std::make_shared<khaoz::vulkan::buffer>(
            device.allocator, khaoz::vulkan::buffer_allocation{request.size_bytes, request.usage, false});
        const bool staging = value->staging;
        *id = publish_child(device, lock, std::move(value), [&](const auto& child) {
            return registry().add_memory(owner, KHAOZ_GPU_KIND_BUFFER, child, request.size_bytes, staging);
        });
    });
}

khaoz_status KHAOZ_CALL khaoz_gpu_buffer_update(khaoz_gpu_handle owner, khaoz_gpu_handle id, uint32_t offset,
                                                const void* data, uint32_t length, khaoz_gpu_refusal* refusal) {
    return with_device(owner, refusal, [&](auto& device, auto& lock) {
        auto target = buffer_for(owner, id);
        require_data(data, length);
        require_range(target->size, {offset, length}, id);
        require_unmapped(*target, id);
        if (length == 0)
            return;

        auto work = std::make_shared<khaoz::vulkan::recording>(device);
        try {
            work->upload(target, offset, data, length);
            work->end();
            device.submit(work);
        } catch (...) {
            target.reset();
            device.release_child(lock, std::move(work));
            throw;
        }
        work.reset();
        target.reset();
        device.release_completed(lock, device.completed());
    });
}

// The C ABI passes fixed-width handles and checks their kind and owner before use.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_gpu_buffer_map(khaoz_gpu_handle owner, khaoz_gpu_handle id, uint32_t mode, void** data,
                                             khaoz_gpu_refusal* refusal) {
    return with_device(owner, refusal, [&](auto& device, auto& lock) {
        output(data) = nullptr;
        auto target = buffer_for(owner, id);
        require_map_mode(mode);
        require_staging(*target, id);
        require_map_closed(registry().inspect(owner, id, KHAOZ_GPU_KIND_BUFFER).map_mode(), {id, mode});

        do {
            const auto last_use = target->last_use;
            target.reset();
            if (!device.wait_for_map(lock, {last_use, mode}))
                refuse(KHAOZ_ERROR_FAULTED, KHAOZ_GPU_REASON_DRIVER, "Could not drain GPU work before mapping", id);
            device.require_live();
            target = buffer_for(owner, id);
            require_map_closed(registry().inspect(owner, id, KHAOZ_GPU_KIND_BUFFER).map_mode(), {id, mode});
        } while (target->last_use > device.completed());
        *data = target->map(mode);
        registry().set_map(id, mode);
    });
}

khaoz_status KHAOZ_CALL khaoz_gpu_buffer_unmap(khaoz_gpu_handle owner, khaoz_gpu_handle id,
                                               khaoz_gpu_refusal* refusal) {
    return with_device(owner, refusal, [&](auto&, auto&) {
        auto target = buffer_for(owner, id);
        require_staging(*target, id);
        if (!target->mapping_mode()) {
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_NOT_MAPPED, "The buffer is not mapped", id);
        }
        registry().set_map(id, std::nullopt);
        target->unmap();
    });
}

// The C ABI passes fixed-width handles and checks their kind and owner before use.
// NOLINTBEGIN(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_gpu_buffer_try_read(khaoz_gpu_handle owner, khaoz_gpu_handle id,
                                                  khaoz_gpu_handle fence_id, uint32_t offset, void* data,
                                                  uint32_t length, uint32_t* completed, khaoz_gpu_refusal* refusal) {
    // NOLINTEND(bugprone-easily-swappable-parameters)
    return call(refusal, [&] {
        output(completed) = 0;
        require_data(data, length);
        require_readable_device(owner);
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

        require_readable_device(owner);
        if (device->is_closing())
            return;
        const auto through = device->poll();
        if (completion->completion == 0 || completion->completion > through || target->last_use > through)
            return;
        if (length != 0)
            translate_device_loss(*device, [&] { target->read(offset, data, length); });
        *completed = 1;
    });
}
