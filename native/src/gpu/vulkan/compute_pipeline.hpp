#pragma once

#include "graphics_pipeline.hpp"

namespace khaoz::vulkan {

struct compute_program {
    shader_stage shader;
    std::vector<khaoz_gpu_shader_binding_v2> bindings;
};

class compute_pipeline {
  public:
    compute_pipeline(const VolkDeviceTable& api, VkDevice device, std::shared_ptr<const pipeline_layout> sets,
                     VkPipelineCache cache, const shader_stage& shader);
    ~compute_pipeline();
    compute_pipeline(const compute_pipeline&) = delete;
    compute_pipeline& operator=(const compute_pipeline&) = delete;

    VkPipeline handle{};
    const std::shared_ptr<const pipeline_layout> layout;

  private:
    const VolkDeviceTable& api_;
    VkDevice device_;
};

} // namespace khaoz::vulkan
