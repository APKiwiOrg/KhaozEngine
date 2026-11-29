#include "device.hpp"
#include "gpu/handles.hpp"

#include <algorithm>
#include <bit>
#include <limits>
#include <new>

namespace khaoz::vulkan {

void device::require_open() const {
    if (closing_)
        gpu::refuse(KHAOZ_ERROR_FAULTED, KHAOZ_GPU_REASON_DRIVER, "The GPU device is closing");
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
    gpu::registry().set_device_fault(token_, std::bit_cast<uint32_t>(static_cast<int32_t>(result)));
}

void device::queue_check(VkResult result, const char* message) {
    if (result == VK_ERROR_DEVICE_LOST) {
        publish_fault(result);
        gpu::refuse(KHAOZ_ERROR_FAULTED, KHAOZ_GPU_REASON_DEVICE_LOST, message, 0, result);
    }
    check(result, message);
}

recording& device::texture_setup() {
    if (texture_setup_sealed_)
        flush_texture_setup();
    if (texture_setup_ == nullptr)
        texture_setup_ = std::make_shared<recording>(*this);
    return *texture_setup_;
}

void device::flush_texture_setup() {
    if (texture_setup_ == nullptr)
        return;
    if (!texture_setup_sealed_) {
        try {
            texture_setup_->end();
        } catch (const gpu::refusal_error& error) {
            publish_fault(static_cast<VkResult>(error.details.driver_result));
            throw;
        }
        texture_setup_sealed_ = true;
    }
    submit_recording(texture_setup_);
    texture_setup_.reset();
    texture_setup_sealed_ = false;
}

uint64_t device::submit(const std::shared_ptr<recording>& work) {
    flush_texture_setup();
    return submit_recording(work);
}

uint64_t device::submit_recording(const std::shared_ptr<recording>& work) {
    if (submitted_ == std::numeric_limits<uint64_t>::max()) {
        gpu::refuse(KHAOZ_ERROR_FAULTED, KHAOZ_GPU_REASON_DRIVER, "The GPU completion timeline is exhausted");
    }
    poll();
    const uint64_t index = submitted_ + 1;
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

    pending_.push_back(work);
    const VkResult result = api.vkQueueSubmit2(queue_, 1, &submission, VK_NULL_HANDLE);
    if (result != VK_SUCCESS) {
        // Out-of-memory failures guarantee that the queue did not consume the recording.
        if (result == VK_ERROR_OUT_OF_HOST_MEMORY || result == VK_ERROR_OUT_OF_DEVICE_MEMORY)
            pending_.pop_back();
        else
            publish_fault(result);
        queue_check(result, "Could not submit GPU work");
    }

    submitted_ = index;
    for (const auto& resource : work->buffers)
        resource->last_use = index;
    return index;
}

uint64_t device::poll() {
    if (!closing_ && fault_.load() == VK_SUCCESS && completed_ != submitted_) {
        uint64_t through{};
        queue_check(api.vkGetSemaphoreCounterValue(handle, timeline_, &through), "Could not poll GPU completion");
        completed_ = std::max(completed_, through);
    }
    return completed_;
}

bool device::drain(std::unique_lock<std::mutex>& lock, uint64_t timeout_ns) {
    require_open();
    if (is_lost())
        return true;
    require_live();

    if (timeout_ns != std::numeric_limits<uint64_t>::max())
        return texture_setup_ == nullptr && wait_timed(lock, {submitted_, timeout_ns});

    flush_texture_setup();
    const auto cutoff = submitted_;
    if (!wait_until(lock, {cutoff, timeout_ns}))
        return false;
    release_completed(lock, cutoff);
    return true;
}

bool device::wait_for_map(std::unique_lock<std::mutex>& lock, staging_map_wait request) {
    constexpr auto forever = std::numeric_limits<uint64_t>::max();
    if (request.mode != gpu::abi_u32(KHAOZ_GPU_MAP_WRITE))
        return drain(lock, forever);
    flush_texture_setup();
    if (request.last_use > completed_)
        poll();
    if (!wait_until(lock, {request.last_use, forever}))
        return false;
    release_completed(lock, request.last_use);
    return true;
}

bool device::wait_until(std::unique_lock<std::mutex>& lock, timeline_wait request) {
    if (request.cutoff <= completed_)
        return true;
    const auto result = while_unlocked(lock, [&] { return wait_timeline(request); });
    if (result == VK_TIMEOUT)
        return false;
    queue_check(result, "Could not wait for GPU completion");
    completed_ = std::max(completed_, request.cutoff);
    return true;
}

bool device::wait_timed(std::unique_lock<std::mutex>& lock, timeline_wait request) {
    if (request.cutoff <= completed_)
        return true;
    const active_operation active{*this};
    lock.unlock();
    const auto result = wait_timeline(request);
    if (result == VK_TIMEOUT)
        return false;
    queue_check(result, "Could not wait for GPU completion");
    if (lock.try_lock())
        completed_ = std::max(completed_, request.cutoff);
    return true;
}

VkResult device::wait_timeline(timeline_wait request) const {
    auto wait_info = info<VkSemaphoreWaitInfo>(VK_STRUCTURE_TYPE_SEMAPHORE_WAIT_INFO);
    wait_info.semaphoreCount = 1;
    wait_info.pSemaphores = &timeline_;
    wait_info.pValues = &request.cutoff;
    return api.vkWaitSemaphores(handle, &wait_info, request.timeout_ns);
}

void device::release_completed(std::unique_lock<std::mutex>& lock, uint64_t cutoff,
                               std::optional<khaoz_gpu_handle> disposed) {
    const auto through = std::min(completed_, cutoff);
    auto child = disposed ? gpu::registry().remove(token_, *disposed) : std::shared_ptr<void>{};
    using retirement_batch = std::optional<decltype(pending_)>;
    auto batch = [&]() -> retirement_batch {
        if (retired_ >= through)
            return std::nullopt;
        try {
            return retirement_batch{std::in_place};
        } catch (const std::bad_alloc&) {
            // A failed cleanup allocation leaves completed recordings available for the next release.
            return std::nullopt;
        }
    }();
    if (batch) {
        auto end = pending_.begin();
        for (; retired_ < through; ++retired_, ++end)
            (*end)->recycle_uploads();
        batch->splice(batch->end(), pending_, pending_.begin(), end);
    }

    if (batch || child != nullptr || descriptors.has_pending()) {
        while_unlocked(lock, [&] {
            batch.reset();
            child.reset();
            descriptors.retry_pending();
        });
    }
}

} // namespace khaoz::vulkan
