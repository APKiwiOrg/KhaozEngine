#include "probe.hpp"

#include <bit>
#include <iostream>

#if defined(_WIN32)
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#endif

window::window(const char* requested) {
    require(SDL_SetHint(SDL_HINT_VIDEO_DRIVER, requested), SDL_GetError());
    require(SDL_Init(SDL_INIT_VIDEO), SDL_GetError());
    try {
        const char* actual = SDL_GetCurrentVideoDriver();
        require(actual != nullptr && std::string_view(actual) == requested, "SDL selected a different window system");
        handle = SDL_CreateWindow("KhaozEngine Vulkan WSI probe", 320, 240, SDL_WINDOW_HIDDEN | SDL_WINDOW_RESIZABLE);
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

khaoz_gpu_borrowed_window_desc window::borrowed() const {
    const auto properties = SDL_GetWindowProperties(handle);
    require(properties != 0, SDL_GetError());
    const auto pointer = [&](const char* name) {
        return static_cast<uint64_t>(std::bit_cast<uintptr_t>(SDL_GetPointerProperty(properties, name, nullptr)));
    };
    khaoz_gpu_borrowed_window_desc desc{};
    desc.size = sizeof(desc);
    desc.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
#if defined(_WIN32)
    const HWND hwnd = std::bit_cast<HWND>(static_cast<uintptr_t>(pointer(SDL_PROP_WINDOW_WIN32_HWND_POINTER)));
    require(hwnd != nullptr, "SDL did not expose an HWND");
    require(GetWindowThreadProcessId(hwnd, nullptr) == GetCurrentThreadId(), "The probe does not own the HWND");
    desc.kind = KHAOZ_GPU_WINDOW_WIN32;
    desc.window = std::bit_cast<uintptr_t>(hwnd);
    desc.display_or_module = static_cast<uintptr_t>(GetWindowLongPtrW(hwnd, GWLP_HINSTANCE));
#else
    if (std::string_view(SDL_GetCurrentVideoDriver()) == "x11") {
        desc.kind = KHAOZ_GPU_WINDOW_XLIB;
        desc.window = static_cast<uint64_t>(SDL_GetNumberProperty(properties, SDL_PROP_WINDOW_X11_WINDOW_NUMBER, 0));
        desc.display_or_module = pointer(SDL_PROP_WINDOW_X11_DISPLAY_POINTER);
    } else {
        desc.kind = KHAOZ_GPU_WINDOW_WAYLAND;
        desc.window = pointer(SDL_PROP_WINDOW_WAYLAND_SURFACE_POINTER);
        desc.display_or_module = pointer(SDL_PROP_WINDOW_WAYLAND_DISPLAY_POINTER);
    }
#endif
    require(desc.window != 0 && desc.display_or_module != 0, "SDL did not expose a complete window handle pair");
    return desc;
}
