#include "platform_state.hpp"
#include "platform_video_driver.hpp"

#include "abi/last_error.hpp"

#define SDL_MAIN_HANDLED
#include <SDL3/SDL_main.h>

#include <algorithm>
#include <array>
#include <atomic>
#include <bit>
#include <limits>

#ifdef __APPLE__
#include <pthread.h>
#endif

namespace khaoz::platform {
namespace {

uint64_t thread_token() {
    static std::atomic<uint64_t> next{1};
    thread_local const auto token = next.fetch_add(1, std::memory_order_relaxed);
    return token;
}

struct QuitSdl {
    ~QuitSdl() {
        if (pending)
            SDL_Quit();
    }

    bool pending;
};

struct DestroyUnregisteredWindow {
    ~DestroyUnregisteredWindow() {
        if (window != nullptr)
            SDL_DestroyWindow(window);
    }

    SDL_Window* window;
};

bool SDLCALL enable_text_on_focus(void*, SDL_Event* event) noexcept {
    if (event->type != SDL_EVENT_WINDOW_FOCUS_GAINED || !SDL_IsMainThread())
        return true;
    auto* window = SDL_GetWindowFromID(event->window.windowID);
    // Cocoa has one field editor for the process, so hidden window creation must leave it on the focused window.
    if (window != nullptr && !SDL_TextInputActive(window))
        SDL_StartTextInput(window);
    return true;
}

SDL_WindowID target_window(const SDL_Event& event) {
    if (event.type >= SDL_EVENT_WINDOW_FIRST && event.type <= SDL_EVENT_WINDOW_LAST)
        return event.window.windowID;
    switch (event.type) {
    case SDL_EVENT_KEY_DOWN:
    case SDL_EVENT_KEY_UP:
        return event.key.windowID;
    case SDL_EVENT_TEXT_INPUT:
        return event.text.windowID;
    case SDL_EVENT_MOUSE_MOTION:
        return event.motion.windowID;
    case SDL_EVENT_MOUSE_BUTTON_DOWN:
    case SDL_EVENT_MOUSE_BUTTON_UP:
        return event.button.windowID;
    case SDL_EVENT_MOUSE_WHEEL:
        return event.wheel.windowID;
    case SDL_EVENT_FINGER_DOWN:
    case SDL_EVENT_FINGER_MOTION:
    case SDL_EVENT_FINGER_UP:
    case SDL_EVENT_FINGER_CANCELED:
        return event.tfinger.windowID;
    default:
        return 0;
    }
}

} // namespace

khaoz_status refuse(khaoz_platform_result& result, khaoz_status_code status, khaoz_platform_reason reason,
                    const char* message) {
    result.reason = reason;
    abi::set_last_error(message);
    return status;
}

khaoz_status sdl_failure(khaoz_platform_result& result) {
    return refuse(result, KHAOZ_ERROR_FAULTED, KHAOZ_PLATFORM_REASON_OPERATION_FAILED, SDL_GetError());
}

Runtime& runtime() {
    static Runtime platform;
    return platform;
}

bool Runtime::on_owner() const {
#ifdef __APPLE__
    if (pthread_main_np() == 0)
        return false;
#endif
    return owner_ == 0 || owner_ == thread_token();
}

bool Runtime::empty() const { return windows_.empty(); }

Window* Runtime::find(khaoz_platform_window* handle) {
    const auto found = std::ranges::find_if(windows_, [=](const auto& entry) { return entry.second.handle == handle; });
    return found == windows_.end() ? nullptr : &found->second;
}

khaoz_status Runtime::create(const khaoz_platform_window_settings& settings, khaoz_platform_window*& handle,
                             khaoz_platform_result& result) {
    if (next_handle_ == std::numeric_limits<uintptr_t>::max())
        return refuse(result, KHAOZ_ERROR_INTERNAL, KHAOZ_PLATFORM_REASON_OPERATION_FAILED, "Window handles exhausted");

    const bool first = empty();
    QuitSdl rollback{first};
    if (first) {
        SDL_SetMainReady();
#ifdef __APPLE__
        if (!SDL_SetHintWithPriority(SDL_HINT_MAC_PRESS_AND_HOLD, "0", SDL_HINT_OVERRIDE) ||
            !SDL_SetHintWithPriority(SDL_HINT_MAC_SCROLL_MOMENTUM, "1", SDL_HINT_OVERRIDE))
            return sdl_failure(result);
#endif
        // SDL's default borderless Win32 style has a caption and a sizing frame, which leaves the taskbar above it.
        if (!SDL_SetHintWithPriority("SDL_BORDERLESS_WINDOWED_STYLE", "0", SDL_HINT_OVERRIDE) ||
            !SDL_SetHintWithPriority("SDL_BORDERLESS_RESIZABLE_STYLE", "0", SDL_HINT_OVERRIDE))
            return sdl_failure(result);
        if (!SDL_SetHintWithPriority(SDL_HINT_VIDEO_ALLOW_SCREENSAVER, "1", SDL_HINT_OVERRIDE))
            return sdl_failure(result);
        // The mouse events SDL makes from a touch lose the release when the mouse leaves, so the host reads the
        // fingers.
        if (!SDL_SetHintWithPriority(SDL_HINT_TOUCH_MOUSE_EVENTS, "0", SDL_HINT_OVERRIDE))
            return sdl_failure(result);
#ifdef __linux__
        prefer_a_framed_video_driver();
#endif
        if (!SDL_Init(SDL_INIT_VIDEO))
            return refuse(result, KHAOZ_ERROR_UNSUPPORTED, KHAOZ_PLATFORM_REASON_NO_VIDEO_DRIVER, SDL_GetError());
#ifdef __APPLE__
        if (SDL_strcmp(SDL_GetCurrentVideoDriver(), "cocoa") == 0)
            configure_cocoa_input_preferences();
#endif
        if (SDL_GetPrimaryDisplay() == 0)
            return refuse(result, KHAOZ_ERROR_UNSUPPORTED, KHAOZ_PLATFORM_REASON_NO_DISPLAY, SDL_GetError());
        if (!SDL_SetHintWithPriority(SDL_HINT_JOYSTICK_ALLOW_BACKGROUND_EVENTS, "1", SDL_HINT_OVERRIDE) ||
            !SDL_InitSubSystem(SDL_INIT_GAMEPAD) || !posted_input_.install() ||
            !SDL_AddEventWatch(enable_text_on_focus, nullptr))
            return sdl_failure(result);
    }

    DestroyUnregisteredWindow window{
        SDL_CreateWindow(settings.title, settings.width, settings.height,
                         SDL_WINDOW_HIDDEN | SDL_WINDOW_RESIZABLE | SDL_WINDOW_HIGH_PIXEL_DENSITY)};
    if (window.window == nullptr)
        return sdl_failure(result);

    const auto id = SDL_GetWindowID(window.window);
    // The opaque, non-reused token crosses the ABI as a pointer and is never dereferenced.
    auto* token = std::bit_cast<khaoz_platform_window*>(next_handle_);
    const auto [it, inserted] = windows_.try_emplace(id, window.window, token);
    if (!inserted)
        return refuse(result, KHAOZ_ERROR_INTERNAL, KHAOZ_PLATFORM_REASON_OPERATION_FAILED, "Duplicate live window ID");

    it->second.gestures.install(window.window, gesture_type());
    window.window = nullptr;
    ++next_handle_;
    if (first)
        owner_ = thread_token();
    handle = it->second.handle;
    rollback.pending = false;
    return KHAOZ_OK;
}

void Runtime::destroy(Window& window) {
    auto* native = window.native;
    const auto id = SDL_GetWindowID(native);
    if (SDL_GetKeyboardFocus() == native)
        SDL_StopTextInput(native);
    window.gestures.detach();
    window.icons.detach(native);
    if (windows_.size() == 1)
        WindowIcons::restore_class_icon(native);
    SDL_DestroyWindow(native);
    windows_.erase(id);
    if (empty()) {
        gamepads_.clear();
        SDL_Quit();
        WindowIcons::release_class_icon();
    } else {
        update_display_sleep();
    }
}

void Runtime::update_display_sleep() const {
    const bool fullscreen = std::ranges::any_of(windows_, [](const auto& entry) {
        const auto flags = SDL_GetWindowFlags(entry.second.native);
        // Borderless fullscreen is only an undecorated window to SDL.
        return (flags & (SDL_WINDOW_FULLSCREEN | SDL_WINDOW_BORDERLESS)) != 0 &&
               (flags & (SDL_WINDOW_HIDDEN | SDL_WINDOW_MINIMIZED)) == 0;
    });
    // A desktop without a screen saver service refuses both calls, and the window works without it.
    static_cast<void>(fullscreen ? SDL_DisableScreenSaver() : SDL_EnableScreenSaver());
}

void Runtime::route(SDL_Event& event) {
    switch (event.type) {
    case SDL_EVENT_GAMEPAD_ADDED:
        gamepads_.connect(event.gdevice.which);
        return;
    case SDL_EVENT_GAMEPAD_REMOVED:
        gamepads_.disconnect(event.gdevice.which);
        return;
    case SDL_EVENT_QUIT:
        for (auto& [id, window] : windows_)
            window.close_requested();
        return;
    default:
        break;
    }

    if (event.type == static_cast<uint32_t>(gesture_type())) {
        const auto found = windows_.find(event.user.windowID);
        if (found != windows_.end())
            found->second.route_gesture(gesture_sample(event));
        return;
    }

    const auto event_modifiers = posted_input_.restore(event);
    const auto found = windows_.find(target_window(event));
    if (found != windows_.end())
        found->second.route(event, event_modifiers);
    if (event.type >= SDL_EVENT_WINDOW_FIRST && event.type <= SDL_EVENT_WINDOW_LAST)
        update_display_sleep();
}

void Runtime::lose_input() {
    for (auto& [id, window] : windows_)
        window.lose_input();
}

bool Runtime::drain_events() try {
    int remaining = SDL_PeepEvents(nullptr, 0, SDL_PEEKEVENT, SDL_EVENT_FIRST, SDL_EVENT_LAST);
    if (remaining < 0) {
        lose_input();
        return false;
    }
    std::array<SDL_Event, 32> events{};
    while (remaining > 0) {
        const auto limit = std::min(remaining, static_cast<int>(events.size()));
        const auto count = SDL_PeepEvents(events.data(), limit, SDL_GETEVENT, SDL_EVENT_FIRST, SDL_EVENT_LAST);
        if (count < 0) {
            lose_input();
            return false;
        }
        if (count == 0)
            break;
        for (int i = 0; i < count; ++i)
            route(events.at(static_cast<size_t>(i)));
        remaining -= count;
    }
    for (auto& [id, window] : windows_) {
        if (window.gestures.take_queue_loss())
            window.lose_input();
    }
    return true;
} catch (...) {
    lose_input();
    throw;
}

khaoz_status Runtime::set_capture(Window& window, bool enabled, khaoz_platform_result& result) {
    return drain_events() && window.set_capture(enabled) ? KHAOZ_OK : sdl_failure(result);
}

khaoz_status Runtime::pump(khaoz_platform_result& result) try {
    if (empty())
        return KHAOZ_OK;

    SDL_PumpEvents();
    if (!drain_events())
        return sdl_failure(result);
    gamepads_.sample();
    return KHAOZ_OK;
} catch (...) {
    lose_input();
    throw;
}

khaoz_status Runtime::poll(Window& window, const khaoz_platform_poll_request& request,
                           khaoz_platform_poll_result& result) {
    if (request.batch_id != 0)
        return window.poll(request, result, gamepads_.snapshot(), 0);
    if (next_batch_ == std::numeric_limits<uint64_t>::max())
        return refuse(result.result, KHAOZ_ERROR_INTERNAL, KHAOZ_PLATFORM_REASON_OPERATION_FAILED,
                      "Window batch IDs exhausted");
    return window.poll(request, result, gamepads_.snapshot(), next_batch_++);
}

} // namespace khaoz::platform
