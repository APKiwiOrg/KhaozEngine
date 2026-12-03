#pragma once

#include "gpu/vulkan/dispatch.hpp"

namespace khaoz::vulkan {

class device_activity_test_access {
  public:
    using point = device_activity::point;

    static void set_observer(device& owner, device_activity::observer callback) noexcept {
        owner.activity_.observer_.store(callback, std::memory_order_relaxed);
    }
};

} // namespace khaoz::vulkan

namespace khaoz::gpu::test {

using activity_point = vulkan::device_activity_test_access::point;

struct activity_probe {
    virtual void observe(activity_point point) noexcept = 0;
    static inline thread_local activity_probe* current{};

  protected:
    ~activity_probe() = default;
};

inline void observe_activity(activity_point point) noexcept {
    if (activity_probe::current != nullptr)
        activity_probe::current->observe(point);
}

} // namespace khaoz::gpu::test
