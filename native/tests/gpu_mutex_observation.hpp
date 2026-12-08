#pragma once

#include "gpu/observed_mutex.hpp"

#include <thread>
#include <utility>

namespace khaoz::gpu {

class mutex_test_access {
  public:
    using event = observed_mutex::event;

    static void wait_until_armed(observed_mutex& gate) noexcept { wait_past(gate, event::inactive); }
    static void arm(observed_mutex& gate) noexcept {
        std::lock_guard lock(gate.observation_mutex_);
        gate.event_.store(event::observing);
        gate.observation_changed_.notify_all();
    }
    static void complete(observed_mutex& gate) noexcept { gate.signal(event::complete); }
    static event outcome(observed_mutex& gate) noexcept { return wait_past(gate, event::observing); }
    static void disarm(observed_mutex& gate) noexcept {
        std::lock_guard lock(gate.observation_mutex_);
        gate.event_.store(event::inactive);
    }

    static bool completes_with_gate_held(observed_mutex& gate, auto sample) {
        std::unique_lock held(gate);
        return completes_before_contention(gate, std::move(sample), [&] { held.unlock(); });
    }

    static bool completes_before_contention(observed_mutex& gate, auto sample, auto release) {
        std::jthread worker([&] {
            wait_until_armed(gate);
            sample();
            complete(gate);
        });
        arm(gate);
        const bool completed = outcome(gate) == event::complete;
        release();
        worker.join();
        disarm(gate);
        return completed;
    }

  private:
    static event wait_past(observed_mutex& gate, event previous) noexcept {
        std::unique_lock lock(gate.observation_mutex_);
        gate.observation_changed_.wait(lock, [&] { return gate.event_.load() != previous; });
        return gate.event_.load();
    }
};

} // namespace khaoz::gpu
