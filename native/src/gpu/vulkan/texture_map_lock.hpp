#pragma once

#include <atomic>
#include <condition_variable>
#include <cstdint>
#include <mutex>

namespace khaoz::vulkan {

class texture_map_lock {
  public:
    template <class Mutex> std::unique_lock<Mutex> acquire(Mutex& mutex) {
        signal(event::acquiring);
        return std::unique_lock(mutex);
    }

  private:
    friend class texture_map_test_access;

    enum class event : std::uint8_t { inactive, observing, acquiring, returned };
    static_assert(std::atomic<event>::is_always_lock_free);

    void signal(event value) {
        // An inactive observer costs one relaxed load and branch on the path that takes the device mutex.
        if (event_.load(std::memory_order_relaxed) != event::observing)
            return;
        {
            const std::lock_guard observation(observation_);
            auto expected = event::observing;
            if (!event_.compare_exchange_strong(expected, value, std::memory_order_release, std::memory_order_relaxed))
                return;
        }
        observed_.notify_one();
    }

    // The observer waits on a condition variable: MSVC's atomic wait imports WaitOnAddress, outside the runtime floor.
    std::atomic<event> event_{event::inactive};
    std::mutex observation_;
    std::condition_variable observed_;
};

} // namespace khaoz::vulkan
