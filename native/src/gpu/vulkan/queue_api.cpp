#include "dispatch.hpp"
#include "gpu/legacy_vulkan.hpp"
#include "gpu/recording_lifetime.hpp"

#include <algorithm>
#include <limits>
#include <span>

using namespace khaoz::gpu;
using namespace khaoz::vulkan;

namespace {

class submission_reservation {
  public:
    using fences = std::vector<std::shared_ptr<khaoz::vulkan::fence>>;
    submission_reservation(command_list& list, const fences& completions) : list_(list), completions_(completions) {
        list_.submitting = true;
        for (const auto& completion : completions_)
            completion->submitting = true;
    }
    ~submission_reservation() {
        list_.submitting = false;
        for (const auto& completion : completions_)
            completion->submitting = false;
    }
    submission_reservation(const submission_reservation&) = delete;
    submission_reservation& operator=(const submission_reservation&) = delete;

  private:
    command_list& list_;
    const fences& completions_;
};

// A list that a loss opens takes its calls and records nothing.
std::shared_ptr<recording> open_recording(device& owner) {
    std::shared_ptr<recording> result;
    try {
        if (!owner.is_lost())
            translate_device_loss(owner, [&] { result = std::make_shared<recording>(owner); });
    } catch (const refusal_error&) {
        if (!owner.is_lost())
            throw;
    }
    return result != nullptr ? result : std::make_shared<recording>(owner, recording::dropped{});
}

} // namespace

std::weak_ptr<const void> khaoz::vulkan::recording_lifetime(gpu::command_recording_query query) {
    const auto owner = device_for(query.owner);
    const std::lock_guard lock(owner->mutex);
    return require_recording(query.owner, query.commands);
}

khaoz_status khaoz::vulkan::legacy::commands_create(khaoz_gpu_handle owner, khaoz_gpu_handle* id,
                                                    khaoz_gpu_refusal* refusal) {
    return with_device(owner, refusal, [&](auto& device, auto&) {
        device.require_live();
        output(id) = registry().add(owner, KHAOZ_GPU_KIND_COMMANDS, std::make_shared<khaoz::vulkan::command_list>());
    });
}

khaoz_status khaoz::vulkan::legacy::fence_create(khaoz_gpu_handle owner, khaoz_gpu_handle* id,
                                                 khaoz_gpu_refusal* refusal) {
    return with_device(owner, refusal, [&](auto&, auto&) {
        output(id) = registry().add(owner, KHAOZ_GPU_KIND_FENCE, std::make_shared<khaoz::vulkan::fence>());
    });
}

khaoz_status khaoz::vulkan::legacy::commands_begin(khaoz_gpu_handle owner, khaoz_gpu_handle id,
                                                   khaoz_gpu_refusal* refusal) {
    return with_device(owner, refusal, [&](auto& device, auto& lock) {
        const command_list_lock serial(device, lock, {owner, id});
        std::shared_ptr<recording> previous;
        {
            const auto list = commands_for(owner, id);
            if (list->submitting || (list->active != nullptr && !list->sealed)) {
                refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_RECORDING,
                       "The command list is already recording", id);
            }
            if (list->recording_id == std::numeric_limits<uint64_t>::max())
                refuse(KHAOZ_ERROR_FAULTED, KHAOZ_GPU_REASON_DEVICE_STATE, "The recording sequence is exhausted", id);
            previous = std::exchange(list->active, open_recording(device));
            ++list->recording_id;
            list->sealed = false;
        }
        if (previous != nullptr)
            device.release_child(lock, std::move(previous));
        report_loss(owner, refusal);
    });
}

khaoz_status khaoz::vulkan::legacy::commands_end(khaoz_gpu_handle owner, khaoz_gpu_handle id,
                                                 khaoz_gpu_refusal* refusal) {
    return with_commands({owner, id}, refusal, [&](auto& device, auto& lock) {
        auto list = commands_for(owner, id);
        if (list->sealed) {
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_ALREADY_SEALED, "The command list is already sealed",
                   id);
        }
        require_recording(*list, id);
        // Submit takes a list that a loss ended like any other sealed one, and drops it.
        end_on_loss(owner, refusal, [&] {
            device.require_live();
            try {
                translate_device_loss(device, [&] {
                    if (list->active->timestamp_tail_armed()) {
                        list->encoding_timestamps = true;
                        list->active->end(lock);
                        list->encoding_timestamps = false;
                    } else {
                        list->active->end();
                    }
                });
            } catch (...) {
                list->encoding_timestamps = false;
                if (device.is_lost())
                    throw;
                auto rejected = std::move(list->active);
                list.reset();
                device.release_child(lock, std::move(rejected));
                throw;
            }
        });
        list->sealed = true;
    });
}

// The C ABI passes fixed-width handles and checks their kind and owner before use.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status khaoz::vulkan::legacy::commands_update_buffer(khaoz_gpu_handle owner, khaoz_gpu_handle list,
                                                           khaoz_gpu_handle id, uint32_t offset, const void* data,
                                                           uint32_t length, khaoz_gpu_refusal* refusal) {
    return with_commands({owner, list}, refusal, [&](auto&, auto&) {
        const auto work = require_live_recording({owner, list});
        auto target = buffer_for(owner, id);
        require_data(data, length);
        require_range(target->size, {offset, length}, id);
        require_unmapped(*target, id);
        if (length != 0)
            work->upload(target, offset, data, length);
    });
}

// The C ABI passes fixed-width handles and checks their kind and owner before use.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status khaoz::vulkan::legacy::commands_copy_buffer(khaoz_gpu_handle owner, khaoz_gpu_handle list,
                                                         khaoz_gpu_handle source_id, uint32_t source_offset,
                                                         khaoz_gpu_handle target_id, uint32_t target_offset,
                                                         uint32_t length, khaoz_gpu_refusal* refusal) {
    return with_commands({owner, list}, refusal, [&](auto&, auto&) {
        const auto work = require_live_recording({owner, list});
        auto source = buffer_for(owner, source_id);
        auto target = buffer_for(owner, target_id);
        require_range(source->size, {source_offset, length}, source_id);
        require_range(target->size, {target_offset, length}, target_id);
        if (source_offset % 4 != 0 || target_offset % 4 != 0) {
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_ALIGNMENT, "The copy offsets must be aligned",
                   source_offset % 4 != 0 ? source_id : target_id);
        }
        if (length == 0)
            return;
        if (source == target && source_offset < target_offset + length && target_offset < source_offset + length) {
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_OVERLAP, "The source and target ranges overlap",
                   source_id);
        }
        require_unmapped(*source, source_id);
        require_unmapped(*target, target_id);
        work->copy(source, source_offset, target, target_offset, length);
    });
}

khaoz_status khaoz::vulkan::legacy::submit(khaoz_gpu_handle owner, khaoz_gpu_handle id, const khaoz_gpu_handle* fences,
                                           uint32_t fence_count, khaoz_gpu_refusal* refusal) {
    return with_commands({owner, id}, refusal, [&](auto& device, auto& state) {
        std::unique_lock queue(device.submission_gate, std::defer_lock);
        state.unlock();
        queue.lock();
        device.require_queue_available();
        state.lock();
        device.require_operational();
        const submission_admission admission{queue, state};
        auto list = commands_for(owner, id);
        if (!list->sealed || list->active == nullptr) {
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_NOT_SEALED, "Submit requires a sealed command list",
                   id);
        }
        // A lost device takes the list and arms no fence.
        const auto drop = [&] {
            auto dropped = std::move(list->active);
            list->sealed = false;
            list.reset();
            admission.queue.unlock();
            device.release_child(admission.state, std::move(dropped));
        };
        if (device.is_lost()) {
            drop();
            device.require_live();
        }
        device.require_current_frame(*list->active, id);
        const auto require_unmapped_resources = [&] {
            for (const auto& resource : list->active->buffers)
                require_unmapped(*resource, id);
        };
        require_unmapped_resources();
        if (fences == nullptr && fence_count != 0) {
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT, "A nonempty fence span needs data");
        }

        std::vector<std::shared_ptr<khaoz::vulkan::fence>> completions;
        completions.reserve(fence_count);
        for (const auto handle : std::span{fences, fence_count}) {
            auto completion = fence_for(owner, handle);
            if (completion->completion != 0 || std::ranges::find(completions, completion) != completions.end()) {
                refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_FENCE_BUSY,
                       "Submit requires distinct, unsignaled fences", handle);
            }
            completions.push_back(std::move(completion));
        }

        try {
            const submission_reservation reserved{*list, completions};
            device.flush_texture_setup(admission.state);
            registry().inspect(owner, id, KHAOZ_GPU_KIND_COMMANDS);
            require_unmapped_resources();
            for (const auto handle : std::span{fences, fence_count})
                registry().inspect(owner, handle, KHAOZ_GPU_KIND_FENCE);
            const uint64_t value = device.submit(admission, list->active);
            device.uniforms.submitted();
            list->active->submit_timestamps(value);
            for (const auto& completion : completions)
                completion->completion = value;
        } catch (...) {
            if (device.is_lost()) {
                drop();
                throw;
            }
            admission.queue.unlock();
            device.release_child(admission.state, std::move(list));
            throw;
        }
        auto accepted = std::move(list->active);
        list->sealed = false;
        list.reset();
        admission.queue.unlock();
        device.release_completed(admission.state, device.completed(), {}, std::move(accepted));
    });
}

khaoz_status khaoz::vulkan::legacy::fence_signaled(khaoz_gpu_handle owner, khaoz_gpu_handle id, uint32_t* signaled,
                                                   khaoz_gpu_refusal* refusal) {
    return with_owner(owner, refusal, [&] {
        output(signaled) = 0;
        registry().inspect(0, owner, KHAOZ_GPU_KIND_DEVICE);
        registry().inspect(owner, id, KHAOZ_GPU_KIND_FENCE);
        const bool lost = end_on_loss(owner, refusal, [&] {
            require_not_lost(owner);
            const auto device = try_device_for(owner);
            if (device == nullptr)
                return;
            std::unique_lock lock(device->mutex, std::try_to_lock);
            if (!lock)
                return;
            const auto fence = registry().try_get<khaoz::vulkan::fence>(owner, id, KHAOZ_GPU_KIND_FENCE);
            if (fence != nullptr)
                *signaled = fence->completion != 0 && device->poll() >= fence->completion;
        });
        if (lost)
            *signaled = 1;
    });
}

khaoz_status khaoz::vulkan::legacy::fence_reset(khaoz_gpu_handle owner, khaoz_gpu_handle id,
                                                khaoz_gpu_refusal* refusal) {
    return with_device(owner, refusal, [&](auto&, auto&) {
        auto completion = fence_for(owner, id);
        if (completion->submitting)
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_FENCE_BUSY, "The fence is being submitted", id);
        completion->completion = 0;
    });
}
