#pragma once

#include "khaoz/khaoz_gpu.h"

#include <utility>

namespace khaoz::gpu {

struct shared_texture {
    khaoz_gpu_handle owner{};
    khaoz_gpu_handle id{};
};

// Keeps a texture usable after its own handle is destroyed. Closing the device still ends it.
class texture_hold {
  public:
    // A handle that names no texture is kept as it is.
    explicit texture_hold(khaoz_gpu_handle texture);
    texture_hold(texture_hold&& other) noexcept
        : texture_(other.texture_), second_(std::exchange(other.second_, shared_texture{})) {}
    texture_hold(const texture_hold&) = delete;
    texture_hold& operator=(const texture_hold&) = delete;
    ~texture_hold();

    // The texture's own handle while it is open, and the second one afterwards.
    [[nodiscard]] khaoz_gpu_handle handle() const noexcept;
    void abandon() noexcept { second_ = {}; }

  private:
    khaoz_gpu_handle texture_;
    shared_texture second_;
};

} // namespace khaoz::gpu
