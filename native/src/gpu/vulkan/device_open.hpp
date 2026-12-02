#pragma once

#include "khaoz/khaoz_gpu.h"

namespace khaoz::vulkan {

khaoz_gpu_handle open_gpu_device(const khaoz_gpu_device_desc& request, uint32_t diagnostic_features);

} // namespace khaoz::vulkan
