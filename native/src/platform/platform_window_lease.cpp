#include "platform_window_lease.hpp"

#include <algorithm>
#include <cmath>

namespace khaoz::platform {

void WindowLease::observe(SDL_Window* window) {
    int width = 0;
    int height = 0;
    SDL_GetWindowSizeInPixels(window, &width, &height);
    const auto density = SDL_GetWindowPixelDensity(window);
    const bool shown = (SDL_GetWindowFlags(window) & (SDL_WINDOW_HIDDEN | SDL_WINDOW_MINIMIZED)) == 0;
    const Drawable current{
        .width = static_cast<uint32_t>(std::max(width, 0)),
        .height = static_cast<uint32_t>(std::max(height, 0)),
        .backing_scale = std::isfinite(density) && density > 0 ? double{density} : 1,
        .available = shown && width > 0 && height > 0,
    };
    if (current != drawable_) {
        drawable_ = current;
        changed_ = true;
    }
}

DrawableSnapshot WindowLease::snapshot(SDL_Window* window) {
    observe(window);
    if (std::exchange(changed_, false))
        ++sequence_;
    return {drawable_, sequence_};
}

} // namespace khaoz::platform
