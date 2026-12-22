#pragma once

#include "window_host.hpp"

namespace khaoz::gpu {

// The platform domain defines this, so it links only when both domains are selected.
window_host platform_window_host(const khaoz_gpu_borrowed_window_desc& window, uint32_t backend);

} // namespace khaoz::gpu
