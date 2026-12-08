#include "foreign_vulkan_window.hpp"

#include <vulkan/vulkan_wayland.h>

namespace khaoz::gpu {
namespace {

surface_creation_result create(const window_host& host, PFN_vkGetInstanceProcAddr loader, VkInstance instance,
                               const VkAllocationCallbacks* allocator, VkSurfaceKHR* surface) {
    VkWaylandSurfaceCreateInfoKHR desc{};
    desc.sType = VK_STRUCTURE_TYPE_WAYLAND_SURFACE_CREATE_INFO_KHR;
    desc.display = std::bit_cast<wl_display*>(static_cast<uintptr_t>(host.display_or_module));
    desc.surface = std::bit_cast<wl_surface*>(static_cast<uintptr_t>(host.window));
    return create_foreign_surface<PFN_vkCreateWaylandSurfaceKHR>(host, loader, instance, allocator, surface, desc,
                                                                 "vkCreateWaylandSurfaceKHR");
}

} // namespace

decltype(vulkan_window_operations::create) wayland_surface_creator() noexcept { return create; }

} // namespace khaoz::gpu
