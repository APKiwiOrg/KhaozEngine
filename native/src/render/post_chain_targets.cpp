#include "post_chain_targets.hpp"

#include "recording_pass.hpp"
#include "temporal_history.hpp"

#include <algorithm>

namespace khaoz::render {

void display_post_targets::prepare(gfx::device gpu, const temporal_frame& frame, uint32_t history_generation) {
    if (!frame.primary.resolves)
        resources_ = {};
    else if (frame.resolve() && history_generation_ != history_generation)
        resources_ = pass_resources{gpu};
    history_generation_ = history_generation;
}

post_chain_targets::post_chain_targets(pass_context& context)
    : context_(context), resolved_(context.frame.temporal.resolve()),
      resources_(resolved_ ? context.display->resources() : context.targets.passes()),
      width_(context.targets.layout().key().width), height_(context.targets.layout().key().height) {
    if (!resolved_)
        return;
    width_ = static_cast<uint32_t>(std::max(1, context.temporal->display_width));
    height_ = static_cast<uint32_t>(std::max(1, context.temporal->display_height));
}

gfx::texture_desc post_chain_targets::describe(uint32_t width, uint32_t height) const {
    using enum gfx::texture_usage;
    return {width, height, context_.targets.layout().key().output.color, render_target | sampled};
}

gfx::texture_handle post_chain_targets::texture(frame_target target) {
    if (!resolved_)
        return context_.targets.texture(target);
    if (target == frame_target::color)
        return context_.history->write().color.borrow();
    const std::string_view name = target == frame_target::ping_a ? "post.display.a" : "post.display.b";
    return resources_.ensure_image(name, describe(width_, height_));
}

uint32_t post_chain_targets::source_slot() const noexcept { return resolved_ ? context_.history->write_index() : 0U; }

} // namespace khaoz::render
