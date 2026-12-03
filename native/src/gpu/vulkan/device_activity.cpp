#include "device_activity.hpp"

namespace khaoz::vulkan {

bool device_activity::enter() noexcept {
    auto observed = word_.load();
    while ((observed & closed) == 0) {
        if (word_.compare_exchange_weak(observed, observed + 1))
            return true;
    }
    return false;
}

void device_activity::leave() noexcept {
    signal(point::entering_release);
    const auto previous = word_.fetch_sub(1);
    signal(point::releasing);
    if (previous == closed + 1) {
        const std::lock_guard lock(wake_mutex_);
        idle_.notify_one();
    }
}

void device_activity::quiesce(std::unique_lock<gpu::observed_mutex>& state) {
    while (word_.load() != closed) {
        state.unlock();
        {
            std::unique_lock wake(wake_mutex_);
            idle_.wait(wake, [&] {
                const bool idle = word_.load() == closed;
                if (!idle)
                    signal(point::waiting);
                return idle;
            });
        }
        state.lock();
    }
}

} // namespace khaoz::vulkan
