#pragma once

#include "gpu/device_open.hpp"
#include "window_host.hpp"

#include <memory>

namespace khaoz::gpu {

using windowed_device_creator = khaoz_gpu_handle (*)(const khaoz_gpu_device_windowed_desc&, device_open_options,
                                                     std::unique_ptr<window_lease>);

khaoz_status create_windowed_device(const khaoz_gpu_device_windowed_desc*, khaoz_gpu_handle*, khaoz_gpu_refusal*,
                                    windowed_device_creator) noexcept;

} // namespace khaoz::gpu

namespace khaoz::vulkan {

khaoz_gpu_handle open_windowed_gpu_device(const khaoz_gpu_device_desc&, gpu::device_open_options,
                                          std::unique_ptr<gpu::window_lease>,
                                          PFN_vkGetInstanceProcAddr injected_loader = nullptr);

} // namespace khaoz::vulkan
