#pragma once

#include "khaoz/khaoz_gpu.h"

#include <memory>

namespace khaoz::gpu {

struct command_recording_query {
    khaoz_gpu_handle owner;
    khaoz_gpu_handle commands;
};

struct recording_lifetime_info {
    std::weak_ptr<const void> token;
    bool direct_uploads{};
};

[[nodiscard]] inline bool same_recording(const std::weak_ptr<const void>& left,
                                         const std::weak_ptr<const void>& right) noexcept {
    return !left.owner_before(right) && !right.owner_before(left);
}

// The token stays live through encoding and execution of every part of the logical recording.
[[nodiscard]] recording_lifetime_info recording_lifetime(command_recording_query query);

} // namespace khaoz::gpu

namespace khaoz::metal {

[[nodiscard]] std::weak_ptr<const void> recording_lifetime(gpu::command_recording_query query);

} // namespace khaoz::metal

namespace khaoz::vulkan {

[[nodiscard]] std::weak_ptr<const void> recording_lifetime(gpu::command_recording_query query);

} // namespace khaoz::vulkan
