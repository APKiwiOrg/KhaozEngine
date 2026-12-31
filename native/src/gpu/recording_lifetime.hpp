#pragma once

#include "khaoz/khaoz_gpu.h"

#include <memory>

namespace khaoz::gpu {

struct command_recording_query {
    khaoz_gpu_handle owner;
    khaoz_gpu_handle commands;
};

// The token stays live through encoding and execution when the backend supports direct uploads.
[[nodiscard]] std::weak_ptr<const void> recording_lifetime(command_recording_query query);

} // namespace khaoz::gpu

namespace khaoz::metal {

[[nodiscard]] std::weak_ptr<const void> recording_lifetime(gpu::command_recording_query query);

} // namespace khaoz::metal
