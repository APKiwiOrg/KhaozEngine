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
        if (noted_count_ == noted_.size())
            make_room();
        noted_[noted_count_++] = {&target, offset, offset + length};
    }

    bool admits(const buffer& target, const VkBufferCopy& write);
    void copy(VkCommandPool pool, const buffer& source, const buffer& target, const VkBufferCopy& write);
    void seal();
    VkCommandBuffer commands() const noexcept { return commands_; }

  private:
    static constexpr std::size_t most_notes = 4096;

    struct noted_use {
        const buffer* target;
        uint32_t begin;
        uint32_t end;
    };

    void make_room();
    void mark_noted();
    void begin(VkCommandPool pool);

    device& owner_;
    // Draws append here, because marking each use as it comes would cost every draw.
    std::vector<noted_use> noted_;
    std::size_t noted_count_{};
    gpu::uniform_slots used_;
    gpu::uniform_slots unordered_;
    VkCommandBuffer commands_{};
};

} // namespace khaoz::vulkan
