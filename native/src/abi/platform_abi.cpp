#include "khaoz/khaoz_platform.h"

#include "abi_guard.hpp"
#include "platform/platform_state.hpp"

#include <utility>

namespace {
using khaoz::platform::refuse;
using khaoz::platform::Runtime;
using khaoz::platform::sdl_failure;
using khaoz::platform::Window;

khaoz_status invalid(const char* message) {
    khaoz::abi::set_last_error(message);
    return KHAOZ_ERROR_INVALID_ARGUMENT;
}

template <class F>
khaoz_status with_runtime(khaoz_platform_result* result, F&& function, bool pre_window_probe = false) {
    if (result == nullptr)
        return invalid("A platform result is required");
    *result = {};
    return khaoz::abi::guard([&] {
        auto& runtime = khaoz::platform::runtime();
        const std::lock_guard lock(runtime.mutex);
        if (!(pre_window_probe && runtime.empty()) && !runtime.on_owner())
            return refuse(*result, KHAOZ_ERROR_WRONG_OWNER, KHAOZ_PLATFORM_REASON_WRONG_OWNER,
                          "Desktop platform operations require the UI owner thread");
        return std::forward<F>(function)(runtime, *result);
    });
}

khaoz_status stale(khaoz_platform_result& result) {
    return refuse(result, KHAOZ_ERROR_STALE_HANDLE, KHAOZ_PLATFORM_REASON_STALE_HANDLE, "Window handle is stale");
}

template <class F>
khaoz_status with_window(khaoz_platform_window* handle, khaoz_platform_result* result, F&& function) {
    return with_runtime(result, [&](Runtime& runtime, khaoz_platform_result& detail) {
        Window* window = runtime.find(handle);
        return window == nullptr ? stale(detail) : std::forward<F>(function)(runtime, *window, detail);
    });
}

template <class F>
khaoz_status window_control(khaoz_platform_window* handle, khaoz_platform_result* result, F&& apply) {
    return with_window(handle, result, [&](Runtime&, Window& window, khaoz_platform_result& detail) -> khaoz_status {
        return std::forward<F>(apply)(window.native) ? KHAOZ_OK : sdl_failure(detail);
    });
}

} // namespace

khaoz_status KHAOZ_CALL khaoz_platform_window_create(const khaoz_platform_window_settings* settings,
                                                     khaoz_platform_window** window, khaoz_platform_result* result) {
    if (window != nullptr)
        *window = nullptr;
    return with_runtime(result, [&](Runtime& runtime, khaoz_platform_result& detail) {
        if (window == nullptr || settings == nullptr || settings->size < sizeof(*settings) ||
            settings->version != KHAOZ_PLATFORM_RECORD_VERSION || settings->title == nullptr || settings->width <= 0 ||
            settings->height <= 0)
            return invalid("Valid platform window settings and output are required");
        return runtime.create(*settings, *window, detail);
    });
}

khaoz_status KHAOZ_CALL khaoz_platform_window_destroy(khaoz_platform_window* window, khaoz_platform_result* result) {
    return with_window(window, result, [](Runtime& runtime, Window& live, khaoz_platform_result&) -> khaoz_status {
        runtime.destroy(live);
        return KHAOZ_OK;
    });
}

khaoz_status KHAOZ_CALL khaoz_platform_pump(khaoz_platform_result* result) {
    return with_runtime(result, [](Runtime& runtime, khaoz_platform_result& detail) { return runtime.pump(detail); });
}

khaoz_status KHAOZ_CALL khaoz_platform_window_poll(khaoz_platform_window* window,
                                                   const khaoz_platform_poll_request* request,
                                                   khaoz_platform_poll_result* result) {
    if (result == nullptr)
        return invalid("A poll result is required");
    *result = {};
    return with_window(window, &result->result, [&](Runtime& runtime, Window& live, khaoz_platform_result&) {
        if (request == nullptr || request->size < sizeof(*request) ||
            request->version != KHAOZ_PLATFORM_RECORD_VERSION ||
            (request->event_capacity != 0 && request->events == nullptr) ||
            (request->gamepad_capacity != 0 && request->gamepads == nullptr) ||
            (request->text_capacity != 0 && request->text == nullptr))
            return invalid("A supported poll record with writable buffers is required");
        return runtime.poll(live, *request, *result);
    });
}

khaoz_status KHAOZ_CALL khaoz_platform_window_metrics(khaoz_platform_window* window, khaoz_platform_metrics* metrics,
                                                      khaoz_platform_result* result) {
    if (metrics != nullptr)
        *metrics = {};
    return with_window(window, result, [&](Runtime&, Window& live, khaoz_platform_result&) -> khaoz_status {
        if (metrics == nullptr)
            return invalid("Window metrics output is required");
        *metrics = live.metrics();
        return KHAOZ_OK;
    });
}

khaoz_status KHAOZ_CALL khaoz_platform_window_native_handles(khaoz_platform_window* window,
                                                             khaoz_platform_native_handles* handles) {
    if (handles == nullptr)
        return invalid("Native window handles output is required");
    *handles = {};
    return with_window(window, &handles->result, [&](Runtime&, Window& live, khaoz_platform_result&) {
        return khaoz::platform::native_handles(live.native, *handles);
    });
}

khaoz_status KHAOZ_CALL khaoz_platform_window_show(khaoz_platform_window* window, uint32_t activate,
                                                   khaoz_platform_result* result) {
    return window_control(window, result,
                          [=](SDL_Window* native) { return khaoz::platform::show_window(native, activate != 0); });
}

khaoz_status KHAOZ_CALL khaoz_platform_window_hide(khaoz_platform_window* window, khaoz_platform_result* result) {
    return window_control(window, result, SDL_HideWindow);
}

khaoz_status KHAOZ_CALL khaoz_platform_window_set_position(khaoz_platform_window* window, int32_t x, int32_t y,
                                                           khaoz_platform_result* result) {
    return window_control(window, result, [=](SDL_Window* native) { return SDL_SetWindowPosition(native, x, y); });
}

khaoz_status KHAOZ_CALL khaoz_platform_window_set_size(khaoz_platform_window* window, int32_t width, int32_t height,
                                                       khaoz_platform_result* result) {
    return with_window(window, result, [&](Runtime&, Window& live, khaoz_platform_result& detail) -> khaoz_status {
        if (width <= 0 || height <= 0)
            return invalid("Window dimensions must be positive");
        return SDL_SetWindowSize(live.native, width, height) ? KHAOZ_OK : sdl_failure(detail);
    });
}

khaoz_status KHAOZ_CALL khaoz_platform_window_set_title(khaoz_platform_window* window, const char* title,
                                                        khaoz_platform_result* result) {
    return with_window(window, result, [&](Runtime&, Window& live, khaoz_platform_result& detail) -> khaoz_status {
        if (title == nullptr)
            return invalid("A UTF-8 window title is required");
        return SDL_SetWindowTitle(live.native, title) ? KHAOZ_OK : sdl_failure(detail);
    });
}

khaoz_status KHAOZ_CALL khaoz_platform_window_focus(khaoz_platform_window* window, khaoz_platform_result* result) {
    return window_control(window, result, SDL_RaiseWindow);
}

khaoz_status KHAOZ_CALL khaoz_platform_window_minimize(khaoz_platform_window* window, khaoz_platform_result* result) {
    return window_control(window, result, SDL_MinimizeWindow);
}

khaoz_status KHAOZ_CALL khaoz_platform_window_restore(khaoz_platform_window* window, khaoz_platform_result* result) {
    return window_control(window, result, SDL_RestoreWindow);
}

khaoz_status KHAOZ_CALL khaoz_platform_window_set_bordered(khaoz_platform_window* window, uint32_t bordered,
                                                           khaoz_platform_result* result) {
    return window_control(window, result,
                          [=](SDL_Window* native) { return SDL_SetWindowBordered(native, bordered != 0); });
}

khaoz_status KHAOZ_CALL khaoz_platform_window_set_fullscreen(khaoz_platform_window* window, uint32_t fullscreen,
                                                             khaoz_platform_result* result) {
    return window_control(window, result,
                          [=](SDL_Window* native) { return khaoz::platform::set_fullscreen(native, fullscreen != 0); });
}

khaoz_status KHAOZ_CALL khaoz_platform_window_set_capture(khaoz_platform_window* window, uint32_t captured,
                                                          khaoz_platform_result* result) {
    return with_window(window, result, [&](Runtime& runtime, Window& live, khaoz_platform_result& detail) {
        return runtime.set_capture(live, captured != 0, detail);
    });
}

khaoz_status KHAOZ_CALL khaoz_platform_window_displays(khaoz_platform_window* window, uint32_t* display_ids,
                                                       uint32_t capacity, uint32_t* required,
                                                       khaoz_platform_result* result) {
    if (required != nullptr)
        *required = 0;
    return with_window(window, result, [&](Runtime&, Window&, khaoz_platform_result& detail) {
        if (required == nullptr || (capacity != 0 && display_ids == nullptr))
            return invalid("Display counts and writable buffers are required");
        return khaoz::platform::displays(display_ids, capacity, *required, detail);
    });
}

khaoz_status KHAOZ_CALL khaoz_platform_window_display(khaoz_platform_window* window, uint32_t display_id, char* name,
                                                      uint32_t capacity, khaoz_platform_display* display) {
    if (display == nullptr)
        return invalid("A display result is required");
    *display = {};
    return with_runtime(
        &display->result,
        [&](Runtime& runtime, khaoz_platform_result& detail) -> khaoz_status {
            if (capacity != 0 && name == nullptr)
                return invalid("A writable UTF-8 display name buffer is required");
            if (window == nullptr && runtime.empty() && display_id == 0)
                return KHAOZ_OK;
            if (runtime.find(window) == nullptr)
                return stale(detail);
            return khaoz::platform::display(display_id, name, capacity, *display);
        },
        window == nullptr && display_id == 0);
}
