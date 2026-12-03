#pragma once

#include "resource_layout.hpp"
#include "shader_program.hpp"
#include "vertex_pipeline_input.hpp"

#include <optional>
#include <span>
#include <string>

namespace khaoz::vulkan {

using pipeline_set_layouts = std::vector<std::shared_ptr<const resource_layout>>;

class pipeline_layout {
  public:
    pipeline_layout(const VolkDeviceTable& api, VkDevice device, pipeline_set_layouts layouts,
                    std::span<const VkDescriptorSetLayout> handles);
    ~pipeline_layout();
    pipeline_layout(const pipeline_layout&) = delete;
    pipeline_layout& operator=(const pipeline_layout&) = delete;

    VkPipelineLayout handle{};
    const pipeline_set_layouts sets;

  private:
    const VolkDeviceTable& api_;
    VkDevice device_;
};

class pipeline_layout_cache {
  public:
    pipeline_layout_cache(const VolkDeviceTable& api, const VkDevice& device) : api_(api), device_(device) {}
    std::shared_ptr<const pipeline_layout> get_or_create(pipeline_set_layouts sets);
    void clear() noexcept;

  private:
    const VolkDeviceTable& api_;
    const VkDevice& device_;
    std::mutex mutex_;
    std::map<std::vector<VkDescriptorSetLayout>, std::shared_ptr<const pipeline_layout>> layouts_;
};

struct graphics_pipeline_outputs {
    std::vector<uint32_t> colors;
    std::optional<uint32_t> depth;
    std::vector<vertex_stream> vertex_streams;
    uint32_t sample_count{1};
};

struct pipeline_witness {
    std::string json;
    uint32_t compiler_flags_bytes{};
};

class graphics_pipeline {
  public:
    graphics_pipeline(const VolkDeviceTable& api, VkDevice device, std::shared_ptr<const pipeline_layout> layout,
                      VkPipelineCache cache, const VkGraphicsPipelineCreateInfo& desc,
                      graphics_pipeline_outputs output = {});
    ~graphics_pipeline();
    graphics_pipeline(const graphics_pipeline&) = delete;
    graphics_pipeline& operator=(const graphics_pipeline&) = delete;

    VkPipeline handle{};
    const std::shared_ptr<const pipeline_layout> layout;
    const graphics_pipeline_outputs outputs;
    pipeline_witness witness;
    const VkPipelineCreateFlags capture_flags;

  private:
    const VolkDeviceTable& api_;
    VkDevice device_;
};

class graphics_pipeline_compiler {
  public:
    graphics_pipeline_compiler(const VolkDeviceTable& api, const VkDevice& device) : api_(api), device_(device) {}
    std::shared_ptr<graphics_pipeline> compile(std::shared_ptr<const pipeline_layout> layout,
                                               const VkGraphicsPipelineCreateInfo& desc,
                                               graphics_pipeline_outputs outputs);
    void clear() noexcept;

  private:
    const VolkDeviceTable& api_;
    const VkDevice& device_;
    std::mutex mutex_;
    VkPipelineCache cache_{};
    bool attempted_cache_{};
};

class device;
void require_pipeline_set_count(const VkPhysicalDeviceLimits& limits, uint32_t count);
void require_pipeline_descriptor_limits(const VkPhysicalDeviceLimits& limits, const pipeline_set_layouts& sets,
                                        uint32_t color_outputs);
std::shared_ptr<graphics_pipeline> create_graphics_pipeline(device& owner, const shader_program& program,
                                                            pipeline_set_layouts sets,
                                                            const khaoz_gpu_graphics_pipeline_desc& desc);

} // namespace khaoz::vulkan
