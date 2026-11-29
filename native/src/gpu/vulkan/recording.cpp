#include "device.hpp"

#include <algorithm>

namespace khaoz::vulkan {

recording::recording(const device& owner) : owner_(owner) {
    auto desc = info<VkCommandPoolCreateInfo>(VK_STRUCTURE_TYPE_COMMAND_POOL_CREATE_INFO);
    desc.flags = VK_COMMAND_POOL_CREATE_TRANSIENT_BIT;
    desc.queueFamilyIndex = owner.physical.queue_family;
    VkCommandPool pool{};
    check(owner.api.vkCreateCommandPool(owner.handle, &desc, nullptr, &pool), "Could not create a command pool");
    try {
        auto allocate = info<VkCommandBufferAllocateInfo>(VK_STRUCTURE_TYPE_COMMAND_BUFFER_ALLOCATE_INFO);
        allocate.commandPool = pool;
        allocate.level = VK_COMMAND_BUFFER_LEVEL_PRIMARY;
        allocate.commandBufferCount = 1;
        check(owner.api.vkAllocateCommandBuffers(owner.handle, &allocate, &commands),
              "Could not allocate a command buffer");
        auto begin = info<VkCommandBufferBeginInfo>(VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO);
        begin.flags = VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT;
        check(owner.api.vkBeginCommandBuffer(commands, &begin), "Could not begin an upload or transfer recording");
    } catch (...) {
        owner.api.vkDestroyCommandPool(owner.handle, pool, nullptr);
        throw;
    }
    pool_ = pool;
}

recording::~recording() { owner_.api.vkDestroyCommandPool(owner_.handle, pool_, nullptr); }

void recording::end() { check(owner_.api.vkEndCommandBuffer(commands), "Could not seal a transfer recording"); }

void recording::copy(const std::shared_ptr<buffer>& source, uint32_t source_offset,
                     const std::shared_ptr<buffer>& target, uint32_t target_offset, uint32_t length) {
    buffers.insert(buffers.end(), {source, target});
    const VkBufferCopy range{source_offset, target_offset, length};
    owner_.api.vkCmdCopyBuffer(commands, source->handle, target->handle, 1, &range);

    auto access = info<VkMemoryBarrier2>(VK_STRUCTURE_TYPE_MEMORY_BARRIER_2);
    access.srcStageMask = VK_PIPELINE_STAGE_2_COPY_BIT;
    access.srcAccessMask = VK_ACCESS_2_TRANSFER_WRITE_BIT;
    access.dstStageMask = VK_PIPELINE_STAGE_2_COPY_BIT | VK_PIPELINE_STAGE_2_HOST_BIT;
    access.dstAccessMask = VK_ACCESS_2_TRANSFER_READ_BIT | VK_ACCESS_2_TRANSFER_WRITE_BIT | VK_ACCESS_2_HOST_READ_BIT;
    auto dependency = info<VkDependencyInfo>(VK_STRUCTURE_TYPE_DEPENDENCY_INFO);
    dependency.memoryBarrierCount = 1;
    dependency.pMemoryBarriers = &access;
    owner_.api.vkCmdPipelineBarrier2(commands, &dependency);
}

void recording::upload(const std::shared_ptr<buffer>& target, uint32_t offset, const void* data, uint32_t length) {
    // MoltenVK returns inline-update allocations after the timeline can signal.
    // https://github.com/KhronosGroup/MoltenVK/blob/v1.4.2/MoltenVK/MoltenVK/Commands/MVKCmdTransfer.mm#L1614-L1633
    const uint64_t aligned = (uint64_t{upload_offset_} + 3) & ~uint64_t{3};
    if (upload_chunk_ == nullptr || aligned + length > upload_chunk_->size) {
        constexpr uint32_t chunk_bytes = 256 * 1024;
        upload_chunk_ =
            std::make_shared<buffer>(owner_.allocator, buffer_allocation{std::max(chunk_bytes, length), 0, true});
        upload_offset_ = 0;
    } else {
        upload_offset_ = static_cast<uint32_t>(aligned);
    }

    upload_chunk_->write(upload_offset_, data, length);
    copy(upload_chunk_, upload_offset_, target, offset, length);
    upload_offset_ += length;
}

} // namespace khaoz::vulkan
