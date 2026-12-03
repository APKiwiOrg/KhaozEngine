#pragma once

#include "khaoz/khaoz_gpu.h"

namespace khaoz::vulkan {

inline constexpr uint32_t default_frames_in_flight = 3;

inline constexpr uint32_t max_frames_in_flight = 16;

constexpr bool valid_frames_in_flight(uint32_t count) noexcept { return count >= 2 && count <= max_frames_in_flight; }

struct device_open_options {
    uint32_t frames_in_flight;
    uint32_t diagnostic_features{};
};

khaoz_gpu_handle open_gpu_device(const khaoz_gpu_device_desc& request, device_open_options options);

} // namespace khaoz::vulkan
