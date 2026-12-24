#include "uniform_front.hpp"
#include "buffer_copy_dependencies.hpp"
#include "device.hpp"

#include <algorithm>
#include <span>

namespace khaoz::vulkan {

void uniform_front::make_room() {
    if (noted_.size() < most_notes)
        noted_.resize(std::max(noted_.size() * 2, most_notes / 16));
    else
        mark_noted();
}

void uniform_front::mark_noted() {
    for (const auto& use : std::span(noted_).first(noted_count_))
        used_.mark(use.target, use.begin, use.end);
    noted_count_ = 0;
}

bool uniform_front::admits(const buffer& target, const VkBufferCopy& write) {
    mark_noted();
    return !used_.any(&target, write.dstOffset, write.dstOffset + write.size);
}

void uniform_front::begin(VkCommandPool pool) {
    auto allocate = info<VkCommandBufferAllocateInfo>(VK_STRUCTURE_TYPE_COMMAND_BUFFER_ALLOCATE_INFO);
    allocate.commandPool = pool;
    allocate.level = VK_COMMAND_BUFFER_LEVEL_PRIMARY;
    allocate.commandBufferCount = 1;
    VkCommandBuffer commands{};
    check(owner_.api.vkAllocateCommandBuffers(owner_.handle, &allocate, &commands),
          {"vkAllocateCommandBuffers", "Could not allocate a command buffer for uniform writes"});
    auto begin = info<VkCommandBufferBeginInfo>(VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO);
    begin.flags = VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT;
    check(owner_.api.vkBeginCommandBuffer(commands, &begin),
          {"vkBeginCommandBuffer", "Could not begin a command buffer for uniform writes"});
    commands_ = commands;
    order_copies_after_shaders(owner_.api, commands_);
}

void uniform_front::copy(VkCommandPool pool, const buffer& source, const buffer& target, const VkBufferCopy& write) {
    if (commands_ == VK_NULL_HANDLE)
        begin(pool);
    const auto end = write.dstOffset + write.size;
    if (unordered_.any(&target, write.dstOffset, end)) {
        order_after_copies(owner_.api, commands_);
        unordered_.clear();
    }
    unordered_.mark(&target, write.dstOffset, end);
    owner_.api.vkCmdCopyBuffer(commands_, source.handle, target.handle, 1, &write);
}

void uniform_front::seal() {
    noted_ = {};
    noted_count_ = 0;
    used_ = {};
    if (commands_ == VK_NULL_HANDLE)
        return;
    order_after_copies(owner_.api, commands_);
    check(owner_.api.vkEndCommandBuffer(commands_),
          {"vkEndCommandBuffer", "Could not seal the uniform writes of a recording"});
}

} // namespace khaoz::vulkan
