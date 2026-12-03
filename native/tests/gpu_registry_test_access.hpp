#pragma once

#include "gpu/handles.hpp"
#include "gpu_mutex_observation.hpp"

#include <utility>

namespace khaoz::gpu {

class registry_test_access {
  public:
    static bool completes_with_gate_held(handles& owner, auto poll) {
        return mutex_test_access::completes_with_gate_held(owner.mutex_, std::move(poll));
    }

    static khaoz_gpu_device_counters read_counters(const handles& owner, khaoz_gpu_handle device, auto before_sample) {
        return owner.read_counters(device, std::move(before_sample));
    }
};

} // namespace khaoz::gpu
