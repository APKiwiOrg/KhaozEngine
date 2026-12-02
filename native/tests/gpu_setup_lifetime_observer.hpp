#pragma once

#include "gpu_fixture_control.hpp"

#include <vulkan/vulkan.h>

#include <algorithm>
#include <span>

namespace khaoz::gpu::test {

class setup_lifetime_observer {
  public:
    void arm() {
        *this = {};
        armed_ = true;
    }

    void clear(VkCommandBuffer commands, VkImage image) {
        if (!armed_)
            return;
        commands_ = commands;
        image_ = image;
        state_.clear_recorded = true;
        state_.live = true;
        armed_ = false;
    }

    void upload(VkCommandBuffer commands, VkImage image) {
        if (image == image_ && commands == commands_)
            state_.upload_recorded = true;
    }

    void submit(std::span<const VkCommandBufferSubmitInfo> commands) {
        if (commands_ != VK_NULL_HANDLE &&
            std::ranges::any_of(commands, [&](const auto& entry) { return entry.commandBuffer == commands_; }))
            state_.submitted = true;
    }

    void destroy(VkImage image) {
        if (image == image_)
            state_.live = false;
    }

    gpu_fixture_setup_lifetime state() const { return state_; }

  private:
    VkCommandBuffer commands_{};
    VkImage image_{};
    gpu_fixture_setup_lifetime state_{};
    bool armed_{};
};

} // namespace khaoz::gpu::test
