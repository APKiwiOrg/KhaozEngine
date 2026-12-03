#pragma once

#include "gpu/observed_mutex.hpp"

#include <atomic>
#include <condition_variable>
#include <cstdint>
#include <mutex>

namespace khaoz::vulkan {

class device_activity {
  public:
    bool enter() noexcept;
    void retain_under_state() noexcept { word_.fetch_add(1); }
    void leave() noexcept;
    bool closing() const noexcept { return (word_.load() & closed) != 0; }
    void close_admission() noexcept { word_.fetch_or(closed); }
    void reopen() noexcept { word_.fetch_and(~closed); }
    void quiesce(std::unique_lock<gpu::observed_mutex>& state);

  private:
    friend class device_activity_test_access;

    enum class point : uint8_t { entering_release, releasing, waiting, contended };
    using observer = void (*)(point) noexcept;
    static_assert(std::atomic<observer>::is_always_lock_free);

    void signal(point value) const noexcept {
        // An inactive observer costs one relaxed load and branch.
        if (const auto callback = observer_.load(std::memory_order_relaxed); callback != nullptr)
            callback(value);
    }

    static constexpr uint64_t closed = uint64_t{1} << 63u;
    static_assert(std::atomic<uint64_t>::is_always_lock_free);
    std::atomic<uint64_t> word_{};
    std::atomic<observer> observer_{nullptr};
    std::mutex wake_mutex_;
    std::condition_variable idle_;
};

} // namespace khaoz::vulkan
