#pragma once

#include <SDL3/SDL.h>

#include <cstdint>
#include <utility>

namespace khaoz::platform {

struct Drawable {
    uint32_t width{};
    uint32_t height{};
    double backing_scale{1};
    bool available{};

    bool operator==(const Drawable&) const = default;
};

struct DrawableSnapshot {
    Drawable drawable;
    uint64_t sequence;
};

// Belongs to the owner thread, which reads it for the GPU outside the runtime mutex.
class WindowLease {
  public:
    bool held() const noexcept { return held_; }
    bool acquire() noexcept { return !std::exchange(held_, true); }
    void release() noexcept { held_ = false; }

    void observe(SDL_Window* window);
    // Restore and expose can leave every observed value unchanged.
    void renew() noexcept { changed_ = true; }
    DrawableSnapshot snapshot(SDL_Window* window);

  private:
    Drawable drawable_;
    uint64_t sequence_{};
    bool changed_{};
    bool held_{};
};

} // namespace khaoz::platform
