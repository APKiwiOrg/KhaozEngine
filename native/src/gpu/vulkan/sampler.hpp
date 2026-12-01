#pragma once

#include "vulkan.hpp"

namespace khaoz::vulkan {

class device;

class sampler {
  public:
    sampler(const device& owner, const khaoz_gpu_sampler_desc& request);
    ~sampler();
    sampler(const sampler&) = delete;
    sampler& operator=(const sampler&) = delete;

    VkSampler handle{};

  private:
    const device& owner_;
};

} // namespace khaoz::vulkan
