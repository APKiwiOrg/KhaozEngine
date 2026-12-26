#pragma once

#include "khaoz/khaoz_gpu.h"

#include <optional>

namespace khaoz::gpu {

inline constexpr uint32_t default_frames_in_flight = 3;
inline constexpr uint32_t max_frames_in_flight = 16;

constexpr bool valid_frames_in_flight(uint32_t count) noexcept { return count >= 2 && count <= max_frames_in_flight; }

struct device_open_options {
    uint32_t frames_in_flight;
    uint32_t diagnostic_features{};
    bool window_admission_only{};
    bool window_vsync{};
};

using device_creator = khaoz_gpu_handle (*)(const khaoz_gpu_device_desc&, device_open_options);

device_open_options validated_device_options(const khaoz_gpu_device_diagnostic_desc&);

khaoz_gpu_handle unavailable_metal_device(const khaoz_gpu_device_desc&, device_open_options);

khaoz_status create_device_v2(const khaoz_gpu_device_diagnostic_desc* input, khaoz_gpu_handle* id,
                              khaoz_gpu_refusal* refusal, device_creator open_metal) noexcept;

} // namespace khaoz::gpu

namespace khaoz::vulkan {
khaoz_gpu_handle open_gpu_device(const khaoz_gpu_device_desc& request, gpu::device_open_options options);
}

#if defined(__APPLE__)
namespace khaoz::metal {
khaoz_gpu_handle open_gpu_device(const khaoz_gpu_device_desc& request, gpu::device_open_options options);
// The loss the close met, if any. The released token can no longer report it.
std::optional<khaoz_gpu_refusal> destroy_gpu_device(khaoz_gpu_handle owner);
} // namespace khaoz::metal
#endif
