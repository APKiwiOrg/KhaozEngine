#define VMA_IMPLEMENTATION
#include "memory.hpp"

namespace khaoz::vulkan {
namespace {

constexpr uint32_t pending_map = 4u;

VkBufferUsageFlags native_usage(uint32_t usage) {
    VkBufferUsageFlags flags = VK_BUFFER_USAGE_TRANSFER_SRC_BIT | VK_BUFFER_USAGE_TRANSFER_DST_BIT;
    if ((usage & gpu::abi_u32(KHAOZ_GPU_BUFFER_VERTEX)) != 0)
        flags |= VK_BUFFER_USAGE_VERTEX_BUFFER_BIT;
    if ((usage & gpu::abi_u32(KHAOZ_GPU_BUFFER_INDEX)) != 0)
        flags |= VK_BUFFER_USAGE_INDEX_BUFFER_BIT;
    if ((usage & gpu::abi_u32(KHAOZ_GPU_BUFFER_UNIFORM)) != 0)
        flags |= VK_BUFFER_USAGE_UNIFORM_BUFFER_BIT;
    if ((usage & (gpu::abi_u32(KHAOZ_GPU_BUFFER_STRUCTURED_READ) | gpu::abi_u32(KHAOZ_GPU_BUFFER_STRUCTURED_WRITE))) !=
        0)
        flags |= VK_BUFFER_USAGE_STORAGE_BUFFER_BIT;
    if ((usage & gpu::abi_u32(KHAOZ_GPU_BUFFER_INDIRECT)) != 0)
        flags |= VK_BUFFER_USAGE_INDIRECT_BUFFER_BIT;
    return flags;
}

} // namespace

buffer::buffer(VmaAllocator allocator, const std::shared_ptr<gpu::memory_ledger>& ledger, buffer_allocation request)
    : size(request.size), usage(request.usage),
      staging(request.uniform_stride == 0 && (request.usage & gpu::abi_u32(KHAOZ_GPU_BUFFER_STAGING)) != 0),
      uniform_stride(request.uniform_stride), allocator_(allocator) {
    auto desc = info<VkBufferCreateInfo>(VK_STRUCTURE_TYPE_BUFFER_CREATE_INFO);
    desc.size = request.upload_capacity != 0 ? request.upload_capacity
                : uniform_stride == 0        ? size
                                             : frame_base(request.uniform_frames);
    desc.usage = native_usage(request.usage);
    VmaAllocationCreateInfo allocation{};
    allocation.usage = staging || request.upload_capacity != 0 ? VMA_MEMORY_USAGE_AUTO_PREFER_HOST
                                                               : VMA_MEMORY_USAGE_AUTO_PREFER_DEVICE;
    if (request.upload_capacity != 0)
        allocation.flags = VMA_ALLOCATION_CREATE_HOST_ACCESS_SEQUENTIAL_WRITE_BIT;
    if (staging)
        allocation.flags = VMA_ALLOCATION_CREATE_HOST_ACCESS_RANDOM_BIT;
    check(create_with_memory(allocation, desc.size >= own_memory_bytes,
                             [&](const VmaAllocationCreateInfo& memory) {
                                 return vmaCreateBuffer(allocator_, &desc, &memory, &handle, &allocation_, nullptr);
                             }),
          {"vmaCreateBuffer", "Could not allocate a buffer"});
    const bool retained = staging || request.upload_capacity != 0 || uniform_stride != 0;
    memory_ = {ledger,
               {.buffers = request.texture_payload == 0 ? size : 0,
                .textures = request.texture_payload,
                .capacity = retained ? desc.size : 0}};
}

buffer::~buffer() {
    if (has_mapping())
        vmaUnmapMemory(allocator_, allocation_);
    vmaDestroyBuffer(allocator_, handle, allocation_);
}

void buffer::write(uint32_t offset, const void* data, uint32_t length) {
    check(vmaCopyMemoryToAllocation(allocator_, data, allocation_, offset, length),
          {"vmaCopyMemoryToAllocation", "Could not upload buffer bytes"});
}

void buffer::read(uint32_t offset, void* data, uint32_t length) {
    check(vmaCopyAllocationToMemory(allocator_, allocation_, offset, data, length),
          {"vmaCopyAllocationToMemory", "Could not read buffer bytes"});
}

void* buffer::map(uint32_t mode, bool publish) {
    void* data{};
    check(vmaMapMemory(allocator_, allocation_, &data), {"vmaMapMemory", "Could not map the buffer"});
    if (mode != gpu::abi_u32(KHAOZ_GPU_MAP_WRITE)) {
        const VkResult result = vmaInvalidateAllocation(allocator_, allocation_, 0, size);
        if (result != VK_SUCCESS) {
            vmaUnmapMemory(allocator_, allocation_);
            check(result, {"vmaInvalidateAllocation", "Could not invalidate the mapped buffer"});
        }
    }
    if (publish)
        map_state_.store(mode + 1);
    return data;
}

void buffer::unmap(bool retire) {
    const VkResult result = mapping_mode() == gpu::abi_u32(KHAOZ_GPU_MAP_READ)
                                ? VK_SUCCESS
                                : vmaFlushAllocation(allocator_, allocation_, 0, size);
    vmaUnmapMemory(allocator_, allocation_);
    if (retire)
        cancel_map();
    check(result, {"vmaFlushAllocation", "Could not flush the mapped buffer"});
}

void buffer::reserve_map(uint32_t mode) noexcept { map_state_.store((mode + 1) | pending_map); }

bool buffer::has_mapping() const noexcept {
    const auto state = map_state_.load();
    return state != 0 && (state & pending_map) == 0;
}

std::optional<uint32_t> buffer::mapping_mode() const noexcept {
    const auto encoded = map_state_.load() & ~pending_map;
    return encoded == 0 ? std::nullopt : std::optional{encoded - 1};
}

} // namespace khaoz::vulkan
