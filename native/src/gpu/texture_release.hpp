#pragma once

#include "khaoz/khaoz_gpu.h"

#include <memory>

namespace khaoz::gpu {

class texture_release_listener {
  public:
    virtual ~texture_release_listener() = default;
    virtual void texture_released(khaoz_gpu_handle texture) noexcept = 0;
};

struct texture_release_target {
    khaoz_gpu_handle owner;
    khaoz_gpu_handle texture;
};

void listen_for_texture_releases(khaoz_gpu_handle owner, const std::shared_ptr<texture_release_listener>& listener);
[[nodiscard]] bool tracked_texture_release(texture_release_target target);
void notify_texture_release(texture_release_target target) noexcept;

} // namespace khaoz::gpu
