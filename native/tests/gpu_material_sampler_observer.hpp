#pragma once

#include <vulkan/vulkan.h>

#include <array>
#include <cstddef>
#include <cstdint>
#include <map>
#include <span>
#include <utility>

namespace khaoz::gpu::test {

class material_sampler_observer {
  public:
    void created(VkSampler sampler, const VkSamplerCreateInfo& desc) {
        samplers_[sampler] = desc.anisotropyEnable == VK_TRUE ? desc.maxAnisotropy : 1.0F;
    }

    void update(std::span<const VkWriteDescriptorSet> writes) {
        for (const auto& write : writes) {
            if (write.dstBinding != 18 || write.descriptorType != VK_DESCRIPTOR_TYPE_SAMPLER ||
                write.descriptorCount == 0)
                continue;
            const auto sampler = samplers_.find(write.pImageInfo->sampler);
            sets_[write.dstSet] = sampler == samplers_.end() ? 0.0F : sampler->second;
        }
    }

    void release(std::span<const VkDescriptorSet> sets) {
        for (const auto set : sets)
            sets_.erase(set);
    }

    void bind(VkCommandBuffer command, VkDescriptorSet set) {
        const auto found = sets_.find(set);
        if (found == sets_.end())
            bound_.erase(command);
        else
            bound_[command] = found->second;
    }

    void draw(VkCommandBuffer command, uint32_t first_instance, uint32_t instance_count) {
        const auto found = bound_.find(command);
        if (found == bound_.end())
            return;
        for (std::size_t i = first_instance; i < receivers_.size() && i - first_instance < instance_count; ++i)
            receivers_[i] = found->second;
    }

    std::array<float, 2> take() {
        bound_.clear();
        return std::exchange(receivers_, {});
    }

  private:
    std::map<VkSampler, float> samplers_;
    std::map<VkDescriptorSet, float> sets_;
    std::map<VkCommandBuffer, float> bound_;
    std::array<float, 2> receivers_{};
};

} // namespace khaoz::gpu::test
