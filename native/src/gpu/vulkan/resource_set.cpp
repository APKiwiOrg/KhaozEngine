#include "resource_set.hpp"

#include "device.hpp"
#include "sampler.hpp"
#include "texture.hpp"

#include <utility>

namespace khaoz::vulkan {

resource_set::resource_set(device& owner, std::shared_ptr<const resource_layout> set_layout,
                           std::vector<descriptor_resource> bindings)
    : layout(std::move(set_layout)), resources(std::move(bindings)), pools_(owner.descriptors) {
    std::vector<VkDescriptorBufferInfo> buffers(resources.size());
    std::vector<VkDescriptorImageInfo> images(resources.size());
    std::vector<VkWriteDescriptorSet> writes(resources.size());
    for (size_t i = 0; i < resources.size(); ++i) {
        auto& write = writes[i];
        write.sType = VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET;
        write.dstBinding = static_cast<uint32_t>(i);
        write.descriptorCount = 1;
        write.descriptorType = layout->bindings[i].type;
        if (const auto* buffer = std::get_if<bound_buffer>(&resources[i])) {
            buffers[i] = {buffer->target->handle, buffer->offset, buffer->size};
            write.pBufferInfo = &buffers[i];
        } else if (const auto* texture = std::get_if<std::shared_ptr<khaoz::vulkan::texture>>(&resources[i])) {
            images[i].imageView = (*texture)->sampled_view;
            images[i].imageLayout = (*texture)->resting;
            write.pImageInfo = &images[i];
        } else {
            images[i].sampler = std::get<std::shared_ptr<sampler>>(resources[i])->handle;
            write.pImageInfo = &images[i];
        }
    }

    allocation_ = pools_.allocate(*layout);
    for (auto& write : writes)
        write.dstSet = allocation_.set;
    if (!writes.empty())
        owner.api.vkUpdateDescriptorSets(owner.handle, static_cast<uint32_t>(writes.size()), writes.data(), 0, nullptr);
}

resource_set::~resource_set() { pools_.free(allocation_, layout->counts); }

} // namespace khaoz::vulkan
