#pragma once

#include <algorithm>
#include <iterator>
#include <span>
#include <vector>
#include <vulkan/vulkan.h>

namespace khaoz::gpu::test {

class held_submission {
  public:
    held_submission(VkQueue queue, VkFence fence, const VkSubmitInfo2& info)
        : queue_(queue), fence_(fence), flags_(info.flags) {
        std::ranges::copy(std::span{info.pCommandBufferInfos, info.commandBufferInfoCount},
                          std::back_inserter(commands_));
        std::ranges::copy(std::span{info.pSignalSemaphoreInfos, info.signalSemaphoreInfoCount},
                          std::back_inserter(signals_));
    }

    static bool supports(const VkSubmitInfo2& info) {
        const auto chained = [](const auto& entry) { return entry.pNext != nullptr; };
        return info.pNext == nullptr && info.waitSemaphoreInfoCount == 0 &&
               std::ranges::none_of(std::span{info.pCommandBufferInfos, info.commandBufferInfoCount}, chained) &&
               std::ranges::none_of(std::span{info.pSignalSemaphoreInfos, info.signalSemaphoreInfoCount}, chained);
    }

    VkQueue queue() const { return queue_; }
    VkFence fence() const { return fence_; }

    VkResult send(PFN_vkQueueSubmit2 submit) const {
        const VkSubmitInfo2 info{.sType = VK_STRUCTURE_TYPE_SUBMIT_INFO_2,
                                 .pNext = nullptr,
                                 .flags = flags_,
                                 .waitSemaphoreInfoCount = 0,
                                 .pWaitSemaphoreInfos = nullptr,
                                 .commandBufferInfoCount = static_cast<uint32_t>(commands_.size()),
                                 .pCommandBufferInfos = commands_.data(),
                                 .signalSemaphoreInfoCount = static_cast<uint32_t>(signals_.size()),
                                 .pSignalSemaphoreInfos = signals_.data()};
        return submit(queue_, 1, &info, fence_);
    }

  private:
    VkQueue queue_;
    VkFence fence_;
    VkSubmitFlags flags_;
    std::vector<VkCommandBufferSubmitInfo> commands_;
    std::vector<VkSemaphoreSubmitInfo> signals_;
};

} // namespace khaoz::gpu::test
