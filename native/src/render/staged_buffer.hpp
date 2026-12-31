#pragma once

#include "recording_pass.hpp"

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

    // Drops every target set that names a buffer it replaces, whatever pass or output variant made the set.
    void reserve(pass_context& context, std::size_t items);
    [[nodiscard]] bool reserve(gfx::device device, std::size_t items);
    // Gives the recorded buffer up once the record publishes.
    void withdraw() noexcept { withdrawn_ = true; }
    void publish() noexcept;
    void discard() noexcept;
    void abandon() noexcept;

    [[nodiscard]] bool held() const noexcept { return live_ != nullptr; }
    [[nodiscard]] std::size_t capacity() const noexcept { return active().items; }
    [[nodiscard]] gfx::buffer_handle buffer() const noexcept { return active().buffer.borrow(); }

  private:
    struct storage {
        gfx::owned_handle<gfx::object_kind::buffer> buffer;
        std::size_t items;
    };

    [[nodiscard]] const storage& active() const noexcept { return *(pending_ ? pending_ : live_); }

    staged_buffer_desc desc_;
    std::unique_ptr<storage> live_;
    std::unique_ptr<storage> pending_;
    bool withdrawn_{};
};

} // namespace khaoz::render
