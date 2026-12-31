#pragma once

#include "canvas_scope.hpp"

#include <compare>
#include <span>
#include <vector>

namespace khaoz::render::canvas {

struct alignas(16) view {
    float inverse_width;
    float inverse_height;
    float origin_x;
    float origin_y;
};

struct image_key {
    khaoz_gpu_handle texture{};
    uint32_t sampler{};
    uint32_t repeat{};

    auto operator<=>(const image_key&) const = default;
};

struct run {
    image_key image;
    uint32_t first_instance;
    uint32_t count;
    uint32_t first_image_row;
};

struct display_list {
    std::span<const khaoz_canvas_row> rows;
    std::span<const khaoz_canvas_fill> fills{};
    std::span<const khaoz_canvas_picture> pictures{};
};

static_assert(sizeof(view) == 16);

class plan {
  public:
    void read(const display_list& display);
    [[nodiscard]] std::span<const uint32_t> picture_rows() const noexcept { return picture_rows_; }
    [[nodiscard]] std::span<const instance> instances() const noexcept { return instances_; }
    [[nodiscard]] std::span<const clip> clips() const noexcept { return clips_; }
    [[nodiscard]] std::span<const run> runs() const noexcept { return runs_; }

  private:
    void append(instance item, image_key image, uint32_t source_row);

    std::vector<instance> instances_;
    std::vector<run> runs_;
    std::vector<clip> clips_;
    std::vector<uint32_t> picture_rows_;
    std::vector<uint32_t> fill_rows_;
};

} // namespace khaoz::render::canvas
