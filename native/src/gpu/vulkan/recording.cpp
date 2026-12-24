#include "buffer_copy_dependencies.hpp"
#include "device.hpp"
#include "resource_set.hpp"
#include "swapchain_generation.hpp"

#include <algorithm>

namespace khaoz::vulkan {
namespace {

void order_shaders_before_copy(const VolkDeviceTable& api, VkCommandBuffer commands, const buffer& source,
                               const buffer& target, const VkBufferCopy& write) {
    const auto plan = prepare_buffer_copy({{source.handle, source.usage}, {target.handle, target.usage}}, write);
    if (plan.count == 0)
        return;
    auto dependency = info<VkDependencyInfo>(VK_STRUCTURE_TYPE_DEPENDENCY_INFO);
    dependency.bufferMemoryBarrierCount = plan.count;
    dependency.pBufferMemoryBarriers = plan.barriers.data();
    api.vkCmdPipelineBarrier2(commands, &dependency);
}

} // namespace

recording::recording(device& owner) : owner_(owner), layouts_(owner.api) {
    auto desc = info<VkCommandPoolCreateInfo>(VK_STRUCTURE_TYPE_COMMAND_POOL_CREATE_INFO);
    desc.flags = VK_COMMAND_POOL_CREATE_TRANSIENT_BIT;
    desc.queueFamilyIndex = owner.physical.queue_family;
    VkCommandPool pool{};
    check(owner.api.vkCreateCommandPool(owner.handle, &desc, nullptr, &pool),
          {"vkCreateCommandPool", "Could not create a command pool"});
    try {
        auto allocate = info<VkCommandBufferAllocateInfo>(VK_STRUCTURE_TYPE_COMMAND_BUFFER_ALLOCATE_INFO);
        allocate.commandPool = pool;
        allocate.level = VK_COMMAND_BUFFER_LEVEL_PRIMARY;
        allocate.commandBufferCount = 1;
        check(owner.api.vkAllocateCommandBuffers(owner.handle, &allocate, &commands),
              {"vkAllocateCommandBuffers", "Could not allocate a command buffer"});
        auto begin = info<VkCommandBufferBeginInfo>(VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO);
        begin.flags = VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT;
        check(owner.api.vkBeginCommandBuffer(commands, &begin),
              {"vkBeginCommandBuffer", "Could not begin an upload or transfer recording"});
    } catch (...) {
        owner.api.vkDestroyCommandPool(owner.handle, pool, nullptr);
        throw;
    }
    pool_ = pool;
}

recording::recording(device& owner, dropped) : owner_(owner), layouts_(owner.api) {}

recording::~recording() {
    if (has_host_completion())
        owner_.api.vkDestroyFence(owner_.handle, host_completion_, nullptr);
    owner_.api.vkDestroyCommandPool(owner_.handle, pool_, nullptr);
}

VkFence recording::prepare_host_completion() {
    if (!has_host_completion()) {
        const auto desc = info<VkFenceCreateInfo>(VK_STRUCTURE_TYPE_FENCE_CREATE_INFO);
        VkFence completion{};
        owner_.queue_check(owner_.api.vkCreateFence(owner_.handle, &desc, nullptr, &completion),
                           {"vkCreateFence", "Could not allocate a host completion fence"});
        host_completion_ = completion;
    }
    return host_completion_;
}

VkResult recording::wait_host_completion(uint64_t timeout_ns) const {
    return owner_.api.vkWaitForFences(owner_.handle, 1, &host_completion_, VK_TRUE, timeout_ns);
}

void recording::retain(std::shared_ptr<const void> resource) { retained_resources_.insert(std::move(resource)); }

// The set keeps its buffers alive, so a set that is retained already has them in the submission's list.
void recording::retain_set(const std::shared_ptr<const resource_set>& set) {
    if (retained_resources_.contains(set))
        return;
    for (const auto& resource : set->resources) {
        if (const auto* buffer = std::get_if<bound_buffer>(&resource))
            list_buffer(buffer->target);
    }
    retain(set);
}

void recording::list_buffer(const std::shared_ptr<buffer>& resource) {
    if (resource->listed_by.load(std::memory_order_relaxed) == id_)
        return;
    buffers.push_back(resource);
    resource->listed_by.store(id_, std::memory_order_relaxed);
}

void recording::end() {
    prepare_end();
    seal();
}

void recording::initialize_presentation_image(VkImage image) {
    auto transition = info<VkImageMemoryBarrier2>(VK_STRUCTURE_TYPE_IMAGE_MEMORY_BARRIER_2);
    transition.srcStageMask = VK_PIPELINE_STAGE_2_ALL_COMMANDS_BIT;
    transition.dstStageMask = VK_PIPELINE_STAGE_2_ALL_COMMANDS_BIT;
    transition.oldLayout = VK_IMAGE_LAYOUT_UNDEFINED;
    transition.newLayout = VK_IMAGE_LAYOUT_PRESENT_SRC_KHR;
    transition.srcQueueFamilyIndex = transition.dstQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
    transition.image = image;
    transition.subresourceRange = swapchain_color_range;
    auto dependencies = info<VkDependencyInfo>(VK_STRUCTURE_TYPE_DEPENDENCY_INFO);
    dependencies.imageMemoryBarrierCount = 1;
    dependencies.pImageMemoryBarriers = &transition;
    owner_.api.vkCmdPipelineBarrier2(commands, &dependencies);
    seal();
}

void recording::prepare_end() {
    finish_rendering();
    layouts_.restore(commands);
}

void recording::seal() {
    check(owner_.api.vkEndCommandBuffer(commands), {"vkEndCommandBuffer", "Could not seal a transfer recording"});
}

void recording::copy(const std::shared_ptr<buffer>& source, uint32_t source_offset,
                     const std::shared_ptr<buffer>& target, uint32_t target_offset, uint32_t length) {
    copy_region(source, target, {source_offset, target_offset, length});
    if (source->uniform_stride != 0 || target->uniform_stride != 0)
        note_uniform_segment(0);
}

void recording::copy_region(const std::shared_ptr<buffer>& source, const std::shared_ptr<buffer>& target,
                            const VkBufferCopy& range) {
    finish_rendering();
    list_buffer(source);
    list_buffer(target);
    order_shaders_before_copy(owner_.api, commands, *source, *target, range);
    owner_.api.vkCmdCopyBuffer(commands, source->handle, target->handle, 1, &range);

    transfer_barrier();
}

void recording::transfer_barrier() {
    auto access = info<VkMemoryBarrier2>(VK_STRUCTURE_TYPE_MEMORY_BARRIER_2);
    access.srcStageMask = VK_PIPELINE_STAGE_2_COPY_BIT;
    access.srcAccessMask = VK_ACCESS_2_TRANSFER_WRITE_BIT;
    access.dstStageMask = VK_PIPELINE_STAGE_2_COPY_BIT | VK_PIPELINE_STAGE_2_HOST_BIT | shader_stages;
    access.dstAccessMask = VK_ACCESS_2_TRANSFER_READ_BIT | VK_ACCESS_2_TRANSFER_WRITE_BIT | VK_ACCESS_2_HOST_READ_BIT |
                           shader_access | geometry_reads;
    auto dependency = info<VkDependencyInfo>(VK_STRUCTURE_TYPE_DEPENDENCY_INFO);
    dependency.memoryBarrierCount = 1;
    dependency.pMemoryBarriers = &access;
    owner_.api.vkCmdPipelineBarrier2(commands, &dependency);
}

namespace {

constexpr uint32_t chunk_bytes = 256 * 1024;

} // namespace

std::shared_ptr<buffer> device::acquire_upload(uint32_t length) {
    if (length <= chunk_bytes) {
        std::lock_guard retirement(retirement_mutex_);
        if (free_upload_count_ != 0)
            return std::move(free_uploads_[--free_upload_count_]);
    }
    return std::make_shared<buffer>(allocator, memory(), buffer_allocation{std::max(chunk_bytes, length), 0, true});
}

void device::recycle_upload(std::shared_ptr<buffer>& chunk) noexcept {
    if (chunk->size != chunk_bytes)
        return;
    std::unique_lock retirement(retirement_mutex_, std::try_to_lock);
    if (retirement && free_upload_count_ < free_uploads_.size())
        free_uploads_[free_upload_count_++] = std::move(chunk);
}

void recording::recycle_uploads() noexcept {
    for (auto& chunk : upload_chunks_)
        owner_.recycle_upload(chunk);
}

uint32_t recording::stage(std::span<const std::byte> data, uint32_t alignment) {
    const auto length = static_cast<uint32_t>(data.size());
    const auto mask = uint64_t{alignment - 1};
    const uint64_t aligned = (uint64_t{upload_offset_} + mask) & ~mask;
    uint32_t start{};
    if (upload_chunks_.empty() || aligned + length > upload_chunks_.back()->size) {
        upload_chunks_.emplace_back();
        try {
            upload_chunks_.back() = owner_.acquire_upload(length);
        } catch (...) {
            upload_chunks_.pop_back();
            throw;
        }
        upload_offset_ = 0;
    } else {
        start = static_cast<uint32_t>(aligned);
    }

    upload_chunks_.back()->write(start, data.data(), length);
    upload_offset_ = start + length;
    return start;
}

void recording::upload(const std::shared_ptr<buffer>& target, uint32_t offset, const void* data, uint32_t length) {
    // MoltenVK can return inline-update allocations after the timeline signals.
    const auto start = stage({static_cast<const std::byte*>(data), length}, 4);
    const auto frame = target->uniform_stride == 0 ? 0u : owner_.uniforms.before_write();
    const auto base = target->frame_base(frame);
    copy_region(upload_chunks_.back(), target, {start, base + offset, length});
    if (target->uniform_stride != 0)
        note_uniform_segment(frame);
}

void recording::upload_all_uniform_frames(const std::shared_ptr<buffer>& target, uint32_t offset, const void* data,
                                          uint32_t length) {
    const auto start = stage({static_cast<const std::byte*>(data), length}, 4);
    updates_all_uniform_frames_ = target->uniform_stride != 0;
    const auto count = updates_all_uniform_frames_ ? owner_.uniforms.count() : 1u;
    for (uint32_t frame = 0; frame < count; ++frame)
        copy_region(upload_chunks_.back(), target, {start, target->frame_base(frame) + offset, length});
}

} // namespace khaoz::vulkan
