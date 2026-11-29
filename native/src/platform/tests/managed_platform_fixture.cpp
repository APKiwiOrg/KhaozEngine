#include "khaoz/khaoz_core.h"

#include <SDL3/SDL.h>

#include <memory>

extern "C" bool SDL_SetKeyboardFocus(SDL_Window* window);
extern "C" bool SDL_SendWindowEvent(SDL_Window* window, SDL_EventType type, int data1, int data2);

extern "C" {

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

KHAOZ_API int KHAOZ_CALL ke_platform_fixture_focus(SDL_WindowID id) {
    return SDL_SetKeyboardFocus(id == 0 ? nullptr : SDL_GetWindowFromID(id)) ? 1 : 0;
}

KHAOZ_API int KHAOZ_CALL ke_platform_fixture_minimized(SDL_WindowID id, int minimized) {
    return SDL_SendWindowEvent(SDL_GetWindowFromID(id),
                               minimized != 0 ? SDL_EVENT_WINDOW_MINIMIZED : SDL_EVENT_WINDOW_RESTORED, 0, 0)
               ? 1
               : 0;
}

KHAOZ_API int KHAOZ_CALL ke_platform_fixture_key(SDL_WindowID id, int scancode, int repeat) {
    SDL_Event event{};
    event.key.type = SDL_EVENT_KEY_DOWN;
    event.key.windowID = id;
    event.key.scancode = static_cast<SDL_Scancode>(scancode);
    event.key.repeat = repeat != 0;
    return SDL_PushEvent(&event) ? 1 : 0;
}

KHAOZ_API int KHAOZ_CALL ke_platform_fixture_text(SDL_WindowID id, int sample) {
    SDL_Event event{};
    event.text.type = SDL_EVENT_TEXT_INPUT;
    event.text.windowID = id;
    event.text.text = sample == 0 ? "discarded" : "\xc3\xa9\xf0\x9f\x8c\xbf";
    return SDL_PushEvent(&event) ? 1 : 0;
}

KHAOZ_API int KHAOZ_CALL ke_platform_fixture_pointer(SDL_WindowID id, int button, float x, float y, float dx,
                                                     float dy) {
    SDL_Event event{};
    if (button != 0) {
        event.button.type = SDL_EVENT_MOUSE_BUTTON_DOWN;
        event.button.windowID = id;
        event.button.button = SDL_BUTTON_LEFT;
        event.button.x = x;
        event.button.y = y;
    } else {
        event.motion.type = SDL_EVENT_MOUSE_MOTION;
        event.motion.windowID = id;
        event.motion.x = x;
        event.motion.y = y;
        event.motion.xrel = dx;
        event.motion.yrel = dy;
    }
    return SDL_PushEvent(&event) ? 1 : 0;
}

KHAOZ_API int KHAOZ_CALL ke_platform_fixture_wheel(SDL_WindowID id, int copies) {
    SDL_SetModState(SDL_KMOD_LCTRL);
    SDL_Event event{};
    event.wheel.type = SDL_EVENT_MOUSE_WHEEL;
    event.wheel.windowID = id;
    event.wheel.x = 0.25f;
    event.wheel.y = -0.75f;
    event.wheel.mouse_x = 14;
    event.wheel.mouse_y = 19;
    int count = 0;
    for (; count < copies; ++count) {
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

KHAOZ_API int KHAOZ_CALL ke_platform_fixture_set_pad(SDL_JoystickID id, int down, Sint16 value) {
    const std::unique_ptr<SDL_Joystick, decltype(&SDL_CloseJoystick)> pad(SDL_OpenJoystick(id), SDL_CloseJoystick);
    if (pad == nullptr)
        return 0;
    return SDL_SetJoystickVirtualButton(pad.get(), SDL_GAMEPAD_BUTTON_SOUTH, down != 0) &&
                   SDL_SetJoystickVirtualAxis(pad.get(), SDL_GAMEPAD_AXIS_LEFTY, value)
               ? 1
               : 0;
}

KHAOZ_API int KHAOZ_CALL ke_platform_fixture_detach_pad(SDL_JoystickID id) {
    return SDL_DetachVirtualJoystick(id) ? 1 : 0;
}
}
