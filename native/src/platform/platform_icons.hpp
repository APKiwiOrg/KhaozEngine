#pragma once

#include "khaoz/khaoz_platform.h"

#include <SDL3/SDL.h>

#include <span>

namespace khaoz::platform {

const khaoz_platform_icon_image& closest_icon(std::span<const khaoz_platform_icon_image> images, int width, int height);

class WindowIcons {
  public:
    bool apply(SDL_Window* window, std::span<const khaoz_platform_icon_image> images);
    void detach(SDL_Window* window);
    static void restore_class_icon(SDL_Window* window);
    static void release_class_icon();

  private:
#ifdef _WIN32
    void* large_{};
    void* small_{};
#endif
};

} // namespace khaoz::platform
