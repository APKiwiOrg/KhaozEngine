#include "probe.hpp"

#include <bit>
#include <iostream>

window::window(const char* requested) {
    require(SDL_SetHint(SDL_HINT_VIDEO_DRIVER, requested), SDL_GetError());
    require(SDL_Init(SDL_INIT_VIDEO), SDL_GetError());
    try {
        const char* actual = SDL_GetCurrentVideoDriver();
        require(actual != nullptr && std::string_view(actual) == requested, "SDL selected a different window system");
        handle = SDL_CreateWindow("KhaozEngine Vulkan WSI probe", 320, 240, SDL_WINDOW_HIDDEN);
        require(handle != nullptr, SDL_GetError());
        require(SDL_ShowWindow(handle), SDL_GetError());
        require(SDL_SyncWindow(handle), SDL_GetError());
        SDL_PumpEvents();
        int width{}, height{};
        require(SDL_GetWindowSizeInPixels(handle, &width, &height), SDL_GetError());
        require(width > 0 && height > 0, "Window has no drawable extent");
        std::cout << "window=" << actual << " pixels=" << width << 'x' << height << std::endl;
    } catch (...) {
        SDL_DestroyWindow(handle);
        SDL_Quit();
        throw;
    }
}

window::~window() {
    SDL_DestroyWindow(handle);
    SDL_Quit();
}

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
#if defined(VK_USE_PLATFORM_WIN32_KHR) || defined(VK_USE_PLATFORM_XLIB_KHR)
    const auto properties = SDL_GetWindowProperties(handle);
    require(properties != 0, SDL_GetError());
#endif
#if defined(VK_USE_PLATFORM_WIN32_KHR)
    auto info = vk_record<VkWin32SurfaceCreateInfoKHR>(VK_STRUCTURE_TYPE_WIN32_SURFACE_CREATE_INFO_KHR);
    info.hwnd = static_cast<HWND>(SDL_GetPointerProperty(properties, SDL_PROP_WINDOW_WIN32_HWND_POINTER, nullptr));
    require(info.hwnd != nullptr, "SDL did not expose an HWND");
    info.hinstance = std::bit_cast<HINSTANCE>(GetWindowLongPtrW(info.hwnd, GWLP_HINSTANCE));
    require(info.hinstance != nullptr, "The HWND has no HINSTANCE");
    require(GetWindowThreadProcessId(info.hwnd, nullptr) == GetCurrentThreadId(), "The probe does not own the HWND");
    return create_surface<PFN_vkCreateWin32SurfaceKHR>(instance, "vkCreateWin32SurfaceKHR", info);
#elif defined(VK_USE_PLATFORM_XLIB_KHR) && defined(VK_USE_PLATFORM_WAYLAND_KHR)
    if (std::string_view(SDL_GetCurrentVideoDriver()) == "x11") {
        auto info = vk_record<VkXlibSurfaceCreateInfoKHR>(VK_STRUCTURE_TYPE_XLIB_SURFACE_CREATE_INFO_KHR);
        info.dpy =
            static_cast<Display*>(SDL_GetPointerProperty(properties, SDL_PROP_WINDOW_X11_DISPLAY_POINTER, nullptr));
        info.window = static_cast<Window>(SDL_GetNumberProperty(properties, SDL_PROP_WINDOW_X11_WINDOW_NUMBER, 0));
        require(info.dpy != nullptr && info.window != 0, "SDL did not expose the Xlib Display and XID");
        return create_surface<PFN_vkCreateXlibSurfaceKHR>(instance, "vkCreateXlibSurfaceKHR", info);
    }
    auto info = vk_record<VkWaylandSurfaceCreateInfoKHR>(VK_STRUCTURE_TYPE_WAYLAND_SURFACE_CREATE_INFO_KHR);
    info.display =
        static_cast<wl_display*>(SDL_GetPointerProperty(properties, SDL_PROP_WINDOW_WAYLAND_DISPLAY_POINTER, nullptr));
    info.surface =
        static_cast<wl_surface*>(SDL_GetPointerProperty(properties, SDL_PROP_WINDOW_WAYLAND_SURFACE_POINTER, nullptr));
    require(info.display != nullptr && info.surface != nullptr, "SDL did not expose the Wayland display and surface");
    return create_surface<PFN_vkCreateWaylandSurfaceKHR>(instance, "vkCreateWaylandSurfaceKHR", info);
#else
    static_cast<void>(instance);
    throw std::runtime_error("This build has no WSI route");
#endif
}
