#pragma once

#include "gpu/abi.hpp"

#include <atomic>
#include <dispatch/dispatch.h>
#include <limits>
#include <mutex>

namespace khaoz::metal {

inline constexpr uint64_t infinite_wait = std::numeric_limits<uint64_t>::max();

class completion_signal {
  public:
    completion_signal();
    ~completion_signal();
    completion_signal(const completion_signal&) = delete;
    completion_signal& operator=(const completion_signal&) = delete;

    void signal() noexcept;
    bool wait(dispatch_time_t deadline) const noexcept;
    bool ready() const noexcept { return ready_.load(std::memory_order_acquire); }

  private:
    friend class completion_wait_test_access;
    friend class device_activity;
    void rearm() noexcept;
    mutable std::atomic<dispatch_semaphore_t> wait_observer_{};
    dispatch_group_t group_;
    std::atomic_bool ready_{};
};

class device_activity {
  public:
    enum class host_operation : uint64_t {
        acquire_drawable = uint64_t{1} << 62u,
        present = uint64_t{1} << 61u,
        update_layer = uint64_t{1} << 60u,
    };

    enum class close_result : uint8_t { admitted, already_closing, host_busy };

    class lease {
      public:
        explicit lease(device_activity& activity) noexcept : activity_(activity), entered_(activity.enter()) {}
        ~lease() {
            if (entered_)
                activity_.leave();
        }
        lease(const lease&) = delete;
        lease& operator=(const lease&) = delete;
        explicit operator bool() const noexcept { return entered_; }

      private:
        device_activity& activity_;
        bool entered_{};
    };

    class host_call {
      public:
        host_call(device_activity& activity, host_operation operation) noexcept
            : activity_(activity), operation_(operation), entered_(activity.enter_host(operation)) {}
        ~host_call() {
            if (entered_)
                activity_.leave_host(operation_);
        }
        host_call(const host_call&) = delete;
        host_call& operator=(const host_call&) = delete;
        explicit operator bool() const noexcept { return entered_; }

      private:
        device_activity& activity_;
        host_operation operation_;
        bool entered_{};
    };

    close_result close() noexcept;
    void cancel_close() noexcept;
    bool enter() noexcept;
    void leave() noexcept;
    bool closing() const noexcept { return (count_.load() & closed_bit) != 0; }
    bool hosting() const noexcept { return (count_.load() & host_bits) != 0; }
    bool hosting(host_operation operation) const noexcept {
        return (count_.load() & static_cast<uint64_t>(operation)) != 0;
    }

  private:
    friend class completion_wait_test_access;
    bool enter_host(host_operation) noexcept;
    void leave_host(host_operation) noexcept;

    // A Cocoa host call can synchronously enter close on the AppKit thread.
    static constexpr uint64_t closed_bit = uint64_t{1} << 63u;
    static constexpr uint64_t host_bits = static_cast<uint64_t>(host_operation::acquire_drawable) |
                                          static_cast<uint64_t>(host_operation::present) |
                                          static_cast<uint64_t>(host_operation::update_layer);
    std::atomic_uint64_t count_{};
    completion_signal idle_;
};

class completion_route {
  public:
    void bind(khaoz_gpu_handle owner) noexcept;
    void publish(int32_t code) noexcept;
    void stop() noexcept { enabled_.store(false); }
    bool enabled() const noexcept { return enabled_.load(); }
    bool lost() const noexcept { return code_.load() != 0; }
    void require_live() const;

  private:
    std::mutex publication_;
    khaoz_gpu_handle owner_{};
    std::atomic_int32_t code_{};
    std::atomic_bool enabled_{true};
};

class wait_budget {
  public:
    explicit wait_budget(uint64_t timeout_ns) noexcept;
    bool bounded() const noexcept { return timeout_ns_ != infinite_wait; }
    bool wait(const completion_signal& signal, const completion_route& route) const noexcept;

  private:
    uint64_t timeout_ns_;
    uint64_t started_;
};

} // namespace khaoz::metal
