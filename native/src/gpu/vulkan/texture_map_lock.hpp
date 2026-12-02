#pragma once

#include <atomic>
#include <cstdint>
#include <mutex>

namespace khaoz::vulkan {

class texture_map_lock {
  public:
    std::unique_lock<std::mutex> acquire(std::mutex& mutex) {
        signal(event::acquiring);
        return std::unique_lock(mutex);
    }

  private:
    friend class texture_map_test_access;

    enum class event : std::uint8_t { inactive, observing, acquiring, returned };
    static_assert(std::atomic<event>::is_always_lock_free);

    void signal(event value) noexcept {
        // An inactive observer costs one relaxed load and branch on the path that takes the device mutex.
        auto expected = event::observing;
        if (event_.load(std::memory_order_relaxed) == expected &&
            event_.compare_exchange_strong(expected, value, std::memory_order_release, std::memory_order_relaxed))
            event_.notify_one();
    }

    std::atomic<event> event_{event::inactive};
};

} // namespace khaoz::vulkan
