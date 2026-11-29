#include "device.hpp"
#include "gpu/handles.hpp"

#include <algorithm>
#include <bit>
#include <limits>

namespace khaoz::vulkan {

void device::require_open() const {
    if (closing_)
        gpu::refuse(KHAOZ_ERROR_FAULTED, KHAOZ_GPU_REASON_DRIVER, "The GPU device is closing");
}

void device::require_live() const {
    require_open();
    require_unfaulted(fault_);
}

void device::publish_fault(VkResult result) {
    fault_ = result;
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
    retirement_.start();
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
    if (!closing_ && fault_ == VK_SUCCESS && completed_ != submitted_) {
        uint64_t through{};
        queue_check(api.vkGetSemaphoreCounterValue(handle, timeline_, &through), "Could not poll GPU completion");
        completed_ = std::max(completed_, through);
    }
    retire_completed();
    return completed_;
}

bool device::wait(std::unique_lock<std::mutex>& lock, uint64_t timeout_ns) {
    require_open();
    if (is_lost())
        return true;
    require_live();
    flush_texture_setup();
    return wait_until(lock, {submitted_, timeout_ns});
}

bool device::drain(std::unique_lock<std::mutex>& lock, uint64_t timeout_ns) {
    if (!wait(lock, timeout_ns))
        return false;
    const auto cutoff = retired_;
    while_unlocked(lock, [&] { retirement_.wait_through(cutoff); });
    return true;
}

bool device::wait_for_map(std::unique_lock<std::mutex>& lock, staging_map_wait request) {
    constexpr auto forever = std::numeric_limits<uint64_t>::max();
    if (request.mode != gpu::abi_u32(KHAOZ_GPU_MAP_WRITE))
        return wait(lock, forever);
    flush_texture_setup();
    if (request.last_use > completed_)
        poll();
    return wait_until(lock, {request.last_use, forever});
}

bool device::wait_until(std::unique_lock<std::mutex>& lock, timeline_wait request) {
    if (request.cutoff <= completed_) {
        retire_completed();
        return true;
    }
    auto wait_info = info<VkSemaphoreWaitInfo>(VK_STRUCTURE_TYPE_SEMAPHORE_WAIT_INFO);
    wait_info.semaphoreCount = 1;
    wait_info.pSemaphores = &timeline_;
    wait_info.pValues = &request.cutoff;
    const auto result =
        while_unlocked(lock, [&] { return api.vkWaitSemaphores(handle, &wait_info, request.timeout_ns); });
    if (result == VK_TIMEOUT)
        return false;
    queue_check(result, "Could not wait for GPU completion");
    completed_ = std::max(completed_, request.cutoff);
    retire_completed();
    return true;
}

void device::retire_completed() noexcept {
    if (retired_ == completed_)
        return;
    auto end = pending_.begin();
    for (; retired_ < completed_; ++retired_, ++end)
        (*end)->recycle_uploads();
    retirement_.enqueue(pending_, end, retired_);
}

} // namespace khaoz::vulkan
