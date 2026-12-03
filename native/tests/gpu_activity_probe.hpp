#pragma once

#include <cstdint>

namespace khaoz::gpu::test {

enum class activity_point : uint8_t { entering_release, releasing, waiting, contended };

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
