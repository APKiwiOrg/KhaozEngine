#pragma once

#include "window_host.hpp"

#include <bit>

namespace khaoz::gpu {

#if defined(_WIN32)
void require_win32_window(const window_host&);
decltype(vulkan_window_operations::create) win32_surface_creator() noexcept;
#elif defined(__linux__)
decltype(vulkan_window_operations::create) xlib_surface_creator() noexcept;
decltype(vulkan_window_operations::create) wayland_surface_creator() noexcept;
#endif

template <class Create, class Info>
surface_creation_result create_foreign_surface(const window_host& host, PFN_vkGetInstanceProcAddr loader,
                                               VkInstance instance, const VkAllocationCallbacks* allocator,
                                               VkSurfaceKHR* surface, const Info& desc, const char* command) {
    // NOLINTNEXTLINE(bugprone-bitwise-pointer-cast) Vulkan returns this named command as PFN_vkVoidFunction.
    const auto create = std::bit_cast<Create>(loader(instance, command));
    if (create == nullptr)
        refuse_window(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_WINDOW_SURFACE_UNAVAILABLE,
                      "The Vulkan driver lacks a window surface command", {.kind = static_cast<uint32_t>(host.kind)},
                      command);
    VkSurfaceKHR candidate{};
    const auto result = create(instance, &desc, allocator, &candidate);
    if (result == VK_SUCCESS)
        *surface = candidate;
    return {result, command};
}

} // namespace khaoz::gpu
