#pragma once

#include "gpu/presentation/platform_window_host.hpp"
#include "gpu_opened_window.hpp"
#include "platform/tests/platform_lease.hpp"

namespace khaoz::gpu::test {

// Keeps the platform lease and drawable while the fake driver supplies the surface.
inline std::unique_ptr<window_lease> fake_surface_lease(khaoz_platform_window* token) {
    auto host = platform_window_host(platform::test::lease_request(token).window, KHAOZ_GPU_BACKEND_VULKAN);
    host.vulkan = window_driver::lease()->host().vulkan;
    return std::make_unique<window_lease>(host, host.kind);
}

} // namespace khaoz::gpu::test
