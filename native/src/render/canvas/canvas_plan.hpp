#pragma once

#include "canvas_passes.hpp"
#include "canvas_scope.hpp"
#include "canvas_text.hpp"

#include <compare>
#include <span>
#include <vector>

namespace khaoz::render::canvas {

struct alignas(16) view {
    float inverse_width;
    float inverse_height;
    std::array<float, 2> padding{};
};

struct display_list {
    std::span<const khaoz_canvas_row> rows;
    std::span<const khaoz_canvas_fill> fills{};
    std::span<const khaoz_canvas_picture> pictures{};
    layer_size output{};
    uint32_t pixel_limit{16384};
    text_tables text{};
    std::span<const gpu::texture_sampling_extent> extents{};
};

static_assert(sizeof(view) == 16);

class plan {
  public:
    void read(const display_list& display, quad_mode mode = quad_mode::normal);
    [[nodiscard]] std::span<const uint32_t> picture_rows() const noexcept { return picture_rows_; }
    [[nodiscard]] std::span<const instance> instances() const noexcept { return passes_.instances(); }
    [[nodiscard]] std::span<const quad> quads() const noexcept { return passes_.quads(); }
    [[nodiscard]] std::span<const clip> clips() const noexcept { return clips_; }
    [[nodiscard]] std::span<const run> runs() const noexcept { return passes_.runs(); }

    [[nodiscard]] std::span<const pass> targets() const noexcept { return passes_.targets(); }
    [[nodiscard]] std::span<const uint32_t> execution() const noexcept { return passes_.execution(); }
    [[nodiscard]] text::letter_pages& letters() noexcept { return texts_.pages(); }

  private:
    passes passes_;
    text_rows texts_;
    std::vector<clip> clips_;
    std::vector<vector> clip_interiors_;
    std::vector<uint32_t> picture_rows_;
    std::vector<uint32_t> fill_rows_;
};

} // namespace khaoz::render::canvas
