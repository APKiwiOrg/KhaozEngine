#include "temporal_history.hpp"

#include <algorithm>
#include <vector>

namespace khaoz::render {
namespace {

constexpr auto history_usage = gfx::texture_usage::sampled | gfx::texture_usage::render_target;

} // namespace

void history_slot::abandon() noexcept {
    resolve.abandon();
    depth_store.abandon();
    color.abandon();
    confidence.abandon();
    depth.abandon();
    visibility.abandon();
}

temporal_history::targets::targets(gfx::device gpu, history_extent size) : extent(size) {
    using enum gfx::pixel_format;
    const gfx::texture_desc display{size.width, size.height, rgba16_float, history_usage};
    const gfx::texture_desc internal{size.internal_width, size.internal_height, r32_float, history_usage};
    const gfx::texture_desc mask{size.internal_width, size.internal_height, r8_unorm, history_usage};
    for (auto& slot : slots) {
        slot.color = gpu.create_texture(display);
        slot.confidence = gpu.create_texture(display);
        slot.depth = gpu.create_texture(internal);
        slot.visibility = gpu.create_texture(mask);
        slot.resolve = gpu.create_framebuffer(std::array{slot.color.borrow(), slot.confidence.borrow()});
        slot.depth_store = gpu.create_framebuffer(std::array{slot.depth.borrow()});
    }
}

void temporal_history::release() noexcept {
    targets_.reset();
    scratch_ = {};
    detail_ = {};
    fully_lit_ = {};
    seeded_.reset();
    stored_jitter_ = {};
    read_ = 0;
    index_ = -1;
}

void temporal_history::prepare(gfx::device gpu, const temporal_frame& frame,
                               khaoz_render_temporal_diagnostics& diagnostics) {
    const auto& primary = frame.primary;
    if (!primary.resolves && targets_) {
        release();
        ++generation_;
    } else if (frame.resolve()) {
        const auto extent = [](int32_t n) { return static_cast<uint32_t>(std::max(1, n)); };
        const history_extent size{extent(diagnostics.display_width), extent(diagnostics.display_height),
                                  extent(diagnostics.internal_width), extent(diagnostics.internal_height),
                                  gpu.borrow().id()};
        const auto grid = primary.settings.history_detail;
        if (!targets_ || targets_->extent != size || grid_ != grid) {
            auto created = std::make_shared<targets>(gpu, size);
            release();
            targets_ = std::move(created);
            scratch_ = pass_resources{gpu};
            detail_ = pass_resources{gpu};
            grid_ = grid;
            ++generation_;
            if (diagnostics.history_valid != 0) {
                diagnostics.history_valid = 0;
                diagnostics.last_reset = KHAOZ_RENDER_RESET_RESIZE;
            }
        }
        if (index_ != diagnostics.frame_index) {
            if (index_ >= 0)
                read_ = 1 - read_;
            index_ = diagnostics.frame_index;
            const bool ready = diagnostics.history_valid != 0 && seeded_ == read_;
            visibility_ = {stored_jitter_, ready, ready && fully_lit_[read_]};
        }
    }
    diagnostics.resolve_index = index_;
    diagnostics.read_index = read_;
    diagnostics.write_index = 1 - read_;
    diagnostics.generation = generation_;
    diagnostics.allocated = targets_ ? 1U : 0U;
}

void temporal_history::release_sets_naming(std::span<const uint64_t> images) {
    scratch_.release_sets_naming(images);
    detail_.release_sets_naming(images);
}

void temporal_history::drop_detail(khaoz_render_temporal_diagnostics& diagnostics) noexcept {
    detail_ = {};
    scratch_.release_sets();
    grid_ = KHAOZ_RENDER_HISTORY_DISPLAY;
    fully_lit_ = {};
    seeded_.reset();
    stored_jitter_ = {};
    visibility_ = {};
    diagnostics.generation = ++generation_;
    diagnostics.history_detail = KHAOZ_RENDER_HISTORY_DISPLAY;
    diagnostics.detail_fallback = KHAOZ_RENDER_HISTORY_FALLBACK_CREATION_FAILED;
    if (diagnostics.history_valid != 0) {
        diagnostics.history_valid = 0;
        diagnostics.last_reset = KHAOZ_RENDER_RESET_DETAIL;
    }
}

void temporal_history::store_visibility(bool fully_lit, std::array<float, 2> jitter) noexcept {
    fully_lit_[write_index()] = fully_lit;
    seeded_ = write_index();
    stored_jitter_ = jitter;
}

gfx::texture_handle temporal_history::lit_visibility(gfx::device gpu) {
    constexpr std::string_view name = "temporal.visibility.lit";
    if (scratch_.holds(name))
        return scratch_.image(name);
    const auto width = targets_->extent.internal_width;
    const auto height = targets_->extent.internal_height;
    const auto image = scratch_.ensure_image(name, {width, height, gfx::pixel_format::r8_unorm, history_usage});
    const std::vector lit(std::size_t{width} * height, std::byte{255});
    gpu.upload_texture(image, {width, height}, lit);
    return image;
}

void temporal_history::abandon() noexcept {
    scratch_.abandon();
    detail_.abandon();
    if (targets_)
        for (auto& slot : targets_->slots)
            slot.abandon();
}

} // namespace khaoz::render
