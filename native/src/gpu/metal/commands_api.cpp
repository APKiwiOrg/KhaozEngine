#include "api.hpp"
#include "gpu/recording_lifetime.hpp"
#include "legacy.hpp"

using namespace khaoz::gpu;
using namespace khaoz::metal;

khaoz_gpu_attachment_clear_state device::read_attachment_clear_state(attachment_clear_target target) {
    const device_activity::lease active(activity());
    require_call(target.owner);
    if (!active)
        refuse(KHAOZ_ERROR_STALE_HANDLE, KHAOZ_GPU_REASON_STALE, "The Metal device is closing", target.owner);
    const auto list = list_for(target.owner, target.commands);
    if (!list->work)
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_NOT_RECORDING, "No Metal recording is available",
               target.commands);
    return list->work->render.pass.attachment_clear_state();
}

std::weak_ptr<const void> khaoz::metal::recording_lifetime(command_recording_query query) {
    validation_delivery::require_outside(query.owner);
    const auto owner = device_for(query.owner);
    const device_activity::lease active(owner->activity());
    if (!active)
        refuse(KHAOZ_ERROR_STALE_HANDLE, KHAOZ_GPU_REASON_STALE, "The Metal device is closing", query.owner);
    return list_for(query.owner, query.commands)->require_recording(query.commands).lifetime;
}

// The legacy ABI accepts opaque handles and fixed-width offsets in this order.
// NOLINTBEGIN(bugprone-easily-swappable-parameters)
khaoz_status khaoz::metal::legacy::commands_create(khaoz_gpu_handle owner, khaoz_gpu_handle* id,
                                                   khaoz_gpu_refusal* refusal) {
    clear_if_present(id);
    return with_device(owner, refusal, [&](auto&) {
        auto& result = output(id);
        result = registry().add(owner, KHAOZ_GPU_KIND_COMMANDS, std::make_shared<command_list>());
    });
}

khaoz_status khaoz::metal::legacy::commands_begin(khaoz_gpu_handle owner, khaoz_gpu_handle id,
                                                  khaoz_gpu_refusal* refusal) {
    return with_device(owner, refusal, [&](auto& device) {
        const auto list = list_for(owner, id);
        if (list->work && !list->work->sealed)
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_RECORDING, "The Metal command list is recording", id);
        list->work.reset();
        // A list begun on a lost device records nothing and stays in the same state as a live one.
        auto next = device.new_recording(id);
        end_on_loss(owner, refusal, [&] { device.begin(*next); });
        if (++list->recording_id == 0)
            ++list->recording_id;
        list->work = std::move(next);
    });
}

khaoz_status khaoz::metal::legacy::commands_end(khaoz_gpu_handle owner, khaoz_gpu_handle id,
                                                khaoz_gpu_refusal* refusal) {
    return with_device(owner, refusal, [&](auto& device) {
        const auto list = list_for(owner, id);
        if (list->work && list->work->sealed)
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_ALREADY_SEALED,
                   "The Metal command list is already sealed", id);
        auto& work = list->require_recording(id);
        // Submit takes a list that a loss ended like any other sealed one, and drops it.
        end_on_loss(owner, refusal, [&] {
            device.route().require_live();
            if (work.encoded || work.timestamps)
                work.buffer();
            try {
                work.finish();
                device.finish_timestamp_tail(work);
            } catch (...) {
                if (!device.route().lost())
                    list->work.reset();
                throw;
            }
        });
        work.sealed = true;
    });
}

khaoz_status khaoz::metal::legacy::commands_require_recording(khaoz_gpu_handle owner, khaoz_gpu_handle id,
                                                              khaoz_gpu_refusal* refusal) {
    return with_device(owner, refusal, [&](auto&) { list_for(owner, id)->require_recording(id); });
}

khaoz_status khaoz::metal::legacy::commands_update_buffer(khaoz_gpu_handle owner, khaoz_gpu_handle list_id,
                                                          khaoz_gpu_handle id, uint32_t offset, const void* data,
                                                          uint32_t length, khaoz_gpu_refusal* refusal) {
    return with_work(owner, refusal, [&](auto& device) {
        const auto list = list_for(owner, list_id);
        const auto target = buffer_for(owner, id);
        auto& work = require_live_recording(device, *list, list_id);
        require_data(data, length);
        if (length == 0)
            return;
        require_range(target->logical_size, {offset, length}, id);
        buffer_use transfer{id, target, {uint64_t{target->stride} * work.segment + offset, length}};
        const bool partial_uniform = target->stride != 0 && (offset % 4 != 0 || length % 4 != 0);
        if (target->stride == 0) {
            require_aligned({id, offset});
            transfer.window.length = round_up(length, 4);
        }
        {
            std::lock_guard lock(device.state());
            require_gpu_access(transfer);
        }
        if (work.front.take(transfer, {static_cast<const std::byte*>(data), length}, work.uses))
            return;
        const auto upload = work.stage_upload(transfer);
        auto& source = *upload.buffer.storage.get();
        auto* destination = static_cast<std::byte*>(source.contents()) + upload.offset;
        std::memcpy(destination, data, length);
        std::memset(destination + length, 0, transfer.window.length - length);
        work.reserve_uses(1);
        device.route().require_live();
        if (partial_uniform) {
            work.close_encoders();
            device.partial_uniform_upload().encode(device, work, source, upload.offset, transfer);
        } else
            work.copy(source, upload.offset, *target->storage.get(), transfer.window);
        work.uses.push_back(std::move(transfer));
    });
}

khaoz_status khaoz::metal::legacy::commands_copy_buffer(khaoz_gpu_handle owner, khaoz_gpu_handle list_id,
                                                        khaoz_gpu_handle source_id, uint32_t source_offset,
                                                        khaoz_gpu_handle target_id, uint32_t target_offset,
                                                        uint32_t length, khaoz_gpu_refusal* refusal) {
    return with_work(owner, refusal, [&](auto& device) {
        const auto list = list_for(owner, list_id);
        const auto source = buffer_for(owner, source_id);
        const auto target = buffer_for(owner, target_id);
        auto& work = require_live_recording(device, *list, list_id);
        require_range(source->logical_size, {source_offset, length}, source_id);
        require_range(target->logical_size, {target_offset, length}, target_id);
        require_aligned({source_id, source_offset});
        require_aligned({target_id, target_offset});
        if (length == 0)
            return;
        const auto padded = round_up(length, 4);
        buffer_use read{source_id, source, {uint64_t{source->stride} * work.segment + source_offset, padded}};
        buffer_use write{target_id, target, {uint64_t{target->stride} * work.segment + target_offset, padded}};
        if (source == target && overlaps(read.window, write.window))
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_OVERLAP, "The Metal copy windows overlap", source_id);
        {
            std::lock_guard lock(device.state());
            require_gpu_access(read);
            require_gpu_access(write);
        }
        work.reserve_uses(2);
        device.route().require_live();
        work.copy(*source->storage.get(), read.window.offset, *target->storage.get(), write.window);
        work.uses.push_back(std::move(read));
        work.uses.push_back(std::move(write));
    });
}

khaoz_status khaoz::metal::legacy::submit(khaoz_gpu_handle owner, khaoz_gpu_handle id, const khaoz_gpu_handle* fences,
                                          uint32_t fence_count, khaoz_gpu_refusal* refusal) {
    return with_device(owner, refusal, [&](auto& device) {
        if (fences == nullptr && fence_count != 0)
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT,
                   "Completion fence array is missing");
        const auto list = list_for(owner, id);
        list->require_seal(id);
        const bool lost = end_on_loss(owner, refusal, [&] {
            device.submit(*list, owner, {fences, fence_count});
            device.route().require_live();
        });
        // A lost device takes the list and arms no fence.
        if (lost)
            list->work.reset();
    });
}

khaoz_status khaoz::metal::legacy::device_wait(khaoz_gpu_handle owner, uint64_t timeout_ns, uint32_t* completed,
                                               khaoz_gpu_refusal* refusal) {
    clear_if_present(completed);
    const wait_budget budget(timeout_ns);
    const auto drain = [&](device& device) {
        auto& result = output(completed);
        const bool lost = end_on_loss(owner, refusal, [&] { result = device.drain(budget) ? 1u : 0u; });
        // Nothing on a lost device is still running.
        if (lost)
            result = 1;
    };
    if (!budget.bounded())
        return with_device(owner, refusal, drain);

    return with_probe(owner, refusal, [&] {
        output(completed) = 0;
        const auto device = try_device_for(owner);
        if (!device)
            return;
        const device_activity::lease active(device->activity());
        if (active) {
            const auto pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
            drain(*device);
        }
    });
}

khaoz_status khaoz::metal::legacy::device_drain_for_close(khaoz_gpu_handle owner, uint64_t timeout_ns,
                                                          khaoz_gpu_refusal* refusal) {
    return with_work(owner, refusal, [&](auto& device) { device.drain_for_close({owner, timeout_ns}); });
}

khaoz_status khaoz::metal::legacy::fence_create(khaoz_gpu_handle owner, khaoz_gpu_handle* id,
                                                khaoz_gpu_refusal* refusal) {
    clear_if_present(id);
    return with_device(owner, refusal, [&](auto&) {
        auto& result = output(id);
        result = registry().add(owner, KHAOZ_GPU_KIND_FENCE, std::make_shared<fence>());
    });
}

khaoz_status khaoz::metal::legacy::fence_signaled(khaoz_gpu_handle owner, khaoz_gpu_handle id, uint32_t* signaled,
                                                  khaoz_gpu_refusal* refusal) {
    clear_if_present(signaled);
    return with_probe(owner, refusal, [&] {
        auto& result = output(signaled);
        registry().inspect(owner, id, KHAOZ_GPU_KIND_FENCE);
        const auto device = try_device_for(owner, pin_wait::slot);
        if (!device)
            return;
        const device_activity::lease active(device->activity());
        if (!active)
            device->test_checkpoints().denied_fence_poll.pause();
        if (const auto loss = device->route().loss()) {
            if (refusal != nullptr)
                *refusal = *loss;
            result = 1;
            return;
        }
        if (!active)
            return;
        const auto completion = registry().try_get<fence>(owner, id, KHAOZ_GPU_KIND_FENCE, pin_wait::slot);
        if (completion)
            result = device->fence_ready(*completion) ? 1u : 0u;
    });
}

khaoz_status khaoz::metal::legacy::fence_reset(khaoz_gpu_handle owner, khaoz_gpu_handle id,
                                               khaoz_gpu_refusal* refusal) {
    return with_device(owner, refusal, [&](auto& device) {
        const auto completion = fence_for(owner, id);
        const std::lock_guard lock(device.state());
        completion->target = 0;
    });
}

khaoz_status khaoz::metal::legacy::resource_destroy(khaoz_gpu_handle owner, khaoz_gpu_handle id,
                                                    khaoz_gpu_refusal* refusal) {
    return with_device(owner, refusal, [&](auto& device) { device.release_child(owner, id); });
}
// NOLINTEND(bugprone-easily-swappable-parameters)
