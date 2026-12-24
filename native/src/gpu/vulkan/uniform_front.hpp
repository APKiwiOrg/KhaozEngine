#pragma once

#include "gpu/uniform_slots.hpp"
#include "memory.hpp"

#include <vector>

namespace khaoz::vulkan {

class device;

// Uniform copies in a command buffer that runs ahead of its recording, which has not used their bytes before them.
class uniform_front {
  public:
    explicit uniform_front(device& owner) noexcept : owner_(owner) {}

    // The range counts from the start of the allocation, so the frame segment is in it.
    void note_use(const buffer& target, uint32_t offset, uint32_t length) {
        noted_.push_back({&target, offset, offset + length});
    }

    bool admits(const buffer& target, const VkBufferCopy& write);
    void copy(VkCommandPool pool, const buffer& source, const buffer& target, const VkBufferCopy& write);
    void seal();
    VkCommandBuffer commands() const noexcept { return commands_; }

  private:
    struct noted_use {
        const buffer* target;
        uint32_t begin;
        uint32_t end;
    };

    void begin(VkCommandPool pool);

    device& owner_;
    // Draws only append here. The next write marks them, so a recording without one never pays for it.
    std::vector<noted_use> noted_;
    gpu::uniform_slots used_;
    gpu::uniform_slots unordered_;
    VkCommandBuffer commands_{};
};

} // namespace khaoz::vulkan
