#pragma once

#include <atomic>
#include <condition_variable>
#include <cstdint>
#include <mutex>

namespace khaoz::gpu {

class observed_mutex {
  public:
    void lock() {
        if (event_.load(std::memory_order_relaxed) == event::observing) {
            if (mutex_.try_lock())
                return;
            signal(event::blocking);
        }
        mutex_.lock();
    }

    bool try_lock() noexcept { return mutex_.try_lock(); }
    void unlock() noexcept { mutex_.unlock(); }

  private:
    friend class mutex_test_access;

    enum class event : std::uint8_t { inactive, observing, blocking, complete };
    static_assert(std::atomic<event>::is_always_lock_free);

    void signal(event value) noexcept {
        // An inactive observer costs one relaxed load and branch.
        if (event_.load(std::memory_order_relaxed) != event::observing)
            return;
        std::lock_guard lock(observation_mutex_);
        if (event_.load(std::memory_order_relaxed) == event::observing) {
            event_.store(value, std::memory_order_relaxed);
            observation_changed_.notify_all();
        }
    }

    std::atomic<event> event_{event::inactive};
    std::mutex observation_mutex_;
    std::mutex mutex_;
    // Atomic wait and notify import a synchronization API set outside the Windows runtime floor.
    std::condition_variable observation_changed_;
};

} // namespace khaoz::gpu
