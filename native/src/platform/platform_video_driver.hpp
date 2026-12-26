#pragma once

#include <cstdint>

namespace khaoz::platform {

enum class FrameOffer : uint8_t { unknown, offered, missing };

// SDL's Wayland window has no title bar where the compositor draws none, and its X11 window has one there.
constexpr const char* video_driver_order(const char* chosen, FrameOffer offer) {
    return chosen == nullptr && offer == FrameOffer::missing ? "x11,wayland" : nullptr;
}

#ifdef __linux__
void prefer_a_framed_video_driver();
#endif

} // namespace khaoz::platform
