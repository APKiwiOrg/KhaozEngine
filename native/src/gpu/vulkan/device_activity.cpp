#include "device_activity.hpp"

#ifdef KHAOZ_GPU_ACTIVITY_TEST
#include "gpu_activity_probe.hpp"
#endif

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
#ifdef KHAOZ_GPU_ACTIVITY_TEST
    gpu::test::observe_activity(gpu::test::activity_point::entering_release);
#endif
    const auto previous = word_.fetch_sub(1);
#ifdef KHAOZ_GPU_ACTIVITY_TEST
    gpu::test::observe_activity(gpu::test::activity_point::releasing);
#endif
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
#ifdef KHAOZ_GPU_ACTIVITY_TEST
                if (!idle)
                    gpu::test::observe_activity(gpu::test::activity_point::waiting);
#endif
                return idle;
            });
        }
        state.lock();
    }
}

} // namespace khaoz::vulkan
