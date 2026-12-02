#pragma once

#include <cstdint>

namespace khaoz::vulkan {

class uniform_frames {
  public:
    explicit uniform_frames(uint32_t count) noexcept : count_(count) {}

    uint32_t count() const noexcept { return count_; }
    uint32_t current() const noexcept { return segment_; }
    void submitted(uint64_t value) noexcept { last_list_ = value; }
    void before_write() noexcept {
        if (written_ && last_write_ != last_list_)
            segment_ = (segment_ + 1) % count_;
        written_ = true;
        last_write_ = last_list_;
    }

  private:
    const uint32_t count_;
    uint32_t segment_{};
    uint64_t last_list_{};
    uint64_t last_write_{};
    bool written_{};
};

} // namespace khaoz::vulkan
