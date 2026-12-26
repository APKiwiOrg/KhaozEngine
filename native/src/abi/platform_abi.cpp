#include "khaoz/khaoz_platform.h"

#include "abi_guard.hpp"
#include "platform/platform_state.hpp"

#include <algorithm>
#include <limits>
#include <memory>
#include <mutex>
#include <span>
#include <string_view>
#include <utility>

namespace {
using khaoz::platform::OwnerCall;
using khaoz::platform::refuse;
using khaoz::platform::Runtime;
using khaoz::platform::sdl_failure;
using khaoz::platform::Window;

khaoz_status invalid(const char* message) {
    khaoz::abi::set_last_error(message);
    return KHAOZ_ERROR_INVALID_ARGUMENT;
}

template <class F> khaoz_status with_owner(khaoz_platform_result* result, F&& function, bool pre_window_probe = false) {
    if (result == nullptr)
        return invalid("A platform result is required");
    *result = {};
    return khaoz::abi::guard([&] {
        if (OwnerCall::active())
            return refuse(*result, KHAOZ_ERROR_FAULTED, KHAOZ_PLATFORM_REASON_OPERATION_IN_PROGRESS,
                          "A desktop platform operation is already active on this thread");
        const OwnerCall active;
        auto& runtime = khaoz::platform::runtime();
        std::unique_lock lock(runtime.mutex);
        if (!(pre_window_probe && runtime.empty()) && !runtime.on_owner())
            return refuse(*result, KHAOZ_ERROR_WRONG_OWNER, KHAOZ_PLATFORM_REASON_WRONG_OWNER,
                          "Desktop platform operations require the UI owner thread");
        return std::forward<F>(function)(runtime, *result, lock);
    });
}

template <class F>
khaoz_status with_runtime(khaoz_platform_result* result, F&& function, bool pre_window_probe = false) {
    return with_owner(
        result,
        [&](Runtime& runtime, khaoz_platform_result& detail, auto&) {
            return std::forward<F>(function)(runtime, detail);
        },
        pre_window_probe);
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
khaoz_status owner_window_operation(khaoz_platform_window* handle, khaoz_platform_result* result, F&& apply) {
    return with_owner(result, [&](Runtime& runtime, khaoz_platform_result& detail, auto& lock) {
        Window* window = runtime.find(handle);
        if (window == nullptr)
            return stale(detail);
        // OwnerCall keeps callbacks out of the ABI until SDL releases its borrow.
        lock.unlock();
        const auto status = std::forward<F>(apply)(*window, detail);
        // The next control can undo this change before the GPU reads it.
        window->lease.observe(window->native);
        return status;
    });
}

template <class F>
khaoz_status window_control(khaoz_platform_window* handle, khaoz_platform_result* result, F&& apply) {
    return owner_window_operation(handle, result, [&](Window& window, khaoz_platform_result& detail) -> khaoz_status {
        return std::forward<F>(apply)(window.native) ? KHAOZ_OK : sdl_failure(detail);
    });
}

template <class F>
khaoz_status with_gesture_status(khaoz_platform_window* window, khaoz_platform_gesture_status* status, F&& action) {
    if (status == nullptr)
        return invalid("A gesture status output is required");
    *status = {};
    return with_window(window, &status->result, [&](Runtime&, Window& live, khaoz_platform_result&) -> khaoz_status {
        std::forward<F>(action)(live.gestures);
        status->installed = live.gestures.installed() ? 1u : 0u;
        status->failure = live.gestures.failure();
        return KHAOZ_OK;
    });
}

bool valid_icon(const khaoz_platform_icon_image& image) {
    return image.rgba != nullptr && image.width > 0 && image.height > 0 &&
           uint64_t{4} * static_cast<uint32_t>(image.width) * static_cast<uint32_t>(image.height) == image.byte_count &&
           image.byte_count <= static_cast<uint32_t>(std::numeric_limits<int32_t>::max());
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
    return with_window(window, result, [](Runtime& runtime, Window& live, khaoz_platform_result& detail) {
        if (live.lease.held())
            return refuse(detail, KHAOZ_ERROR_FAULTED, KHAOZ_PLATFORM_REASON_WINDOW_LEASED,
                          "A GPU device still leases the window");
        runtime.destroy(live);
        return khaoz_status{KHAOZ_OK};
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
    return owner_window_operation(window, result, [=](Window& live, khaoz_platform_result& detail) {
        return khaoz::platform::show_window(live, activate != 0, detail);
    });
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
    return owner_window_operation(window, result, [=](Window& live, khaoz_platform_result& detail) -> khaoz_status {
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
    return owner_window_operation(window, result, khaoz::platform::minimize_window);
}

khaoz_status KHAOZ_CALL khaoz_platform_window_restore(khaoz_platform_window* window, khaoz_platform_result* result) {
    return owner_window_operation(window, result, khaoz::platform::restore_window);
}

khaoz_status KHAOZ_CALL khaoz_platform_window_set_bordered(khaoz_platform_window* window, uint32_t bordered,
                                                           khaoz_platform_result* result) {
    return owner_window_operation(window, result, [=](Window& live, khaoz_platform_result& detail) -> khaoz_status {
        if (!SDL_SetWindowBordered(live.native, bordered != 0))
            return sdl_failure(detail);
        // SDL reports no event for a border.
        khaoz::platform::runtime().update_display_sleep();
        return KHAOZ_OK;
    });
}

khaoz_status KHAOZ_CALL khaoz_platform_window_set_fullscreen(khaoz_platform_window* window, uint32_t fullscreen,
                                                             khaoz_platform_result* result) {
    return owner_window_operation(window, result, [=](Window& live, khaoz_platform_result& detail) {
        return khaoz::platform::set_fullscreen(live, fullscreen != 0, detail);
    });
}

khaoz_status KHAOZ_CALL khaoz_platform_window_set_capture(khaoz_platform_window* window, uint32_t captured,
                                                          khaoz_platform_result* result) {
    return with_window(window, result, [&](Runtime& runtime, Window& live, khaoz_platform_result& detail) {
        return runtime.set_capture(live, captured != 0, detail);
    });
}

khaoz_status KHAOZ_CALL khaoz_platform_window_gesture_status(khaoz_platform_window* window,
                                                             khaoz_platform_gesture_status* status) {
    return with_gesture_status(window, status, [](const auto&) {});
}

khaoz_status KHAOZ_CALL khaoz_platform_window_detach_gestures(khaoz_platform_window* window,
                                                              khaoz_platform_gesture_status* status) {
    return with_gesture_status(window, status, [](auto& hook) { hook.detach(); });
}

khaoz_status KHAOZ_CALL khaoz_platform_window_clipboard_read(khaoz_platform_window* window, char* text,
                                                             uint32_t capacity, uint32_t* required,
                                                             khaoz_platform_result* result) {
    if (required != nullptr)
        *required = 0;
    return with_window(window, result, [&](Runtime&, Window&, khaoz_platform_result& detail) -> khaoz_status {
        if (required == nullptr || (capacity != 0 && text == nullptr))
            return invalid("A clipboard count and writable buffer are required");
        SDL_ClearError();
        const std::unique_ptr<char, decltype(&SDL_free)> contents(SDL_GetClipboardText(), SDL_free);
        if (contents == nullptr || (*contents == '\0' && *SDL_GetError() != '\0'))
            return sdl_failure(detail);
        const auto bytes = std::string_view(contents.get()).size();
        if (bytes >= std::numeric_limits<uint32_t>::max())
            return refuse(detail, KHAOZ_ERROR_FAULTED, KHAOZ_PLATFORM_REASON_OVERFLOW, "Clipboard text is too large");
        *required = static_cast<uint32_t>(bytes + 1);
        if (capacity < *required)
            return refuse(detail, KHAOZ_ERROR_INSUFFICIENT_CAPACITY, KHAOZ_PLATFORM_REASON_CAPACITY,
                          "Clipboard buffer is too small");
        std::ranges::copy(std::span(contents.get(), *required), text);
        return KHAOZ_OK;
    });
}

khaoz_status KHAOZ_CALL khaoz_platform_window_clipboard_write(khaoz_platform_window* window, const char* text,
                                                              khaoz_platform_result* result) {
    return with_window(window, result, [&](Runtime&, Window&, khaoz_platform_result& detail) -> khaoz_status {
        if (text == nullptr)
            return invalid("UTF-8 clipboard text is required");
        return SDL_SetClipboardText(text) ? KHAOZ_OK : sdl_failure(detail);
    });
}

khaoz_status KHAOZ_CALL khaoz_platform_window_set_icon(khaoz_platform_window* window,
                                                       const khaoz_platform_icon_set* icons,
                                                       khaoz_platform_result* result) {
    return with_window(window, result, [&](Runtime&, Window& live, khaoz_platform_result& detail) -> khaoz_status {
        if (icons == nullptr || icons->size < sizeof(*icons) || icons->version != KHAOZ_PLATFORM_RECORD_VERSION ||
            (icons->image_count != 0 && icons->images == nullptr))
            return invalid("A supported window icon record is required");
        if (icons->image_count == 0)
            return KHAOZ_OK;
        const auto images = std::span(icons->images, icons->image_count);
        if (!std::ranges::all_of(images, valid_icon))
            return invalid("Each window icon must contain a tightly packed RGBA image");
        return live.icons.apply(live.native, images) ? KHAOZ_OK : sdl_failure(detail);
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

khaoz_status KHAOZ_CALL khaoz_platform_message_box_show(const char* title, const char* text,
                                                        khaoz_platform_result* result) {
    return with_owner(result, [&](Runtime&, khaoz_platform_result& detail, auto& lock) -> khaoz_status {
        if (title == nullptr || text == nullptr)
            return invalid("A UTF-8 message box title and text are required");
        // OwnerCall keeps callbacks out of the ABI while SDL runs the box.
        lock.unlock();
        return SDL_ShowSimpleMessageBox(SDL_MESSAGEBOX_ERROR, title, text, nullptr) ? KHAOZ_OK : sdl_failure(detail);
    });
}
