#pragma once

#include "khaoz/khaoz_platform.h"

#include <SDL3/SDL.h>

namespace khaoz::platform {

bool post_gesture(SDL_EventType type, SDL_WindowID window, const khaoz_platform_event& sample);
khaoz_platform_event gesture_sample(const SDL_Event& event);

class GestureHook {
  public:
    void install(SDL_Window* window, SDL_EventType event_type);
    void detach();
    bool installed() const { return hook_ != nullptr; }
    khaoz_platform_gesture_failure failure() const { return failure_; }
    bool take_queue_loss();
    void post(khaoz_platform_event sample);
    void record_failure(khaoz_platform_gesture_failure failure);

  private:
    void install_os();
    bool detach_os();
    SDL_Window* window_{};
    SDL_EventType event_type_{SDL_EVENT_FIRST};
    void* hook_{};
    khaoz_platform_gesture_failure failure_{KHAOZ_PLATFORM_GESTURE_FAILURE_NONE};
    bool queue_loss_{};
};

} // namespace khaoz::platform
