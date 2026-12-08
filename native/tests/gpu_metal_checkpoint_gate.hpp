#pragma once

#include "gpu/metal/test_checkpoint.hpp"
#include "gpu/metal/timeline.hpp"

#include <chrono>

namespace khaoz::metal {

inline constexpr auto schedule_guard = std::chrono::seconds(5);

class completion_checkpoint_test_gate {
  public:
    explicit completion_checkpoint_test_gate(test_checkpoint& checkpoint) : checkpoint_(checkpoint) {
        checkpoint_.observer_.store(&observation_);
    }

    ~completion_checkpoint_test_gate() {
        checkpoint_.observer_.store(nullptr);
        dispatch_release(observation_.entered);
        dispatch_release(observation_.resume);
    }

    completion_checkpoint_test_gate(const completion_checkpoint_test_gate&) = delete;
    completion_checkpoint_test_gate& operator=(const completion_checkpoint_test_gate&) = delete;

    bool entered() const {
        const auto timeout = std::chrono::duration_cast<std::chrono::nanoseconds>(schedule_guard).count();
        return dispatch_semaphore_wait(observation_.entered, dispatch_time(DISPATCH_TIME_NOW, timeout)) == 0;
    }

    void wait_until_entered() const { dispatch_semaphore_wait(observation_.entered, DISPATCH_TIME_FOREVER); }

    bool try_entered() const { return dispatch_semaphore_wait(observation_.entered, DISPATCH_TIME_NOW) == 0; }

    void release() const { dispatch_semaphore_signal(observation_.resume); }

  private:
    test_checkpoint& checkpoint_;
    test_checkpoint::observation observation_{dispatch_semaphore_create(0), dispatch_semaphore_create(0)};
};

class completion_wait_test_access {
  public:
    static void observe(const completion_signal& signal, dispatch_semaphore_t entered) {
        signal.wait_observer_.store(entered);
    }

    static void observe_close(device_activity& activity, dispatch_semaphore_t entered) {
        observe(activity.idle_, entered);
    }

    static bool was_observed(const completion_signal& signal) { return signal.wait_observer_.load() == nullptr; }
};

} // namespace khaoz::metal
