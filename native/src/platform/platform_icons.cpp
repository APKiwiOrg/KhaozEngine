#include "platform_icons.hpp"

#include <algorithm>
#include <cstdint>
#include <cstdlib>
#include <memory>
#include <string_view>

namespace khaoz::platform {

const khaoz_platform_icon_image& closest_icon(std::span<const khaoz_platform_icon_image> images, int width,
                                              int height) {
    // GLFW selects the closest image area for each requested icon size.
    const int64_t area = static_cast<int64_t>(width) * height;
    return *std::ranges::min_element(images, {}, [area](const khaoz_platform_icon_image& image) {
        return std::abs(static_cast<int64_t>(image.width) * image.height - area);
    });
}

#ifndef _WIN32
bool WindowIcons::apply(SDL_Window* window, std::span<const khaoz_platform_icon_image> images) {
    if (std::string_view(SDL_GetCurrentVideoDriver()) != "x11")
        return true;

    const auto& image = closest_icon(images, 48, 48);
    const std::unique_ptr<SDL_Surface, decltype(&SDL_DestroySurface)> surface(
        SDL_CreateSurface(image.width, image.height, SDL_PIXELFORMAT_RGBA32), SDL_DestroySurface);
    if (surface == nullptr)
        return false;

    const auto bytes = std::span(image.rgba, image.byte_count);
    auto pixels = std::span(static_cast<uint8_t*>(surface->pixels),
                            static_cast<size_t>(surface->pitch) * static_cast<size_t>(image.height));
    const auto row_bytes = static_cast<size_t>(image.width) * 4;
    for (size_t row = 0; row < static_cast<size_t>(image.height); ++row)
        std::ranges::copy(bytes.subspan(row * row_bytes, row_bytes),
                          pixels.subspan(row * static_cast<size_t>(surface->pitch)).begin());
    return SDL_SetWindowIcon(window, surface.get());
}

void WindowIcons::detach(SDL_Window*) {}
void WindowIcons::restore_class_icon(SDL_Window*) {}
void WindowIcons::release_class_icon() {}
#endif

} // namespace khaoz::platform
