#include "platform/platform_state.hpp"

#include <SDL3/SDL.h>

#include <memory>

extern "C" bool SDL_SetKeyboardFocus(SDL_Window* window);
extern "C" bool SDL_SendWindowEvent(SDL_Window* window, SDL_EventType type, int data1, int data2);

namespace {
struct KeySample {
    uint32_t window;
    int32_t scancode;
    int32_t repeat;
};

struct TextSample {
    uint32_t window;
    int32_t committed;
};

struct PointerSample {
    uint32_t window;
    int32_t button;
    float x;
    float y;
    float dx;
    float dy;
};

struct WheelSample {
    uint32_t window;
    int32_t copies;
};

struct BoundsSample {
    uint32_t window;
    int32_t x;
    int32_t y;
    int32_t width;
    int32_t height;
};

struct GestureSample {
    uint32_t window;
    uint32_t kind;
    uint32_t phase;
    uint32_t momentum;
    float dx;
    float dy;
    float scale;
};

struct PadSample {
    uint32_t id;
    int16_t left_y;
    uint16_t down;
};
} // namespace

extern "C" {

KHAOZ_API int KHAOZ_CALL ke_platform_fixture_gesture(const GestureSample* input) {
    khaoz_platform_event sample{};
    sample.kind = KHAOZ_PLATFORM_EVENT_GESTURE;
    sample.code = input->kind;
    sample.gesture_phase = input->phase;
    sample.gesture_source = KHAOZ_PLATFORM_GESTURE_SOURCE_MACOS_NATIVE;
    sample.modifiers = KHAOZ_PLATFORM_MOD_SUPER;
    sample.momentum = input->momentum;
    sample.x = 14.0f;
    sample.y = 19.0f;
    sample.dx = input->dx;
    sample.dy = input->dy;
    sample.pixel_scale_x = 2.0f;
    sample.pixel_scale_y = 1.5f;
    sample.scale_factor = input->scale;
    return khaoz::platform::post_gesture(khaoz::platform::runtime().gesture_type(), input->window, sample) ? 1 : 0;
}

KHAOZ_API uint32_t KHAOZ_CALL ke_platform_fixture_initialized() { return SDL_WasInit(0); }

KHAOZ_API SDL_WindowID KHAOZ_CALL ke_platform_fixture_window(const char* title) {
    int count = 0;
    const std::unique_ptr<SDL_Window*, decltype(&SDL_free)> windows(SDL_GetWindows(&count), SDL_free);
    if (windows != nullptr) {
        for (int i = 0; i < count; ++i) {
            auto* window = windows.get()[i];
            if (SDL_strcmp(title, SDL_GetWindowTitle(window)) == 0)
                return SDL_GetWindowID(window);
        }
    }
    return 0;
}

KHAOZ_API int KHAOZ_CALL ke_platform_fixture_visible(SDL_WindowID id) {
    auto* window = SDL_GetWindowFromID(id);
    return window != nullptr && (SDL_GetWindowFlags(window) & SDL_WINDOW_HIDDEN) == 0;
}

KHAOZ_API int KHAOZ_CALL ke_platform_fixture_focus(SDL_WindowID id) {
    return SDL_SetKeyboardFocus(id == 0 ? nullptr : SDL_GetWindowFromID(id)) ? 1 : 0;
}

KHAOZ_API int KHAOZ_CALL ke_platform_fixture_fullscreen(SDL_WindowID id, int fullscreen) {
    return SDL_SendWindowEvent(SDL_GetWindowFromID(id),
                               fullscreen != 0 ? SDL_EVENT_WINDOW_ENTER_FULLSCREEN : SDL_EVENT_WINDOW_LEAVE_FULLSCREEN,
                               0, 0)
               ? 1
               : 0;
}

KHAOZ_API int KHAOZ_CALL ke_platform_fixture_restore_bounds(const BoundsSample* sample) {
    SDL_Window* window = SDL_GetWindowFromID(sample->window);
    const bool moved = SDL_SendWindowEvent(window, SDL_EVENT_WINDOW_MOVED, sample->x, sample->y);
    const bool resized = SDL_SendWindowEvent(window, SDL_EVENT_WINDOW_RESIZED, sample->width, sample->height);
    return moved || resized ? 1 : 0;
}

KHAOZ_API int KHAOZ_CALL ke_platform_fixture_minimized(SDL_WindowID id, int minimized) {
    return SDL_SendWindowEvent(SDL_GetWindowFromID(id),
                               minimized != 0 ? SDL_EVENT_WINDOW_MINIMIZED : SDL_EVENT_WINDOW_RESTORED, 0, 0)
               ? 1
               : 0;
}

KHAOZ_API int KHAOZ_CALL ke_platform_fixture_lease(khaoz_platform_window* token, int held) {
    auto* window = khaoz::platform::runtime().find(token);
    if (window == nullptr || window->lease.held() == (held != 0))
        return 0;
    if (held != 0)
        return window->lease.acquire() ? 1 : 0;
    window->lease.release();
    return 1;
}

KHAOZ_API int KHAOZ_CALL ke_platform_fixture_key(const KeySample* sample) {
    SDL_Event event{};
    event.key.type = SDL_EVENT_KEY_DOWN;
    event.key.windowID = sample->window;
    event.key.scancode = static_cast<SDL_Scancode>(sample->scancode);
    event.key.repeat = sample->repeat != 0;
    return SDL_PushEvent(&event) ? 1 : 0;
}

KHAOZ_API int KHAOZ_CALL ke_platform_fixture_text(const TextSample* sample) {
    SDL_Event event{};
    event.text.type = SDL_EVENT_TEXT_INPUT;
    event.text.windowID = sample->window;
    event.text.text = sample->committed == 0 ? "discarded" : "\xc3\xa9\xf0\x9f\x8c\xbf";
    return SDL_PushEvent(&event) ? 1 : 0;
}

KHAOZ_API int KHAOZ_CALL ke_platform_fixture_pointer(const PointerSample* sample) {
    SDL_Event event{};
    if (sample->button != 0) {
        event.button.type = SDL_EVENT_MOUSE_BUTTON_DOWN;
        event.button.windowID = sample->window;
        event.button.button = SDL_BUTTON_LEFT;
        event.button.x = sample->x;
        event.button.y = sample->y;
    } else {
        event.motion.type = SDL_EVENT_MOUSE_MOTION;
        event.motion.windowID = sample->window;
        event.motion.x = sample->x;
        event.motion.y = sample->y;
        event.motion.xrel = sample->dx;
        event.motion.yrel = sample->dy;
    }
    return SDL_PushEvent(&event) ? 1 : 0;
}

KHAOZ_API int KHAOZ_CALL ke_platform_fixture_wheel(const WheelSample* sample) {
    SDL_SetModState(SDL_KMOD_LCTRL);
    SDL_Event event{};
    event.wheel.type = SDL_EVENT_MOUSE_WHEEL;
    event.wheel.windowID = sample->window;
    event.wheel.x = 0.25f;
    event.wheel.y = -0.75f;
    event.wheel.mouse_x = 14;
    event.wheel.mouse_y = 19;
    int count = 0;
    for (; count < sample->copies; ++count) {
        if (!SDL_PushEvent(&event))
            break;
    }
    SDL_SetModState(SDL_KMOD_NONE);
    return count;
}

KHAOZ_API SDL_JoystickID KHAOZ_CALL ke_platform_fixture_attach_pad() {
    SDL_VirtualJoystickDesc desc{};
    SDL_INIT_INTERFACE(&desc);
    desc.type = SDL_JOYSTICK_TYPE_GAMEPAD;
    desc.naxes = SDL_GAMEPAD_AXIS_COUNT;
    desc.nbuttons = SDL_GAMEPAD_BUTTON_COUNT;
    return SDL_AttachVirtualJoystick(&desc);
}

KHAOZ_API int KHAOZ_CALL ke_platform_fixture_set_pad(const PadSample* sample) {
    const std::unique_ptr<SDL_Joystick, decltype(&SDL_CloseJoystick)> pad(SDL_OpenJoystick(sample->id),
                                                                          SDL_CloseJoystick);
    if (pad == nullptr)
        return 0;
    return SDL_SetJoystickVirtualButton(pad.get(), SDL_GAMEPAD_BUTTON_SOUTH, sample->down != 0) &&
                   SDL_SetJoystickVirtualAxis(pad.get(), SDL_GAMEPAD_AXIS_LEFTY, sample->left_y)
               ? 1
               : 0;
}

KHAOZ_API int KHAOZ_CALL ke_platform_fixture_detach_pad(SDL_JoystickID id) {
    return SDL_DetachVirtualJoystick(id) ? 1 : 0;
}
}
