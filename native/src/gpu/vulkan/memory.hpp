#pragma once

#include "gpu/memory_ledger.hpp"
#include "vulkan.hpp"

#include <vk_mem_alloc.h>

#include <atomic>
#include <optional>

namespace khaoz::vulkan {

inline constexpr VkDeviceSize memory_block_bytes = VkDeviceSize{64} * 1024 * 1024;
inline constexpr VkDeviceSize own_memory_bytes = memory_block_bytes / 4;
// The GPU decides when a replaced target is freed. In shared blocks that order would set what an idle device keeps.
inline constexpr VkDeviceSize own_target_memory_bytes = VkDeviceSize{1024} * 1024;

template <class Create> VkResult create_with_memory(VmaAllocationCreateInfo request, bool own_memory, Create create) {
    if (own_memory) {
        auto dedicated = request;
        dedicated.flags |= VMA_ALLOCATION_CREATE_DEDICATED_MEMORY_BIT;
        // With this flag VMA never tries a block, even when one has room.
        const VkResult result = create(dedicated);
        if (result != VK_ERROR_OUT_OF_DEVICE_MEMORY)
            return result;
    }
    return create(request);
}

struct buffer_allocation {
    uint32_t size{};
    uint32_t usage{};
    uint64_t upload_capacity{};
    uint32_t uniform_stride{};
    uint32_t uniform_frames{};
    // A staging texture's packed texels. Its buffer counts as texture payload.
    uint64_t texture_payload{};
};

class buffer {
  public:
    buffer(VmaAllocator allocator, const std::shared_ptr<gpu::memory_ledger>& ledger, buffer_allocation request);
    ~buffer();
    buffer(const buffer&) = delete;
    buffer& operator=(const buffer&) = delete;

    void write(uint32_t offset, const void* data, uint32_t length);
    void read(uint32_t offset, void* data, uint32_t length);
    void* map(uint32_t mode, bool publish = true);
    void unmap(bool retire = true);
    void reserve_map(uint32_t mode) noexcept;
    void cancel_map() noexcept { map_state_.store(0); }
    bool has_mapping() const noexcept;
    std::optional<uint32_t> mapping_mode() const noexcept;

    VkBuffer handle{};
    const uint32_t size;
    const uint32_t usage;
    const bool staging;
    const uint32_t uniform_stride;
    VkDeviceSize frame_base(uint32_t frame) const noexcept { return VkDeviceSize{uniform_stride} * frame; }
    uint64_t last_use{};
    bool submission_pending{};
    // The recording that last put this buffer in its submission list.
    std::atomic_uint64_t listed_by{};

  private:
    VmaAllocator allocator_;
    VmaAllocation allocation_{};
    std::atomic_uint32_t map_state_{};
    gpu::memory_lease memory_;
};

} // namespace khaoz::vulkan
