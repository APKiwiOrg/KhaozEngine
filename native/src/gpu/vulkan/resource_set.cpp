#include "resource_set.hpp"

#include "device.hpp"
#include "sampler.hpp"
#include "texture.hpp"

#include <utility>

namespace khaoz::vulkan {

resource_set::resource_set(device& owner, std::shared_ptr<const resource_layout> set_layout,
                           std::vector<descriptor_resource> bindings)
    : layout(std::move(set_layout)), resources(std::move(bindings)), owner_(owner) {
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
            const auto offset = write.descriptorType == VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER_DYNAMIC ? 0u : buffer->offset;
            buffers[i] = {buffer->target->handle, offset, buffer->size};
            write.pBufferInfo = &buffers[i];
        } else if (const auto* texture = std::get_if<std::shared_ptr<khaoz::vulkan::texture>>(&resources[i])) {
            const bool storage = write.descriptorType == VK_DESCRIPTOR_TYPE_STORAGE_IMAGE;
            images[i].imageView = storage ? (*texture)->storage_view : (*texture)->sampled_view;
            images[i].imageLayout = storage ? VK_IMAGE_LAYOUT_GENERAL : VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL;
            write.pImageInfo = &images[i];
        } else {
            images[i].sampler = std::get<std::shared_ptr<sampler>>(resources[i])->handle;
            write.pImageInfo = &images[i];
        }
    }

    allocation_ = owner_.descriptors.allocate(*layout, writes);
}

resource_set::~resource_set() { owner_.descriptors.free(std::move(allocation_)); }

} // namespace khaoz::vulkan
