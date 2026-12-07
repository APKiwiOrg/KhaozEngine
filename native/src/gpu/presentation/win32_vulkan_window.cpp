#include "foreign_vulkan_window.hpp"

#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>

#include <vulkan/vulkan_win32.h>

namespace khaoz::gpu {
namespace {

HWND hwnd(const window_host& host) { return std::bit_cast<HWND>(static_cast<uintptr_t>(host.window)); }

HINSTANCE hinstance(const window_host& host) {
    return std::bit_cast<HINSTANCE>(static_cast<uintptr_t>(host.display_or_module));
}

surface_creation_result create(const window_host& host, PFN_vkGetInstanceProcAddr loader, VkInstance instance,
                               const VkAllocationCallbacks* allocator, VkSurfaceKHR* surface) {
    VkWin32SurfaceCreateInfoKHR desc{};
    desc.sType = VK_STRUCTURE_TYPE_WIN32_SURFACE_CREATE_INFO_KHR;
    desc.hwnd = hwnd(host);
    desc.hinstance = hinstance(host);
    return create_foreign_surface<PFN_vkCreateWin32SurfaceKHR>(host, loader, instance, allocator, surface, desc,
                                                               "vkCreateWin32SurfaceKHR");
}

} // namespace

void require_win32_window(const window_host& host) {
    const DWORD owner = GetWindowThreadProcessId(hwnd(host), nullptr);
    if (owner == 0)
        refuse_window(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_WINDOW_HANDLES, "The HWND is unavailable",
                      {.kind = KHAOZ_GPU_WINDOW_WIN32});
    if (owner != GetCurrentThreadId())
        refuse_window(KHAOZ_ERROR_WRONG_OWNER, KHAOZ_GPU_REASON_WINDOW_THREAD, "The HWND belongs to another thread",
                      {.kind = KHAOZ_GPU_WINDOW_WIN32});
    if (std::bit_cast<HINSTANCE>(GetWindowLongPtrW(hwnd(host), GWLP_HINSTANCE)) != hinstance(host))
        refuse_window(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_WINDOW_HANDLES,
                      "The HINSTANCE does not belong to the HWND", {.kind = KHAOZ_GPU_WINDOW_WIN32});
}

decltype(vulkan_window_operations::create) win32_surface_creator() noexcept { return create; }

} // namespace khaoz::gpu
