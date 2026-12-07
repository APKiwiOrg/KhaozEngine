#include "probe.hpp"

#include <bit>

const char* window::extension() const {
#if defined(VK_USE_PLATFORM_WIN32_KHR)
    if (std::string_view(SDL_GetCurrentVideoDriver()) == "windows")
        return VK_KHR_WIN32_SURFACE_EXTENSION_NAME;
#elif defined(VK_USE_PLATFORM_XLIB_KHR) && defined(VK_USE_PLATFORM_WAYLAND_KHR)
    const std::string_view driver = SDL_GetCurrentVideoDriver();
    if (driver == "x11")
        return VK_KHR_XLIB_SURFACE_EXTENSION_NAME;
    if (driver == "wayland")
        return VK_KHR_WAYLAND_SURFACE_EXTENSION_NAME;
#endif
    throw std::runtime_error("This build has no WSI route for the selected window system");
}

template <class Create, class Info>
VkSurfaceKHR create_surface(VkInstance instance, const char* command, const Info& info) {
    const auto create = std::bit_cast<Create>(vkGetInstanceProcAddr(instance, command));
    require(create != nullptr, command);
    VkSurfaceKHR surface{};
    check(create(instance, &info, nullptr, &surface), command);
    require(surface != VK_NULL_HANDLE, "The WSI call returned no surface");
    return surface;
}

VkSurfaceKHR window::surface(VkInstance instance) const {
#if defined(VK_USE_PLATFORM_WIN32_KHR) || (defined(VK_USE_PLATFORM_XLIB_KHR) && defined(VK_USE_PLATFORM_WAYLAND_KHR))
    const auto native = borrowed();
#endif
#if defined(VK_USE_PLATFORM_WIN32_KHR)
    auto info = vk_record<VkWin32SurfaceCreateInfoKHR>(VK_STRUCTURE_TYPE_WIN32_SURFACE_CREATE_INFO_KHR);
    info.hwnd = std::bit_cast<HWND>(static_cast<uintptr_t>(native.window));
    info.hinstance = std::bit_cast<HINSTANCE>(static_cast<uintptr_t>(native.display_or_module));
    return create_surface<PFN_vkCreateWin32SurfaceKHR>(instance, "vkCreateWin32SurfaceKHR", info);
#elif defined(VK_USE_PLATFORM_XLIB_KHR) && defined(VK_USE_PLATFORM_WAYLAND_KHR)
    if (native.kind == KHAOZ_GPU_WINDOW_XLIB) {
        auto info = vk_record<VkXlibSurfaceCreateInfoKHR>(VK_STRUCTURE_TYPE_XLIB_SURFACE_CREATE_INFO_KHR);
        info.dpy = std::bit_cast<Display*>(static_cast<uintptr_t>(native.display_or_module));
        info.window = static_cast<Window>(native.window);
        return create_surface<PFN_vkCreateXlibSurfaceKHR>(instance, "vkCreateXlibSurfaceKHR", info);
    }
    auto info = vk_record<VkWaylandSurfaceCreateInfoKHR>(VK_STRUCTURE_TYPE_WAYLAND_SURFACE_CREATE_INFO_KHR);
    info.display = std::bit_cast<wl_display*>(static_cast<uintptr_t>(native.display_or_module));
    info.surface = std::bit_cast<wl_surface*>(static_cast<uintptr_t>(native.window));
    return create_surface<PFN_vkCreateWaylandSurfaceKHR>(instance, "vkCreateWaylandSurfaceKHR", info);
#else
    static_cast<void>(instance);
    throw std::runtime_error("This build has no WSI route for the selected window system");
#endif
}
