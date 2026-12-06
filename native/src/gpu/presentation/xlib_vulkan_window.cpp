#include "foreign_vulkan_window.hpp"

// NOLINTNEXTLINE(bugprone-reserved-identifier) Xlib uses this tag for the opaque Display type.
struct _XDisplay;
using Display = _XDisplay;
using Window = unsigned long;
using VisualID = unsigned long;

#include <vulkan/vulkan_xlib.h>

namespace khaoz::gpu {
namespace {

surface_creation_result create(const window_host& host, PFN_vkGetInstanceProcAddr loader, VkInstance instance,
                               const VkAllocationCallbacks* allocator, VkSurfaceKHR* surface) {
    VkXlibSurfaceCreateInfoKHR desc{};
    desc.sType = VK_STRUCTURE_TYPE_XLIB_SURFACE_CREATE_INFO_KHR;
    desc.dpy = std::bit_cast<Display*>(static_cast<uintptr_t>(host.display_or_module));
    desc.window = static_cast<Window>(host.window);
    return create_foreign_surface<PFN_vkCreateXlibSurfaceKHR>(host, loader, instance, allocator, surface, desc,
                                                              "vkCreateXlibSurfaceKHR");
}

} // namespace

decltype(vulkan_window_operations::create) xlib_surface_creator() noexcept { return create; }

} // namespace khaoz::gpu
