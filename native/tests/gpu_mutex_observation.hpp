#pragma once

#include "gpu/observed_mutex.hpp"

namespace khaoz::gpu {

class mutex_test_access {
  public:
    using event = observed_mutex::event;

    static void wait_until_armed(observed_mutex& gate) noexcept { gate.event_.wait(event::inactive); }
    static void arm(observed_mutex& gate) noexcept {
        gate.event_.store(event::observing);
        gate.event_.notify_all();
    }
    static void complete(observed_mutex& gate) noexcept { gate.signal(event::complete); }
    static event outcome(observed_mutex& gate) noexcept {
        gate.event_.wait(event::observing);
        return gate.event_.load();
    }
    static void disarm(observed_mutex& gate) noexcept { gate.event_.store(event::inactive); }
};

} // namespace khaoz::gpu
