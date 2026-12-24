#pragma once

#include "cocoa_host_call.hpp"
#include "gpu/abi.hpp"
#include "test_checkpoint.hpp"

#include <atomic>
#include <dispatch/dispatch.h>
#include <limits>
#include <mutex>
#include <optional>

namespace MTL {
class CommandBuffer;
}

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

    close_result close() noexcept;
    close_result admit_close() noexcept;
    bool wait_for_idle(dispatch_time_t deadline) const noexcept;
    void cancel_close() noexcept;
    bool enter() noexcept;
    void leave() noexcept;
    bool closing() const noexcept { return (count_.load() & closed_bit) != 0; }
    bool hosting() const noexcept { return (count_.load() & host_bits) != 0; }
    bool hosting(cocoa_host_operation operation) const noexcept {
        return (count_.load() & static_cast<uint64_t>(operation)) != 0;
    }

  private:
    friend class completion_wait_test_access;
    friend class cocoa_host_call;
    bool enter_host(cocoa_host_operation) noexcept;
    void leave_host(cocoa_host_operation) noexcept;

    // A Cocoa host call can synchronously enter close on the AppKit thread.
    static constexpr uint64_t closed_bit = uint64_t{1} << 63u;
    static constexpr uint64_t host_bits = static_cast<uint64_t>(cocoa_host_operation::acquire_drawable) |
                                          static_cast<uint64_t>(cocoa_host_operation::present) |
                                          static_cast<uint64_t>(cocoa_host_operation::update_layer) |
                                          static_cast<uint64_t>(cocoa_host_operation::sample_metrics);
    std::atomic_uint64_t count_{};
    completion_signal idle_;
};

class completion_route {
  public:
    void bind(khaoz_gpu_handle owner) noexcept;
    void publish(int32_t code, const char* detail = nullptr) noexcept;
    void publish_failure(const MTL::CommandBuffer& finished) noexcept;
    void stop() noexcept { enabled_.store(false); }
    bool enabled() const noexcept { return enabled_.load(); }
    int32_t fault() const noexcept { return code_.load(); }
    bool lost() const noexcept { return fault() != 0; }
    std::optional<khaoz_gpu_refusal> loss() const noexcept;
    void describe(khaoz_gpu_device_loss& output) const noexcept;
    void require_live() const;
    test_checkpoint& before_signal_for_tests() noexcept { return before_signal_; }

  private:
    mutable std::mutex publication_;
    khaoz_gpu_handle owner_{};
    char detail_[sizeof(khaoz_gpu_device_loss::detail)]{};
    std::atomic_int32_t code_{};
    std::atomic_bool enabled_{true};
    test_checkpoint before_signal_;
};

class wait_budget {
  public:
    explicit wait_budget(uint64_t timeout_ns) noexcept;
    bool bounded() const noexcept { return timeout_ns_ != infinite_wait; }
    bool polls() const noexcept { return timeout_ns_ == 0; }
    bool wait(const completion_signal& signal, const completion_route& route) const noexcept;

  private:
    uint64_t timeout_ns_;
    uint64_t started_;
};

} // namespace khaoz::metal
