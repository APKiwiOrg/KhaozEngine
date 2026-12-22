#include "temporal_history.hpp"

#include <algorithm>

namespace khaoz::render {

void history_slot::abandon() noexcept {
    resolve.abandon();
    depth_store.abandon();
    color.abandon();
    confidence.abandon();
    depth.abandon();
}

temporal_history::targets::targets(gfx::device gpu, history_extent size) : extent(size) {
    using enum gfx::pixel_format;
    constexpr auto usage = gfx::texture_usage::sampled | gfx::texture_usage::render_target;
    const gfx::texture_desc display{size.width, size.height, rgba16_float, usage};
    const gfx::texture_desc internal{size.internal_width, size.internal_height, r32_float, usage};
    for (auto& slot : slots) {
        slot.color = gpu.create_texture(display);
        slot.confidence = gpu.create_texture(display);
        slot.depth = gpu.create_texture(internal);
        slot.resolve = gpu.create_framebuffer(std::array{slot.color.borrow(), slot.confidence.borrow()});
        slot.depth_store = gpu.create_framebuffer(std::array{slot.depth.borrow()});
    }
}

void temporal_history::prepare(gfx::device gpu, const temporal_frame& frame,
                               khaoz_render_temporal_diagnostics& diagnostics) {
    const auto& primary = frame.primary;
    if (!primary.resolves && targets_) {
        targets_.reset();
        ++generation_;
        read_ = 0;
        index_ = -1;
    } else if (frame.resolve()) {
        const auto extent = [](int32_t n) { return static_cast<uint32_t>(std::max(1, n)); };
        const history_extent size{extent(diagnostics.display_width),
                                  extent(diagnostics.display_height),
                                  extent(diagnostics.internal_width),
                                  extent(diagnostics.internal_height),
                                  gpu.borrow().id(),
                                  primary.settings.history_detail};
        if (!targets_ || targets_->extent != size) {
            targets_ = std::make_shared<targets>(gpu, size);
            ++generation_;
            read_ = 0;
            index_ = -1;
            if (diagnostics.history_valid != 0) {
                diagnostics.history_valid = 0;
                diagnostics.last_reset = KHAOZ_RENDER_RESET_RESIZE;
            }
        }
        if (index_ != diagnostics.frame_index) {
            if (index_ >= 0)
                read_ = 1 - read_;
            index_ = diagnostics.frame_index;
        }
    }
    diagnostics.resolve_index = index_;
    diagnostics.read_index = read_;
    diagnostics.write_index = 1 - read_;
    diagnostics.generation = generation_;
    diagnostics.allocated = targets_ ? 1U : 0U;
}

void temporal_history::abandon() noexcept {
    if (targets_)
        for (auto& slot : targets_->slots)
            slot.abandon();
}

} // namespace khaoz::render
