#include "staged_buffer.hpp"

#include <algorithm>
#include <stdexcept>
#include <utility>

namespace khaoz::render {

void staged_buffer::reserve(gfx::device gpu, std::size_t items) {
    const auto held = live_ ? live_->items : 0;
    if (items <= held)
        return;
    const std::size_t limit = UINT32_MAX / desc_.item_bytes;
    if (items > limit)
        throw std::length_error("The staged data exceeds the GPU buffer size limit");
    const auto grown = std::max({items, std::size_t{desc_.minimum}, std::min(held * 2, limit)});
    pending_ = std::make_unique<storage>(
        gpu.create_buffer(static_cast<uint32_t>(grown) * desc_.item_bytes, desc_.usage), grown);
}

void staged_buffer::publish() noexcept {
    if (pending_)
        live_ = std::move(pending_);
}

void staged_buffer::abandon() noexcept {
    for (auto* item : {live_.get(), pending_.get()})
        if (item != nullptr)
            item->buffer.abandon();
}

} // namespace khaoz::render
