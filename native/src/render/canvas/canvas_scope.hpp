#pragma once

#include "canvas_primitive.hpp"

#include <vector>

namespace khaoz::render::canvas {

struct alignas(16) clip {
    vector bounds;
    vector radii;
    transform inverse;
    std::array<uint32_t, 4> meta;
};

static_assert(sizeof(clip) == 80);

class scope {
  public:
    struct layer_control {
        uint32_t row;
        transform mapping;
        vector bounds;
        bool isolated;
        bool hidden;
    };

    scope(std::vector<clip>& clips, std::vector<vector>& interiors) noexcept : clips_(clips), interiors_(interiors) {}
    [[nodiscard]] bool read(const khaoz_canvas_row& row, uint32_t index);
    void finish() const;
    void place(instance& primitive) const;
    void place_device(instance& primitive) const;
    void place(instance& primitive, const transform& motion, uint32_t row) const;
    void open_layer(const layer_control& control);
    void close_layer(uint32_t row);
    [[nodiscard]] const transform& mapping() const noexcept { return current_.mapping; }
    [[nodiscard]] bool hidden() const noexcept { return current_.hidden; }
    [[nodiscard]] vector visible_extent(vector target) const noexcept;

    // The bounds hold the whole clip when the index is zero.
    struct device_area {
        vector bounds;
        uint32_t index;
    };
    [[nodiscard]] device_area device_clip(vector target) const noexcept {
        return {visible_extent(target), current_.clip_is_rect ? 0 : current_.clip_index};
    }

  private:
    struct level {
        transform mapping;
        transform inverse;
        vector bounds{};
        uint32_t clip_index{};
        uint32_t row{};
        uint32_t kind{};
        bool clip_is_rect{};
        bool hidden{};
    };

    struct marker {
        uint32_t kind;
        uint32_t row;
    };

    void push(marker control);
    struct rounded_area {
        vector bounds;
        vector radii;
    };
    void store_clip(const rounded_area& area);
    void place(instance& primitive, const level& placement) const;
    void push_clip(const khaoz_canvas_row& row, uint32_t index);
    void push_transform(const khaoz_canvas_row& row, uint32_t index);
    void pop(marker control);

    std::vector<clip>& clips_;
    std::vector<vector>& interiors_;
    level current_{};
    std::array<level, KHAOZ_CANVAS_MAX_NESTING> ancestors_{};
    size_t depth_{};
};

} // namespace khaoz::render::canvas
