#pragma once

#include "gfx/device.hpp"

#include <cstddef>
#include <cstdint>
#include <memory>

namespace khaoz::render {

struct staged_buffer_desc {
    uint32_t item_bytes;
    uint32_t minimum;
    gfx::buffer_usage usage;
};

// A growing buffer of equal items. A larger one waits beside the recorded one until the record publishes.
class staged_buffer {
  public:
    explicit staged_buffer(const staged_buffer_desc& desc) noexcept : desc_(desc) {}

    void reserve(gfx::device gpu, std::size_t items);
    void publish() noexcept;
    void discard() noexcept { pending_.reset(); }
    void abandon() noexcept;

    [[nodiscard]] gfx::buffer_handle buffer() const noexcept { return (pending_ ? pending_ : live_)->buffer.borrow(); }

  private:
    struct storage {
        gfx::owned_handle<gfx::object_kind::buffer> buffer;
        std::size_t items;
    };

    staged_buffer_desc desc_;
    std::unique_ptr<storage> live_;
    std::unique_ptr<storage> pending_;
};

} // namespace khaoz::render
