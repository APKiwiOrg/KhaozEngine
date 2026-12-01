#pragma once

#include <vulkan/vulkan.h>

#include <cstdint>

namespace khaoz::gpu::test {

class transfer_source_observer {
  public:
    void arm() {
        source_ = {};
        state_ = state::unobserved;
        armed_ = true;
    }

    void observe(VkBuffer source) {
        if (!armed_)
            return;
        source_ = source;
        state_ = state::live;
        armed_ = false;
    }

    void destroy(VkBuffer buffer) {
        if (state_ == state::live && buffer == source_)
            state_ = state::released;
    }

    uint32_t code() const { return static_cast<uint32_t>(state_); }

  private:
    enum class state : uint8_t { unobserved, live, released };

    VkBuffer source_{};
    state state_{};
    bool armed_{};
};

} // namespace khaoz::gpu::test
