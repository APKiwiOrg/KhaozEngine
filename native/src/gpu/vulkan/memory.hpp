#pragma once

#include "vulkan.hpp"

#include <vk_mem_alloc.h>

namespace khaoz::vulkan {

struct buffer_allocation {
    uint32_t size;
    uint32_t usage;
    bool upload;
};

class buffer {
  public:
    buffer(VmaAllocator allocator, buffer_allocation request);
    ~buffer();
    buffer(const buffer&) = delete;
    buffer& operator=(const buffer&) = delete;

    void write(uint32_t offset, const void* data, uint32_t length);
    void read(uint32_t offset, void* data, uint32_t length);
    void* map(uint32_t mode);
    void unmap();

    VkBuffer handle{};
    const uint32_t size;
    const bool staging;
    bool mapped{};
    uint64_t last_use{};

  private:
    VmaAllocator allocator_;
    VmaAllocation allocation_{};
    uint32_t map_mode_{};
};

} // namespace khaoz::vulkan
