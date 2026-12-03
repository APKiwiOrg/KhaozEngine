#pragma once

#include <algorithm>
#include <cstdint>
#include <span>
#include <vulkan/vulkan.h>

namespace khaoz::gpu::test {

class timestamp_wait_profile {
  public:
    void require_idle() noexcept {
        require_idle_ = true;
        ready_ = false;
    }
    bool needs_idle() const noexcept { return require_idle_; }
    void idle() noexcept { ready_ = true; }
    bool host_queries_ready() const noexcept { return !require_idle_ || ready_; }
    void reset() noexcept { *this = {}; }

    void arm() noexcept { phase_ = phase::clear; }

    void begin_rendering(VkCommandBuffer commands, const VkRenderingInfo& rendering) noexcept {
        if (phase_ != phase::clear || rendering.colorAttachmentCount == 0 ||
            rendering.pColorAttachments[0].loadOp != VK_ATTACHMENT_LOAD_OP_CLEAR)
            return;
        command_ = commands;
        phase_ = phase::scope_end;
    }

    void end_rendering(VkCommandBuffer commands) noexcept {
        if (commands == command_ && phase_ == phase::scope_end)
            phase_ = phase::layout;
    }

    void barriers(VkCommandBuffer commands, std::span<const VkImageMemoryBarrier2> barriers) noexcept {
        if (commands == command_ && phase_ == phase::layout && std::ranges::any_of(barriers, [](const auto& barrier) {
                return barrier.oldLayout == VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL &&
                       barrier.newLayout == VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL;
            }))
            phase_ = phase::marker;
    }

    void timestamp(VkCommandBuffer commands, uint32_t index) noexcept {
        if (phase_ == phase::inactive || index != 1)
            return;
        phase_ = command_ == commands && phase_ == phase::marker ? phase::seal : phase::failed;
    }

    void seal(VkCommandBuffer commands) noexcept {
        if (commands == command_ && phase_ == phase::seal)
            phase_ = phase::complete;
    }

    bool ordered() const noexcept { return phase_ == phase::complete; }

  private:
    enum class phase : uint8_t { inactive, clear, scope_end, layout, marker, seal, complete, failed };
    VkCommandBuffer command_{};
    phase phase_{};
    bool require_idle_{};
    bool ready_{};
};

} // namespace khaoz::gpu::test
