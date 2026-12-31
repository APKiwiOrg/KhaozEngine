#include "staged_buffer.hpp"

#include "renderer_state.hpp"

#include <algorithm>
#include <stdexcept>
#include <utility>

namespace khaoz::render {

void staged_buffer::reserve(pass_context& context, std::size_t items) {
    if (reserve(context.renderer.gpu, items) && live_)
        context.targets.passes().release_sets_naming(std::array{live_->buffer.borrow().id()});
}

bool staged_buffer::reserve(gfx::device device, std::size_t items) {
    const auto held = live_ ? live_->items : 0;
    if (items <= held)
        return false;
    const std::size_t limit = UINT32_MAX / desc_.item_bytes;
    if (items > limit)
        throw std::length_error("The staged data exceeds the GPU buffer size limit");
    const auto grown = std::max({items, std::size_t{desc_.minimum}, std::min(held * 2, limit)});
    pending_ = std::make_unique<storage>(
        device.create_buffer(static_cast<uint32_t>(grown) * desc_.item_bytes, desc_.usage), grown);
    return true;
}

void staged_buffer::publish() noexcept {
    if (pending_ || withdrawn_)
        live_ = std::move(pending_);
    withdrawn_ = false;
}

void staged_buffer::discard() noexcept {
    pending_.reset();
    withdrawn_ = false;
}

void staged_buffer::abandon() noexcept {
    for (auto* item : {live_.get(), pending_.get()})
        if (item != nullptr)
            item->buffer.abandon();
}

} // namespace khaoz::render
