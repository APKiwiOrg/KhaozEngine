#include "graphics_pipeline.hpp"

#include <utility>

namespace khaoz::vulkan {

pipeline_layout::pipeline_layout(const VolkDeviceTable& api, VkDevice device, pipeline_set_layouts layouts,
                                 std::span<const VkDescriptorSetLayout> handles)
    : sets(std::move(layouts)), api_(api), device_(device) {
    auto desc = info<VkPipelineLayoutCreateInfo>(VK_STRUCTURE_TYPE_PIPELINE_LAYOUT_CREATE_INFO);
    desc.setLayoutCount = static_cast<uint32_t>(handles.size());
    desc.pSetLayouts = handles.data();
    check(api_.vkCreatePipelineLayout(device_, &desc, nullptr, &handle),
          {"vkCreatePipelineLayout", "Could not create the pipeline layout"}, KHAOZ_GPU_REASON_PIPELINE_LAYOUT);
}

pipeline_layout::~pipeline_layout() { api_.vkDestroyPipelineLayout(device_, handle, nullptr); }

std::shared_ptr<const pipeline_layout> pipeline_layout_cache::get_or_create(pipeline_set_layouts sets) {
    std::vector<VkDescriptorSetLayout> key;
    key.reserve(sets.size());
    for (const auto& set : sets)
        key.push_back(set->handle);

    std::lock_guard lock(mutex_);
    auto [position, inserted] = layouts_.try_emplace(std::move(key));
    if (inserted) {
        try {
            position->second = std::make_shared<pipeline_layout>(api_, device_, std::move(sets), position->first);
        } catch (...) {
            layouts_.erase(position);
            throw;
        }
    }
    return position->second;
}

void pipeline_layout_cache::clear() noexcept {
    std::lock_guard lock(mutex_);
    layouts_.clear();
}

graphics_pipeline::graphics_pipeline(const VolkDeviceTable& api, VkDevice device,
                                     std::shared_ptr<const pipeline_layout> shared_layout, VkPipelineCache cache,
                                     const VkGraphicsPipelineCreateInfo& desc, graphics_pipeline_outputs output)
    : layout(std::move(shared_layout)), outputs(std::move(output)), capture_flags(desc.flags), api_(api),
      device_(device) {
    const auto result = api_.vkCreateGraphicsPipelines(device_, cache, 1, &desc, nullptr, &handle);
    if (result != VK_SUCCESS && handle != VK_NULL_HANDLE)
        api_.vkDestroyPipeline(device_, handle, nullptr);
    check(result, {"vkCreateGraphicsPipelines", "Could not create the graphics pipeline"},
          KHAOZ_GPU_REASON_GRAPHICS_PIPELINE);
}

graphics_pipeline::~graphics_pipeline() { api_.vkDestroyPipeline(device_, handle, nullptr); }

std::shared_ptr<graphics_pipeline> graphics_pipeline_compiler::compile(std::shared_ptr<const pipeline_layout> layout,
                                                                       const VkGraphicsPipelineCreateInfo& desc,
                                                                       graphics_pipeline_outputs outputs) {
    if ((desc.flags & gpu::abi_u32(VK_PIPELINE_CREATE_CAPTURE_STATISTICS_BIT_KHR)) != 0)
        return std::make_shared<graphics_pipeline>(api_, device_, std::move(layout), VK_NULL_HANDLE, desc,
                                                   std::move(outputs));
    std::lock_guard lock(mutex_);
    if (!attempted_cache_) {
        const auto request = info<VkPipelineCacheCreateInfo>(VK_STRUCTURE_TYPE_PIPELINE_CACHE_CREATE_INFO);
        VkPipelineCache cache{};
        const auto result = api_.vkCreatePipelineCache(device_, &request, nullptr, &cache);
        if (result == VK_ERROR_DEVICE_LOST)
            check(result, {"vkCreatePipelineCache", "The GPU device was lost creating the pipeline cache"},
                  KHAOZ_GPU_REASON_DEVICE_LOST);
        if (result == VK_SUCCESS)
            cache_ = cache;
        attempted_cache_ = true;
    }
    return std::make_shared<graphics_pipeline>(api_, device_, std::move(layout), cache_, desc, std::move(outputs));
}

void graphics_pipeline_compiler::clear() noexcept {
    std::lock_guard lock(mutex_);
    if (cache_ != VK_NULL_HANDLE)
        api_.vkDestroyPipelineCache(device_, std::exchange(cache_, VK_NULL_HANDLE), nullptr);
}

} // namespace khaoz::vulkan
