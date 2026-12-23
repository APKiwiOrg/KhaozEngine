#include "platform_state.hpp"

#include <algorithm>
#include <utility>

namespace khaoz::platform {
namespace {

uint32_t key_id(SDL_Scancode key) {
    if (key >= SDL_SCANCODE_A && key <= SDL_SCANCODE_Z)
        return KHAOZ_PLATFORM_KEY_A + static_cast<uint32_t>(key - SDL_SCANCODE_A);
    if (key >= SDL_SCANCODE_1 && key <= SDL_SCANCODE_9)
        return KHAOZ_PLATFORM_KEY_D1 + static_cast<uint32_t>(key - SDL_SCANCODE_1);
    if (key >= SDL_SCANCODE_F1 && key <= SDL_SCANCODE_F12)
        return KHAOZ_PLATFORM_KEY_F1 + static_cast<uint32_t>(key - SDL_SCANCODE_F1);
    if (key >= SDL_SCANCODE_KP_1 && key <= SDL_SCANCODE_KP_9)
        return KHAOZ_PLATFORM_KEY_KEYPAD_1 + static_cast<uint32_t>(key - SDL_SCANCODE_KP_1);

    switch (key) {
    case SDL_SCANCODE_0:
        return KHAOZ_PLATFORM_KEY_D0;
    case SDL_SCANCODE_UP:
        return KHAOZ_PLATFORM_KEY_UP;
    case SDL_SCANCODE_DOWN:
        return KHAOZ_PLATFORM_KEY_DOWN;
    case SDL_SCANCODE_LEFT:
        return KHAOZ_PLATFORM_KEY_LEFT;
    case SDL_SCANCODE_RIGHT:
        return KHAOZ_PLATFORM_KEY_RIGHT;
    case SDL_SCANCODE_SPACE:
        return KHAOZ_PLATFORM_KEY_SPACE;
    case SDL_SCANCODE_RETURN:
    case SDL_SCANCODE_KP_ENTER:
        return KHAOZ_PLATFORM_KEY_ENTER;
    case SDL_SCANCODE_ESCAPE:
        return KHAOZ_PLATFORM_KEY_ESCAPE;
    case SDL_SCANCODE_TAB:
        return KHAOZ_PLATFORM_KEY_TAB;
    case SDL_SCANCODE_BACKSPACE:
        return KHAOZ_PLATFORM_KEY_BACKSPACE;
    case SDL_SCANCODE_DELETE:
        return KHAOZ_PLATFORM_KEY_DELETE;
    case SDL_SCANCODE_INSERT:
        return KHAOZ_PLATFORM_KEY_INSERT;
    case SDL_SCANCODE_HOME:
        return KHAOZ_PLATFORM_KEY_HOME;
    case SDL_SCANCODE_END:
        return KHAOZ_PLATFORM_KEY_END;
    case SDL_SCANCODE_PAGEUP:
        return KHAOZ_PLATFORM_KEY_PAGE_UP;
    case SDL_SCANCODE_PAGEDOWN:
        return KHAOZ_PLATFORM_KEY_PAGE_DOWN;
    case SDL_SCANCODE_LSHIFT:
        return KHAOZ_PLATFORM_KEY_LEFT_SHIFT;
    case SDL_SCANCODE_RSHIFT:
        return KHAOZ_PLATFORM_KEY_RIGHT_SHIFT;
    case SDL_SCANCODE_LCTRL:
        return KHAOZ_PLATFORM_KEY_LEFT_CONTROL;
    case SDL_SCANCODE_RCTRL:
        return KHAOZ_PLATFORM_KEY_RIGHT_CONTROL;
    case SDL_SCANCODE_LALT:
        return KHAOZ_PLATFORM_KEY_LEFT_ALT;
    case SDL_SCANCODE_RALT:
        return KHAOZ_PLATFORM_KEY_RIGHT_ALT;
    case SDL_SCANCODE_LGUI:
        return KHAOZ_PLATFORM_KEY_LEFT_SUPER;
    case SDL_SCANCODE_RGUI:
        return KHAOZ_PLATFORM_KEY_RIGHT_SUPER;
    case SDL_SCANCODE_MINUS:
        return KHAOZ_PLATFORM_KEY_MINUS;
    case SDL_SCANCODE_EQUALS:
        return KHAOZ_PLATFORM_KEY_EQUALS;
    case SDL_SCANCODE_LEFTBRACKET:
        return KHAOZ_PLATFORM_KEY_LEFT_BRACKET;
    case SDL_SCANCODE_RIGHTBRACKET:
        return KHAOZ_PLATFORM_KEY_RIGHT_BRACKET;
    case SDL_SCANCODE_BACKSLASH:
        return KHAOZ_PLATFORM_KEY_BACKSLASH;
    case SDL_SCANCODE_SEMICOLON:
        return KHAOZ_PLATFORM_KEY_SEMICOLON;
    case SDL_SCANCODE_APOSTROPHE:
        return KHAOZ_PLATFORM_KEY_APOSTROPHE;
    case SDL_SCANCODE_COMMA:
        return KHAOZ_PLATFORM_KEY_COMMA;
    case SDL_SCANCODE_PERIOD:
        return KHAOZ_PLATFORM_KEY_PERIOD;
    case SDL_SCANCODE_SLASH:
        return KHAOZ_PLATFORM_KEY_SLASH;
    case SDL_SCANCODE_GRAVE:
        return KHAOZ_PLATFORM_KEY_GRAVE;
    case SDL_SCANCODE_KP_0:
        return KHAOZ_PLATFORM_KEY_KEYPAD_0;
    case SDL_SCANCODE_KP_PERIOD:
    case SDL_SCANCODE_KP_DECIMAL:
        return KHAOZ_PLATFORM_KEY_KEYPAD_DECIMAL;
    case SDL_SCANCODE_KP_PLUS:
        return KHAOZ_PLATFORM_KEY_KEYPAD_ADD;
    case SDL_SCANCODE_KP_MINUS:
        return KHAOZ_PLATFORM_KEY_KEYPAD_SUBTRACT;
    case SDL_SCANCODE_KP_MULTIPLY:
        return KHAOZ_PLATFORM_KEY_KEYPAD_MULTIPLY;
    case SDL_SCANCODE_KP_DIVIDE:
        return KHAOZ_PLATFORM_KEY_KEYPAD_DIVIDE;
    case SDL_SCANCODE_KP_EQUALS:
    case SDL_SCANCODE_KP_EQUALSAS400:
        return KHAOZ_PLATFORM_KEY_KEYPAD_EQUAL;
    default:
        return KHAOZ_PLATFORM_KEY_NONE;
    }
}

uint32_t key_event(const SDL_KeyboardEvent& key) {
    if (key.type == SDL_EVENT_KEY_UP)
        return KHAOZ_PLATFORM_EVENT_KEY_UP;
    return key.repeat ? KHAOZ_PLATFORM_EVENT_KEY_REPEAT : KHAOZ_PLATFORM_EVENT_KEY_DOWN;
}

float pixel_scale(int logical, int pixels) {
    return logical > 0 && pixels > 0 ? static_cast<float>(pixels) / static_cast<float>(logical) : 1.0f;
}

float touch_place(float share, int size) {
    return std::clamp(share * static_cast<float>(size), 0.0f, static_cast<float>(std::max(size - 1, 0)));
}

} // namespace

uint32_t modifiers(SDL_Keymod value) {
    uint32_t result = 0;
    if ((value & SDL_KMOD_SHIFT) != 0)
        result |= KHAOZ_PLATFORM_MOD_SHIFT;
    if ((value & SDL_KMOD_CTRL) != 0)
        result |= KHAOZ_PLATFORM_MOD_CONTROL;
    if ((value & SDL_KMOD_ALT) != 0)
        result |= KHAOZ_PLATFORM_MOD_ALT;
    if ((value & SDL_KMOD_GUI) != 0)
        result |= KHAOZ_PLATFORM_MOD_SUPER;
    return result;
}

khaoz_platform_event Window::pointer_event(khaoz_platform_event_kind kind, uint32_t event_modifiers) const {
    khaoz_platform_event event{};
    event.kind = kind;
    event.modifiers = event_modifiers;
    event.x = pointer_x_;
    event.y = pointer_y_;
    event.pixel_scale_x = pixel_scale(logical_width_, pixel_width_);
    event.pixel_scale_y = pixel_scale(logical_height_, pixel_height_);
    return event;
}

void Window::place_pointer(SDL_FPoint place) {
    if (captured_)
        return;
    pointer_x_ = place.x;
    pointer_y_ = place.y;
    pointer_valid_ = true;
}

void Window::press(uint32_t button, bool down, uint32_t event_modifiers) {
    auto event = pointer_event(down ? KHAOZ_PLATFORM_EVENT_MOUSE_DOWN : KHAOZ_PLATFORM_EVENT_MOUSE_UP, event_modifiers);
    event.code = button;
    if (focused || !down)
        enqueue(event);
}

void Window::touch(const SDL_TouchFingerEvent& event, uint32_t event_modifiers) {
    // SDL can report a mouse, a trackpad or a pen as fingers too, next to the pointer events they already give.
    if (event.touchID == SDL_MOUSE_TOUCHID || event.touchID == SDL_PEN_TOUCHID)
        return;
    const bool down = event.type == SDL_EVENT_FINGER_DOWN;
    const bool moved = event.type == SDL_EVENT_FINGER_MOTION;
    const SDL_FPoint place{touch_place(event.x, logical_width_), touch_place(event.y, logical_height_)};
    if (down) {
        if (finger_)
            return;
        finger_ = Finger{event.touchID, event.fingerID, place};
    } else if (!finger_ || finger_->touch != event.touchID || finger_->id != event.fingerID) {
        return;
    }
    const auto previous = std::exchange(finger_->place, place);
    if (!down && !moved)
        finger_.reset();

    place_pointer(place);
    if (!captured_ && (down || moved)) {
        auto motion = pointer_event(KHAOZ_PLATFORM_EVENT_MOUSE_MOVE, event_modifiers);
        motion.dx = place.x - previous.x;
        motion.dy = place.y - previous.y;
        enqueue(motion);
    }
    if (!moved)
        press(0, down, event_modifiers);
}

void Window::capture_changed(bool enabled, uint32_t event_modifiers) {
    captured_ = enabled;
    auto event = pointer_event(KHAOZ_PLATFORM_EVENT_CAPTURE, event_modifiers);
    event.code = enabled ? 1u : 0u;
    enqueue(event);
}

bool Window::set_capture(bool enabled) {
    if (enabled == captured_)
        return true;
    if (enabled && !focused)
        return SDL_SetError("Pointer capture requires a focused window");
    seed_pointer();
    if (!PostedInput::set_relative_mode(native, enabled))
        return false;
    capture_changed(enabled, modifiers(SDL_GetModState()));
    return true;
}

void Window::close_requested() {
    close_requested_ = true;
    khaoz_platform_event event{};
    event.kind = KHAOZ_PLATFORM_EVENT_CLOSE;
    enqueue(event);
}

void Window::route(const SDL_Event& event, uint32_t event_modifiers) {
    switch (event.type) {
    case SDL_EVENT_WINDOW_FOCUS_GAINED:
    case SDL_EVENT_WINDOW_FOCUS_LOST: {
        focused = event.type == SDL_EVENT_WINDOW_FOCUS_GAINED;
        khaoz_platform_event focus{};
        focus.kind = KHAOZ_PLATFORM_EVENT_FOCUS;
        focus.code = focused ? 1u : 0u;
        focus.modifiers = event_modifiers;
        enqueue(focus);
        if (!focused)
            finger_.reset();
        if (!focused && captured_ && PostedInput::set_relative_mode(native, false))
            capture_changed(false, event_modifiers);
        break;
    }
    case SDL_EVENT_WINDOW_CLOSE_REQUESTED:
        close_requested();
        break;
    case SDL_EVENT_WINDOW_RESIZED:
        logical_width_ = event.window.data1;
        logical_height_ = event.window.data2;
        break;
    case SDL_EVENT_WINDOW_PIXEL_SIZE_CHANGED:
        pixel_width_ = event.window.data1;
        pixel_height_ = event.window.data2;
        break;
    case SDL_EVENT_WINDOW_MINIMIZED:
        minimize_pending = false;
        break;
    case SDL_EVENT_WINDOW_RESTORED:
    case SDL_EVENT_WINDOW_EXPOSED:
        lease.renew();
        break;
    case SDL_EVENT_KEY_DOWN:
    case SDL_EVENT_KEY_UP: {
        const auto code = key_id(event.key.scancode);
        if (code == KHAOZ_PLATFORM_KEY_NONE || (!focused && !event.key.repeat && event.type != SDL_EVENT_KEY_UP))
            break;
        khaoz_platform_event key{};
        key.kind = key_event(event.key);
        key.code = code;
        key.modifiers = event_modifiers;
        enqueue(key);
        break;
    }
    case SDL_EVENT_TEXT_INPUT: {
        if (!focused || event.text.text == nullptr || event.text.text[0] == '\0')
            break;
        khaoz_platform_event text{};
        text.kind = KHAOZ_PLATFORM_EVENT_TEXT;
        text.modifiers = event_modifiers;
        enqueue(text, event.text.text);
        break;
    }
    case SDL_EVENT_MOUSE_MOTION: {
        if (event.motion.which == SDL_TOUCH_MOUSEID)
            break;
        place_pointer({event.motion.x, event.motion.y});
        auto motion = pointer_event(KHAOZ_PLATFORM_EVENT_MOUSE_MOVE, event_modifiers);
        motion.dx = event.motion.xrel;
        motion.dy = event.motion.yrel;
        enqueue(motion);
        break;
    }
    case SDL_EVENT_MOUSE_BUTTON_DOWN:
    case SDL_EVENT_MOUSE_BUTTON_UP: {
        if (event.button.which == SDL_TOUCH_MOUSEID || event.button.button < SDL_BUTTON_LEFT ||
            event.button.button > SDL_BUTTON_X2)
            break;
        place_pointer({event.button.x, event.button.y});
        press(static_cast<uint32_t>(event.button.button - SDL_BUTTON_LEFT), event.type == SDL_EVENT_MOUSE_BUTTON_DOWN,
              event_modifiers);
        break;
    }
    case SDL_EVENT_FINGER_DOWN:
    case SDL_EVENT_FINGER_MOTION:
    case SDL_EVENT_FINGER_UP:
    case SDL_EVENT_FINGER_CANCELED:
        touch(event.tfinger, event_modifiers);
        break;
    case SDL_EVENT_MOUSE_WHEEL: {
        if (event.wheel.which == SDL_TOUCH_MOUSEID)
            break;
        auto wheel = pointer_event(KHAOZ_PLATFORM_EVENT_WHEEL, event_modifiers);
        wheel.code = gestures.installed() ? KHAOZ_PLATFORM_WHEEL_NATIVE_GESTURE : KHAOZ_PLATFORM_WHEEL_FALLBACK_GESTURE;
        // SDL deltas already follow the OS scroll direction, and FLIPPED only reports that they oppose the device.
        // GLFW and both gesture hooks count leftward scroll as positive, where SDL counts rightward.
        wheel.dx = -event.wheel.x;
        wheel.dy = event.wheel.y;
        if (!captured_) {
            wheel.x = event.wheel.mouse_x;
            wheel.y = event.wheel.mouse_y;
        }
        enqueue(wheel);
        break;
    }
    default:
        break;
    }
}

void Window::route_gesture(const khaoz_platform_event& event) {
    if (focused && !captured_)
        enqueue(event);
}

} // namespace khaoz::platform
