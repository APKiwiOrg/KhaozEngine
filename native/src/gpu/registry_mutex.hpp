#pragma once

#include <atomic>
#include <cstdint>
#include <mutex>

namespace khaoz::gpu {

class registry_mutex {
  public:
    void lock() {
        signal(event::blocking);
        mutex_.lock();
    }

    bool try_lock() noexcept { return mutex_.try_lock(); }
    void unlock() noexcept { mutex_.unlock(); }

  private:
    friend class registry_test_access;

    enum class event : std::uint8_t { inactive, observing, blocking, complete };
    static_assert(std::atomic<event>::is_always_lock_free);

    void signal(event value) noexcept {
        auto expected = event::observing;
        if (event_.load(std::memory_order_relaxed) == expected &&
            event_.compare_exchange_strong(expected, value, std::memory_order_release, std::memory_order_relaxed))
            event_.notify_all();
    }

    std::atomic<event> event_{event::inactive};
    std::mutex mutex_;
};

} // namespace khaoz::gpu
