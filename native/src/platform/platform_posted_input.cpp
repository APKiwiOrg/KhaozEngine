#include "platform_state.hpp"

#include <utility>

namespace khaoz::platform {
namespace {

thread_local bool changing_relative_mode{};

struct RelativeModeChange {
    const bool previous = std::exchange(changing_relative_mode, true);
    ~RelativeModeChange() { changing_relative_mode = previous; }
};

} // namespace

bool PostedInput::install() {
    if (motion_type_ == SDL_EVENT_FIRST) {
        const auto type = SDL_RegisterEvents(2);
        if (type == 0)
            return SDL_SetError("Cannot reserve platform input events");
        motion_type_ = static_cast<SDL_EventType>(type);
        gesture_type_ = static_cast<SDL_EventType>(type + 1);
    }
    SDL_SetEventFilter(stamp, this);
    return true;
}

bool PostedInput::set_relative_mode(SDL_Window* window, bool enabled) {
    const RelativeModeChange change;
    return SDL_SetWindowRelativeMouseMode(window, enabled);
}

bool SDLCALL PostedInput::stamp(void* userdata, SDL_Event* event) noexcept {
    switch (event->type) {
    case SDL_EVENT_MOUSE_MOTION:
        // Keep earlier motion, and leave SDL's in-call cursor restore visible to its motion flush.
        if (!changing_relative_mode)
            event->motion.type = static_cast<const PostedInput*>(userdata)->motion_type_;
        event->motion.reserved = modifiers(SDL_GetModState());
        break;
    case SDL_EVENT_MOUSE_BUTTON_DOWN:
    case SDL_EVENT_MOUSE_BUTTON_UP:
        event->button.reserved = modifiers(SDL_GetModState());
        break;
    case SDL_EVENT_MOUSE_WHEEL:
        event->wheel.reserved = modifiers(SDL_GetModState());
        break;
    case SDL_EVENT_FINGER_DOWN:
    case SDL_EVENT_FINGER_MOTION:
    case SDL_EVENT_FINGER_UP:
    case SDL_EVENT_FINGER_CANCELED:
        event->tfinger.reserved = modifiers(SDL_GetModState());
        break;
    case SDL_EVENT_WINDOW_FOCUS_GAINED:
    case SDL_EVENT_WINDOW_FOCUS_LOST:
        event->window.reserved = modifiers(SDL_GetModState());
        break;
    case SDL_EVENT_TEXT_INPUT:
        event->text.reserved = modifiers(SDL_GetModState());
        break;
    default:
        break;
    }
    return true;
}

uint32_t PostedInput::restore(SDL_Event& event) const {
    if (event.type == static_cast<uint32_t>(motion_type_))
        event.motion.type = SDL_EVENT_MOUSE_MOTION;
    switch (event.type) {
    case SDL_EVENT_KEY_DOWN:
    case SDL_EVENT_KEY_UP:
        return modifiers(event.key.mod);
    case SDL_EVENT_MOUSE_MOTION:
        return event.motion.reserved;
    case SDL_EVENT_MOUSE_BUTTON_DOWN:
    case SDL_EVENT_MOUSE_BUTTON_UP:
        return event.button.reserved;
    case SDL_EVENT_MOUSE_WHEEL:
        return event.wheel.reserved;
    case SDL_EVENT_FINGER_DOWN:
    case SDL_EVENT_FINGER_MOTION:
    case SDL_EVENT_FINGER_UP:
    case SDL_EVENT_FINGER_CANCELED:
        return event.tfinger.reserved;
    case SDL_EVENT_WINDOW_FOCUS_GAINED:
    case SDL_EVENT_WINDOW_FOCUS_LOST:
        return event.window.reserved;
    case SDL_EVENT_TEXT_INPUT:
        return event.text.reserved;
    default:
        return 0;
    }
}

} // namespace khaoz::platform
