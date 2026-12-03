#pragma once

#include "gpu/handles.hpp"
#include "gpu_mutex_observation.hpp"

#include <thread>

namespace khaoz::gpu {

class registry_test_access {
  public:
    static bool completes_with_gate_held(handles& owner, auto poll) {
        auto& mutex = owner.mutex_;
        std::jthread poller;
        std::unique_lock gate(mutex);
        poller = std::jthread([&] {
            mutex_test_access::wait_until_armed(mutex);
            poll();
            mutex_test_access::complete(mutex);
        });
        mutex_test_access::arm(mutex);
        const bool completed = mutex_test_access::outcome(mutex) == mutex_test_access::event::complete;
        gate.unlock();
        poller.join();
        mutex_test_access::disarm(mutex);
        return completed;
    }
};

} // namespace khaoz::gpu
