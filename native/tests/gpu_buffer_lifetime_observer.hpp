#pragma once

#include <vulkan/vulkan.h>

#include <cstdint>

namespace khaoz::gpu::test {

class buffer_lifetime_observer {
  public:
    void arm() {
        buffer_ = {};
        state_ = state::unobserved;
        armed_ = true;
    }

    void observe(VkBuffer buffer) {
        if (!armed_)
            return;
        buffer_ = buffer;
        state_ = state::live;
        armed_ = false;
    }

    void destroy(VkBuffer buffer) {
        if (state_ == state::live && buffer == buffer_)
            state_ = state::released;
    }

    uint32_t code() const { return static_cast<uint32_t>(state_); }

  private:
    enum class state : uint8_t { unobserved, live, released };

    VkBuffer buffer_{};
    state state_{};
    bool armed_{};
};

} // namespace khaoz::gpu::test
