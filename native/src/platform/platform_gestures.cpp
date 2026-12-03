#include "platform_gestures.hpp"

#include <array>
#include <bit>
#include <cmath>
#include <cstddef>
#include <utility>

namespace khaoz::platform {
namespace {

// SDL copies the entire event union. Inline samples survive queue flushes without external allocation.
struct GestureEvent {
    SDL_UserEvent header;
    khaoz_platform_event sample;
    std::array<std::byte, sizeof(SDL_Event) - sizeof(SDL_UserEvent) - sizeof(khaoz_platform_event)> padding;
};

float scale(int logical, int pixels) {
    return logical > 0 && pixels > 0 ? static_cast<float>(pixels) / static_cast<float>(logical) : 1.0f;
}

} // namespace

bool post_gesture(SDL_EventType type, SDL_WindowID window, const khaoz_platform_event& sample) {
    GestureEvent payload{};
    payload.header.type = static_cast<uint32_t>(type);
    payload.header.windowID = window;
    payload.sample = sample;
    auto event = std::bit_cast<SDL_Event>(payload);
    return SDL_PushEvent(&event);
}

khaoz_platform_event gesture_sample(const SDL_Event& event) { return std::bit_cast<GestureEvent>(event).sample; }

void GestureHook::install(SDL_Window* window, SDL_EventType event_type) {
    window_ = window;
    event_type_ = event_type;
    install_os();
}

void GestureHook::detach() {
    if (installed() && !detach_os())
        record_failure(KHAOZ_PLATFORM_GESTURE_FAILURE_REMOVE);
}

bool GestureHook::take_queue_loss() { return std::exchange(queue_loss_, false); }

void GestureHook::record_failure(khaoz_platform_gesture_failure failure) {
    if (failure_ == KHAOZ_PLATFORM_GESTURE_FAILURE_NONE)
        failure_ = failure;
}

void GestureHook::post(khaoz_platform_event sample) {
    if (!installed())
        return;
    if (!std::isfinite(sample.x) || !std::isfinite(sample.y) || !std::isfinite(sample.dx) ||
        !std::isfinite(sample.dy) || !std::isfinite(sample.scale_factor) || sample.scale_factor <= 0.0f)
        return;

    int width = 0;
    int height = 0;
    int pixel_width = 0;
    int pixel_height = 0;
    SDL_GetWindowSize(window_, &width, &height);
    SDL_GetWindowSizeInPixels(window_, &pixel_width, &pixel_height);
    sample.kind = KHAOZ_PLATFORM_EVENT_GESTURE;
    sample.pixel_scale_x = scale(width, pixel_width);
    sample.pixel_scale_y = scale(height, pixel_height);
    if (!post_gesture(event_type_, SDL_GetWindowID(window_), sample)) {
        queue_loss_ = true;
        record_failure(KHAOZ_PLATFORM_GESTURE_FAILURE_CALLBACK);
    }
}

#if !defined(__APPLE__) && !defined(_WIN32)
void GestureHook::install_os() {}
bool GestureHook::detach_os() { return true; }
#endif

} // namespace khaoz::platform
