#include "dispatch.hpp"

#include <algorithm>
#include <bit>
#include <limits>

namespace khaoz::vulkan {

void device::require_open() const {
    if (is_closing())
        gpu::refuse(KHAOZ_ERROR_FAULTED, KHAOZ_GPU_REASON_DEVICE_STATE, "The GPU device is closing");
}

void device::require_live() const {
    require_open();
    require_unfaulted(fault_.load());
}

void device::publish_fault(VkResult result) {
    std::lock_guard activity(activity_mutex_);
    if (is_lost())
        return;
    fault_.store(result);
    gpu::registry().set_device_fault(token_, std::bit_cast<uint32_t>(static_cast<int32_t>(result)),
                                     result == VK_ERROR_DEVICE_LOST);
}

void device::queue_check(VkResult result, driver_call call) {
    if (result == VK_ERROR_DEVICE_LOST) {
        publish_fault(result);
        gpu::refuse_driver(KHAOZ_ERROR_FAULTED, KHAOZ_GPU_REASON_DEVICE_LOST, call.diagnostic, result, call.name);
    }
    check(result, call);
}

std::unique_lock<std::mutex> device::lock_texture_setup(std::unique_lock<std::mutex>& lock, bool try_only) {
    std::unique_lock serial(texture_setup_mutex_, std::try_to_lock);
    if (!serial && !try_only) {
        while_unlocked(lock, [&] { serial.lock(); });
        require_live();
    }
    return serial;
}

void device::flush_texture_setup_locked(std::unique_lock<std::mutex>& lock) {
    if (texture_setup_ == nullptr)
        return;
    if (!texture_setup_sealed_) {
        try {
            while_unlocked(lock, [&] { texture_setup_->end(); });
        } catch (const gpu::refusal_error& error) {
            publish_fault(static_cast<VkResult>(error.details.driver_result));
            throw;
        }
        texture_setup_sealed_ = true;
        require_live();
    }
    submit_recording(texture_setup_);
    texture_setup_.reset();
    texture_setup_sealed_ = false;
}

uint64_t device::submit_recording(const std::shared_ptr<recording>& work) {
    const auto submitted = submitted_.load();
    if (submitted == std::numeric_limits<uint64_t>::max()) {
        gpu::refuse(KHAOZ_ERROR_FAULTED, KHAOZ_GPU_REASON_DEVICE_STATE, "The GPU completion timeline is exhausted");
    }
    poll();
    const uint64_t index = submitted + 1;
    auto signal = info<VkSemaphoreSubmitInfo>(VK_STRUCTURE_TYPE_SEMAPHORE_SUBMIT_INFO);
    signal.semaphore = timeline_;
    signal.value = index;
    signal.stageMask = VK_PIPELINE_STAGE_2_ALL_COMMANDS_BIT;
    auto commands = info<VkCommandBufferSubmitInfo>(VK_STRUCTURE_TYPE_COMMAND_BUFFER_SUBMIT_INFO);
    commands.commandBuffer = work->commands;
    auto submission = info<VkSubmitInfo2>(VK_STRUCTURE_TYPE_SUBMIT_INFO_2);
    submission.commandBufferInfoCount = 1;
    submission.pCommandBufferInfos = &commands;
    submission.signalSemaphoreInfoCount = 1;
    submission.pSignalSemaphoreInfos = &signal;

    std::list queued{work};
    const VkResult result = api.vkQueueSubmit2(queue_, 1, &submission, VK_NULL_HANDLE);
    // An out-of-memory submit did not consume the command buffer.
    const bool may_have_consumed = result != VK_ERROR_OUT_OF_HOST_MEMORY && result != VK_ERROR_OUT_OF_DEVICE_MEMORY;
    if (may_have_consumed) {
        std::lock_guard retirement(retirement_mutex_);
        pending_.splice(pending_.end(), queued);
    }
    if (result != VK_SUCCESS) {
        if (may_have_consumed)
            publish_fault(result);
        queue_check(result, {"vkQueueSubmit2", "Could not submit GPU work"});
    }

    for (const auto& resource : work->buffers)
        resource->last_use = index;
    submitted_.store(index);
    return index;
}

uint64_t device::poll() {
    const auto cutoff = submitted_.load();
    if (!is_closing() && fault_.load() == VK_SUCCESS && completed() < cutoff)
        query_completion(cutoff);
    return completed();
}

void device::query_completion(uint64_t cutoff) {
    uint64_t through{};
    queue_check(api.vkGetSemaphoreCounterValue(handle, timeline_, &through),
                {"vkGetSemaphoreCounterValue", "Could not poll GPU completion"});
    // The driver can signal a submission before its recording enters the retirement queue.
    observe_completion(std::min(through, cutoff));
}

bool device::drain(std::unique_lock<std::mutex>& lock, uint64_t timeout_ns) {
    require_open();
    if (is_lost())
        return true;
    require_live();

    {
        const auto serial = lock_texture_setup(lock, timeout_ns != std::numeric_limits<uint64_t>::max());
        if (!serial)
            return false;
        flush_texture_setup_locked(lock);
    }
    const timeline_wait request{submitted_.load(), timeout_ns};
    const active_operation active{*this};
    lock.unlock();
    return wait_and_release(request);
}

void* device::map_staging(std::unique_lock<std::mutex>& lock, std::shared_ptr<buffer> target,
                          staging_map_request request) {
    try {
        const auto serial = lock_texture_setup(lock, false);
        flush_texture_setup_locked(lock);
        require_map_closed(target->mapping_mode(), {request.id, request.mode});
        gpu::registry().inspect(token_, request.id, request.kind);
    } catch (...) {
        release_child(lock, std::move(target));
        throw;
    }
    constexpr auto forever = std::numeric_limits<uint64_t>::max();
    const auto cutoff = request.mode == gpu::abi_u32(KHAOZ_GPU_MAP_WRITE) ? target->last_use : submitted_.load();
    const active_operation active{*this};
    auto lease = std::move(target);
    lease->reserve_map(request.mode);
    gpu::registry().set_map(request.id, request.mode);
    lock.unlock();

    void* data{};
    try {
        if (!wait_and_release({cutoff, forever}))
            gpu::refuse(KHAOZ_ERROR_FAULTED, KHAOZ_GPU_REASON_DEVICE_STATE, "Could not drain GPU work before mapping",
                        request.id);
        require_live();
        gpu::registry().inspect(token_, request.id, request.kind);
        translate_device_loss(*this, [&] { data = lease->map(request.mode); });
    } catch (...) {
        gpu::registry().clear_map_if_live(request.id);
        lease->cancel_map();
        throw;
    }
    gpu::registry().inspect(token_, request.id, request.kind);
    return data;
}

bool device::wait_and_release(timeline_wait request) {
    if (request.cutoff > completed()) {
        auto wait_info = info<VkSemaphoreWaitInfo>(VK_STRUCTURE_TYPE_SEMAPHORE_WAIT_INFO);
        wait_info.semaphoreCount = 1;
        wait_info.pSemaphores = &timeline_;
        wait_info.pValues = &request.cutoff;
        const auto result = api.vkWaitSemaphores(handle, &wait_info, request.timeout_ns);
        if (result == VK_TIMEOUT)
            return false;
        queue_check(result, {"vkWaitSemaphores", "Could not wait for GPU completion"});
        observe_completion(request.cutoff);
    }
    retire_recordings(request.cutoff);
    descriptors.retry_pending();
    return true;
}

void device::observe_completion(uint64_t through) noexcept {
    auto observed = completed();
    while (observed < through && !completed_.compare_exchange_weak(observed, through)) {
    }
}

void device::release_completed(std::unique_lock<std::mutex>& lock, uint64_t cutoff,
                               std::optional<khaoz_gpu_handle> disposed) {
    const active_operation active{*this};
    auto child = disposed ? gpu::registry().remove(token_, *disposed) : std::shared_ptr<void>{};
    lock.unlock();
    retire_recordings(cutoff);
    child.reset();
    descriptors.retry_pending();
}

void device::retire_recordings(uint64_t cutoff) noexcept {
    for (;;) {
        std::shared_ptr<recording> retired;
        {
            std::lock_guard retirement(retirement_mutex_);
            if (retired_ >= cutoff)
                return;
            retired = std::move(pending_.front());
            pending_.pop_front();
            ++retired_;
        }
        retired->recycle_uploads();
    }
}

} // namespace khaoz::vulkan
