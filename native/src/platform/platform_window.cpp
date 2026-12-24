#include "platform_state.hpp"

#include <algorithm>
#include <limits>
#include <memory>
#include <string_view>
#include <utility>

namespace khaoz::platform {
namespace {

khaoz_platform_rect rect(SDL_Rect bounds) { return {bounds.x, bounds.y, bounds.w, bounds.h}; }

float coordinates_per_point(float scale) {
    const std::string_view driver(SDL_GetCurrentVideoDriver());
    return driver == "windows" || driver == "x11" ? scale : 1.0f;
}

khaoz_status settle_fullscreen(Window& window, khaoz_platform_result& result) {
    const bool synced = SDL_SyncWindow(window.native);
    window.fullscreen_unsettled =
        fullscreen_unsettled_after_sync(window.fullscreen_unsettled, synced, SDL_GetCurrentVideoDriver());
    if (!synced)
        return refuse(result, KHAOZ_ERROR_FAULTED, KHAOZ_PLATFORM_REASON_FULLSCREEN_UNRESOLVED, SDL_GetError());
    if ((SDL_GetWindowFlags(window.native) & SDL_WINDOW_FULLSCREEN) == 0 &&
        !SDL_SetWindowFullscreenMode(window.native, nullptr))
        return sdl_failure(result);
    return KHAOZ_OK;
}

} // namespace

Window::Window(SDL_Window* native_window, khaoz_platform_window* token)
    : native(native_window), handle(token), focused((SDL_GetWindowFlags(native) & SDL_WINDOW_INPUT_FOCUS) != 0) {
    SDL_GetWindowSize(native, &logical_width_, &logical_height_);
    SDL_GetWindowSizeInPixels(native, &pixel_width_, &pixel_height_);
    seed_pointer();
}

void Window::seed_pointer() {
    if (!pointer_valid_ && !captured_ && SDL_GetMouseFocus() == native) {
        SDL_GetMouseState(&pointer_x_, &pointer_y_);
        pointer_valid_ = true;
    }
}

khaoz_platform_metrics Window::metrics() {
    seed_pointer();
    khaoz_platform_metrics result{};
    SDL_GetWindowPosition(native, &result.bounds.x, &result.bounds.y);
    SDL_GetWindowSize(native, &result.bounds.width, &result.bounds.height);
    const auto flags = SDL_GetWindowFlags(native);
    if ((flags & SDL_WINDOW_MINIMIZED) == 0) {
        SDL_GetWindowSizeInPixels(native, &result.drawable_width, &result.drawable_height);
    }
    const auto scale = SDL_GetWindowDisplayScale(native);
    result.content_scale_x = scale;
    result.content_scale_y = scale;
    result.display_id = SDL_GetDisplayForWindow(native);
    result.pointer_x = pointer_x_;
    result.pointer_y = pointer_y_;
    if (focused)
        result.flags |= KHAOZ_PLATFORM_WINDOW_FOCUSED;
    if ((flags & SDL_WINDOW_MINIMIZED) != 0)
        result.flags |= KHAOZ_PLATFORM_WINDOW_MINIMIZED;
    if ((flags & SDL_WINDOW_MAXIMIZED) != 0)
        result.flags |= KHAOZ_PLATFORM_WINDOW_MAXIMIZED;
    if ((flags & SDL_WINDOW_HIDDEN) == 0)
        result.flags |= KHAOZ_PLATFORM_WINDOW_VISIBLE;
    if ((flags & SDL_WINDOW_FULLSCREEN) != 0)
        result.flags |= KHAOZ_PLATFORM_WINDOW_FULLSCREEN;
    if (fullscreen_unsettled)
        result.flags |= KHAOZ_PLATFORM_WINDOW_FULLSCREEN_UNSETTLED;
    if (captured_)
        result.flags |= KHAOZ_PLATFORM_WINDOW_CAPTURED;
    result.flags |= KHAOZ_PLATFORM_WINDOW_TEXT_AVAILABLE;
    if (pointer_valid_)
        result.flags |= KHAOZ_PLATFORM_WINDOW_POINTER_VALID;
    if (close_requested_)
        result.flags |= KHAOZ_PLATFORM_WINDOW_CLOSE_REQUESTED;
    return result;
}

// SDL's X11 sync drops a request it timed out on, so a later success there says nothing about that request.
bool fullscreen_unsettled_after_sync(bool unsettled, bool synced, std::string_view driver) {
    return !synced || (unsettled && driver == "x11");
}

khaoz_status show_window(Window& window, bool activate, khaoz_platform_result& result) {
    if (!SDL_SetHintWithPriority(SDL_HINT_WINDOW_ACTIVATE_WHEN_SHOWN, activate ? "1" : "0", SDL_HINT_OVERRIDE))
        return sdl_failure(result);
    const auto deferred_flags = SDL_WINDOW_HIDDEN | SDL_WINDOW_FULLSCREEN;
    const bool deferred_fullscreen = (SDL_GetWindowFlags(window.native) & deferred_flags) == deferred_flags;
    if (!SDL_ShowWindow(window.native))
        return sdl_failure(result);
    // SDL submits a hidden fullscreen request when it shows the window.
    return deferred_fullscreen ? settle_fullscreen(window, result) : KHAOZ_OK;
}

khaoz_status minimize_window(Window& window, khaoz_platform_result& result) {
    if (!SDL_MinimizeWindow(window.native))
        return sdl_failure(result);
    window.minimize_pending = (SDL_GetWindowFlags(window.native) & SDL_WINDOW_MINIMIZED) == 0;
    return KHAOZ_OK;
}

khaoz_status restore_window(Window& window, khaoz_platform_result& result) {
    SDL_Window* native = window.native;
    // SDL's Cocoa restore leaves nothing to wait for, and its sync would run until a minimize has been animated.
    const bool waits = std::string_view(SDL_GetCurrentVideoDriver()) != "cocoa";
    const bool minimizing = std::exchange(window.minimize_pending, false);
    if (minimizing && waits)
        SDL_SyncWindow(native);
    const auto state = SDL_GetWindowFlags(native) & (SDL_WINDOW_MAXIMIZED | SDL_WINDOW_MINIMIZED);
    // SDL's Windows and X11 drivers activate the window even when it has nothing to restore.
    if (state == 0 && (waits || !minimizing))
        return KHAOZ_OK;
    if (!SDL_RestoreWindow(native))
        return sdl_failure(result);

    // SDL's X11 sync forgets a restore it timed out on, and SDL then drops the next size instead of holding it.
    if (waits && !SDL_SyncWindow(native) && (state & SDL_GetWindowFlags(native) & SDL_WINDOW_MAXIMIZED) != 0)
        SDL_RestoreWindow(native);
    return KHAOZ_OK;
}

khaoz_status set_fullscreen(Window& window, bool enabled, khaoz_platform_result& result) {
    SDL_Window* native = window.native;
    if (enabled) {
        const auto id = SDL_GetDisplayForWindow(native);
        const auto* desktop = SDL_GetDesktopDisplayMode(id);
        SDL_DisplayMode mode{};
        if (desktop == nullptr ||
            !SDL_GetClosestFullscreenDisplayMode(id, desktop->w, desktop->h, desktop->refresh_rate, true, &mode) ||
            !SDL_SetWindowFullscreenMode(native, &mode))
            return sdl_failure(result);
    }
    if (!SDL_SetWindowFullscreen(native, enabled)) {
        const auto status = sdl_failure(result);
        if (enabled && (SDL_GetWindowFlags(native) & SDL_WINDOW_FULLSCREEN) == 0)
            SDL_SetWindowFullscreenMode(native, nullptr);
        return status;
    }

    // Geometry depends on the compositor's accepted fullscreen state.
    if ((SDL_GetWindowFlags(native) & SDL_WINDOW_HIDDEN) == 0) {
        const auto status = settle_fullscreen(window, result);
        if (status != KHAOZ_OK)
            return status;
        if (((SDL_GetWindowFlags(native) & SDL_WINDOW_FULLSCREEN) != 0) != enabled)
            return refuse(result, KHAOZ_ERROR_FAULTED, KHAOZ_PLATFORM_REASON_OPERATION_FAILED,
                          "The window manager declined the fullscreen transition");
        return KHAOZ_OK;
    }
    return enabled || SDL_SetWindowFullscreenMode(native, nullptr) ? KHAOZ_OK : sdl_failure(result);
}

khaoz_status displays(uint32_t* ids, uint32_t capacity, uint32_t& required, khaoz_platform_result& result) {
    int count = 0;
    const std::unique_ptr<SDL_DisplayID, decltype(&SDL_free)> list(SDL_GetDisplays(&count), SDL_free);
    if (list == nullptr)
        return sdl_failure(result);
    required = static_cast<uint32_t>(count);
    if (required > capacity)
        return refuse(result, KHAOZ_ERROR_INSUFFICIENT_CAPACITY, KHAOZ_PLATFORM_REASON_CAPACITY,
                      "Display ID buffer is too small");
    if (count != 0)
        std::copy_n(list.get(), count, ids);
    return KHAOZ_OK;
}

khaoz_status display(uint32_t id, char* name, uint32_t capacity, khaoz_platform_display& result) {
    if (id == 0)
        id = SDL_GetPrimaryDisplay();
    const char* title = SDL_GetDisplayName(id);
    SDL_Rect bounds{};
    if (title == nullptr || !SDL_GetDisplayBounds(id, &bounds))
        return refuse(result.result, KHAOZ_ERROR_UNSUPPORTED, KHAOZ_PLATFORM_REASON_NO_DISPLAY, SDL_GetError());

    SDL_Rect usable{};
    if (!SDL_GetDisplayUsableBounds(id, &usable))
        usable = bounds;
    const auto* mode = SDL_GetCurrentDisplayMode(id);
    result.display_id = id;
    result.bounds = rect(bounds);
    result.usable_bounds = rect(usable);
    result.content_scale = SDL_GetDisplayContentScale(id);
    result.coordinates_per_point = coordinates_per_point(result.content_scale);
    result.refresh_hz = mode == nullptr ? 0.0f : mode->refresh_rate;

    const std::string_view title_bytes(title);
    if (title_bytes.size() >= std::numeric_limits<uint32_t>::max())
        return refuse(result.result, KHAOZ_ERROR_FAULTED, KHAOZ_PLATFORM_REASON_OPERATION_FAILED,
                      "Display name exceeds the ABI size limit");
    result.name_bytes = static_cast<uint32_t>(title_bytes.size());
    if (capacity <= result.name_bytes)
        return refuse(result.result, KHAOZ_ERROR_INSUFFICIENT_CAPACITY, KHAOZ_PLATFORM_REASON_CAPACITY,
                      "Display name buffer is too small");
    std::ranges::copy(title_bytes, name);
    name[result.name_bytes] = '\0';
    return KHAOZ_OK;
}

} // namespace khaoz::platform
