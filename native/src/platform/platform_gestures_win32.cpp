#include "platform_gestures.hpp"

#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>

// commctrl.h and windowsx.h need the declarations windows.h provides, so they stay in a later block.
#include <commctrl.h>
#include <windowsx.h>

#include <bit>

namespace khaoz::platform {
namespace {

LRESULT CALLBACK wheel_subclass(HWND window, UINT message, WPARAM wparam, LPARAM lparam, UINT_PTR,
                                DWORD_PTR data) noexcept {
    auto& hook = *std::bit_cast<GestureHook*>(data);
    if (message == WM_MOUSEWHEEL || message == WM_MOUSEHWHEEL) {
        POINT point{GET_X_LPARAM(lparam), GET_Y_LPARAM(lparam)};
        if (ScreenToClient(window, &point) != 0) {
            const float delta = static_cast<float>(GET_WHEEL_DELTA_WPARAM(wparam)) / WHEEL_DELTA;
            const bool command = (GET_KEYSTATE_WPARAM(wparam) & MK_CONTROL) != 0;
            khaoz_platform_event sample{};
            sample.code = KHAOZ_PLATFORM_GESTURE_WHEEL;
            sample.gesture_source = command ? KHAOZ_PLATFORM_GESTURE_SOURCE_MODIFIER_WHEEL_COMPATIBILITY
                                            : KHAOZ_PLATFORM_GESTURE_SOURCE_UNKNOWN_WHEEL;
            sample.modifiers = command ? KHAOZ_PLATFORM_MOD_CONTROL : 0u;
            sample.x = static_cast<float>(point.x);
            sample.y = static_cast<float>(point.y);
            sample.dx = message == WM_MOUSEHWHEEL ? -delta : 0.0f;
            sample.dy = message == WM_MOUSEWHEEL ? delta : 0.0f;
            sample.scale_factor = 1.0f;
            hook.post(sample);
        }
    } else if (message == WM_NCDESTROY) {
        hook.detach();
    }
    return DefSubclassProc(window, message, wparam, lparam);
}

} // namespace

void GestureHook::install_os() {
    const auto hwnd = static_cast<HWND>(
        SDL_GetPointerProperty(SDL_GetWindowProperties(window_), SDL_PROP_WINDOW_WIN32_HWND_POINTER, nullptr));
    if (hwnd != nullptr && SetWindowSubclass(hwnd, wheel_subclass, 0, std::bit_cast<DWORD_PTR>(this)) != 0)
        hook_ = hwnd;
    else
        record_failure(KHAOZ_PLATFORM_GESTURE_FAILURE_INSTALL);
}

bool GestureHook::detach_os() {
    const auto hwnd = static_cast<HWND>(hook_);
    if (RemoveWindowSubclass(hwnd, wheel_subclass, 0) == 0)
        return false;
    hook_ = nullptr;
    return true;
}

} // namespace khaoz::platform
