#include "platform_state.hpp"

#include <bit>

namespace khaoz::platform {

khaoz_status native_handles(SDL_Window* window, khaoz_platform_native_handles& handles) {
    const auto props = SDL_GetWindowProperties(window);
    if (props == 0)
        return sdl_failure(handles.result);

    if (auto* cocoa = SDL_GetPointerProperty(props, SDL_PROP_WINDOW_COCOA_WINDOW_POINTER, nullptr)) {
        handles.kind = KHAOZ_PLATFORM_WINDOW_KIND_COCOA;
        handles.window = cocoa;
        return KHAOZ_OK;
    }
    if (auto* win32 = SDL_GetPointerProperty(props, SDL_PROP_WINDOW_WIN32_HWND_POINTER, nullptr)) {
        handles.kind = KHAOZ_PLATFORM_WINDOW_KIND_WIN32;
        handles.window = win32;
        return KHAOZ_OK;
    }
    if (auto* x11 = SDL_GetPointerProperty(props, SDL_PROP_WINDOW_X11_DISPLAY_POINTER, nullptr)) {
        const auto id = SDL_GetNumberProperty(props, SDL_PROP_WINDOW_X11_WINDOW_NUMBER, 0);
        if (id != 0) {
            handles.kind = KHAOZ_PLATFORM_WINDOW_KIND_X11;
            handles.window = std::bit_cast<void*>(static_cast<uintptr_t>(id));
            handles.display = x11;
            return KHAOZ_OK;
        }
    }
    if (auto* wayland = SDL_GetPointerProperty(props, SDL_PROP_WINDOW_WAYLAND_DISPLAY_POINTER, nullptr)) {
        if (auto* surface = SDL_GetPointerProperty(props, SDL_PROP_WINDOW_WAYLAND_SURFACE_POINTER, nullptr)) {
            handles.kind = KHAOZ_PLATFORM_WINDOW_KIND_WAYLAND;
            handles.window = surface;
            handles.display = wayland;
            return KHAOZ_OK;
        }
    }
    return refuse(handles.result, KHAOZ_ERROR_UNSUPPORTED, KHAOZ_PLATFORM_REASON_NO_NATIVE_HANDLES,
                  "The video driver has no presentation handles");
}

} // namespace khaoz::platform
