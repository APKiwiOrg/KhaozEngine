#pragma once

#include "khaoz/khaoz_gpu.h"

#include <atomic>
#include <chrono>

namespace khaoz::gpu {

class wait_counter {
  public:
    using clock = std::chrono::steady_clock;
    using order = std::memory_order;

    void record(clock::time_point start) noexcept {
        const auto elapsed = std::chrono::duration_cast<std::chrono::nanoseconds>(clock::now() - start);
        nanoseconds_.fetch_add(static_cast<uint64_t>(elapsed.count()), order::relaxed);
        count_.fetch_add(1, order::relaxed);
    }

    uint64_t count() const noexcept { return count_.load(order::relaxed); }
    uint64_t nanoseconds() const noexcept { return nanoseconds_.load(order::relaxed); }
    void reset() noexcept {
        count_.store(0, order::release);
        nanoseconds_.store(0, order::release);
    }

  private:
    std::atomic_uint64_t count_{};
    std::atomic_uint64_t nanoseconds_{};
};

// Records one wait when it ends, also when the wait throws. A null counter measures nothing.
class measured_wait {
  public:
    explicit measured_wait(wait_counter* counter) noexcept
        : counter_(counter),
          start_(counter != nullptr ? wait_counter::clock::now() : wait_counter::clock::time_point{}) {}
    ~measured_wait() {
        if (counter_ != nullptr)
            counter_->record(start_);
    }
    measured_wait(const measured_wait&) = delete;
    measured_wait& operator=(const measured_wait&) = delete;

  private:
    wait_counter* counter_;
    wait_counter::clock::time_point start_;
};

class device_counter_values {
  public:
    using order = std::memory_order;
    static_assert(std::atomic_uint64_t::is_always_lock_free);

    khaoz_gpu_device_counters read() const noexcept {
        const auto retired = retired_.load(order::relaxed);
        const auto deferred = deferred_.load(order::relaxed);
        return {sizeof(khaoz_gpu_device_counters),
                KHAOZ_GPU_DESCRIPTOR_VERSION,
                frames_.load(order::relaxed),
                drains.count(),
                drains.nanoseconds(),
                stalls.count(),
                stalls.nanoseconds(),
                deferred,
                deferred >= retired ? deferred - retired : 0,
                acquires.count(),
                acquires.nanoseconds()};
    }

    void reset() noexcept {
        drains.reset();
        stalls.reset();
        acquires.reset();
        frames_.store(0, order::release);
        deferred_.store(0, order::release);
        retired_.store(0, order::release);
    }

    void begin_frame() noexcept { frames_.fetch_add(1, order::relaxed); }

    void defer(uint32_t count) noexcept { deferred_.fetch_add(count, order::relaxed); }
    void retire(uint32_t count) noexcept { retired_.fetch_add(count, order::relaxed); }

    wait_counter drains;
    wait_counter stalls;
    wait_counter acquires;

  private:
    std::atomic_uint64_t frames_{};
    std::atomic_uint64_t deferred_{};
    std::atomic_uint64_t retired_{};
};

} // namespace khaoz::gpu
