#include "device.hpp"

#include <algorithm>

namespace khaoz::vulkan {
namespace {

constexpr VkAccessFlags2 shader_access =
    VK_ACCESS_2_UNIFORM_READ_BIT | VK_ACCESS_2_SHADER_STORAGE_READ_BIT | VK_ACCESS_2_SHADER_STORAGE_WRITE_BIT;
constexpr VkAccessFlags2 geometry_reads = VK_ACCESS_2_VERTEX_ATTRIBUTE_READ_BIT | VK_ACCESS_2_INDEX_READ_BIT;
constexpr auto storage_usage =
    gpu::abi_u32(KHAOZ_GPU_BUFFER_STRUCTURED_READ) | gpu::abi_u32(KHAOZ_GPU_BUFFER_STRUCTURED_WRITE);
constexpr VkPipelineStageFlags2 shader_stages =
    VK_PIPELINE_STAGE_2_COMPUTE_SHADER_BIT | VK_PIPELINE_STAGE_2_ALL_GRAPHICS_BIT;

void order_shaders_before_copy(const VolkDeviceTable& api, VkCommandBuffer commands, const buffer& source,
                               const buffer& target, const VkBufferCopy& write) {
    constexpr auto bound_usage = gpu::abi_u32(KHAOZ_GPU_BUFFER_UNIFORM) | gpu::abi_u32(KHAOZ_GPU_BUFFER_VERTEX) |
                                 gpu::abi_u32(KHAOZ_GPU_BUFFER_INDEX) | storage_usage;

    auto access = info<VkBufferMemoryBarrier2>(VK_STRUCTURE_TYPE_BUFFER_MEMORY_BARRIER_2);
    access.srcStageMask = shader_stages;
    access.dstStageMask = VK_PIPELINE_STAGE_2_COPY_BIT;
    access.srcQueueFamilyIndex = access.dstQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
    access.size = write.size;

    std::array<VkBufferMemoryBarrier2, 2> barriers{};
    uint32_t count{};
    if ((source.usage & storage_usage) != 0) {
        access.srcAccessMask = VK_ACCESS_2_SHADER_STORAGE_WRITE_BIT;
        access.dstAccessMask = VK_ACCESS_2_TRANSFER_READ_BIT;
        access.buffer = source.handle;
        access.offset = write.srcOffset;
        barriers[count++] = access;
    }
    if ((target.usage & bound_usage) != 0) {
        access.srcAccessMask = shader_access | geometry_reads;
        access.dstAccessMask = VK_ACCESS_2_TRANSFER_WRITE_BIT;
        access.buffer = target.handle;
        access.offset = write.dstOffset;
        barriers[count++] = access;
    }
    if (count == 0)
        return;
    auto dependency = info<VkDependencyInfo>(VK_STRUCTURE_TYPE_DEPENDENCY_INFO);
    dependency.bufferMemoryBarrierCount = count;
    dependency.pBufferMemoryBarriers = barriers.data();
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

recording::~recording() { owner_.api.vkDestroyCommandPool(owner_.handle, pool_, nullptr); }

void recording::retain(std::shared_ptr<const void> resource) { retained_resources_.insert(std::move(resource)); }

void recording::end() {
    finish_rendering();
    layouts_.restore(commands);
    check(owner_.api.vkEndCommandBuffer(commands), {"vkEndCommandBuffer", "Could not seal a transfer recording"});
}

void recording::copy(const std::shared_ptr<buffer>& source, uint32_t source_offset,
                     const std::shared_ptr<buffer>& target, uint32_t target_offset, uint32_t length) {
    const auto frame = owner_.uniforms.current();
    copy_region(source, target,
                {source->frame_base(frame) + source_offset, target->frame_base(frame) + target_offset, length});
}

void recording::copy_region(const std::shared_ptr<buffer>& source, const std::shared_ptr<buffer>& target,
                            const VkBufferCopy& range) {
    finish_rendering();
    buffers.insert({source, target});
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
    return std::make_shared<buffer>(allocator, buffer_allocation{std::max(chunk_bytes, length), 0, true});
}

void device::recycle_upload(std::shared_ptr<buffer>& chunk) noexcept {
    if (chunk->size != chunk_bytes)
        return;
    std::lock_guard retirement(retirement_mutex_);
    if (free_upload_count_ < free_uploads_.size())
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
    if (target->uniform_stride != 0)
        owner_.uniforms.before_write();
    copy(upload_chunks_.back(), start, target, offset, length);
}

void recording::upload_all_uniform_frames(const std::shared_ptr<buffer>& target, uint32_t offset, const void* data,
                                          uint32_t length) {
    const auto start = stage({static_cast<const std::byte*>(data), length}, 4);
    const auto count = target->uniform_stride == 0 ? 1u : owner_.uniforms.count();
    for (uint32_t frame = 0; frame < count; ++frame)
        copy_region(upload_chunks_.back(), target, {start, target->frame_base(frame) + offset, length});
}

} // namespace khaoz::vulkan
