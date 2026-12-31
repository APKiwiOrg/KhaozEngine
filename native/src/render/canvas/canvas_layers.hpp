#pragma once

#include "canvas_passes.hpp"
#include "canvas_scope.hpp"

namespace khaoz::render::canvas {

class layers {
  public:
    layers(passes& recording, scope& scopes, std::span<const khaoz_canvas_picture> pictures,
           std::span<uint32_t> picture_rows, uint32_t pixel_limit) noexcept
        : recording_(recording), scopes_(scopes), pictures_(pictures), picture_rows_(picture_rows),
          limit_(pixel_limit) {}

    [[nodiscard]] bool read(const khaoz_canvas_row& row, uint32_t index);
    [[nodiscard]] uint32_t target() const noexcept { return target_; }
    [[nodiscard]] bool invisible() const noexcept { return invisible_; }

  private:
    struct layer {
        vector mask_bounds;
        vector crop;
        transform motion;
        image_key image;
        float opacity;
        uint32_t parent;
        uint32_t row;
        bool moved;
        bool parent_invisible;
        bool device_pixels;
        bool at_rest;
    };

    void open(const khaoz_canvas_row& row, uint32_t index);
    void close(uint32_t index);
    struct mask_reference {
        uint32_t index;
        uint32_t row;
    };

    [[nodiscard]] image_key mask_binding(mask_reference requested) const;

    passes& recording_;
    scope& scopes_;
    std::span<const khaoz_canvas_picture> pictures_;
    std::span<uint32_t> picture_rows_;
    uint32_t limit_;
    uint32_t target_{};
    size_t depth_{};
    bool invisible_{};
    std::array<layer, KHAOZ_CANVAS_MAX_NESTING> stack_{};
};

} // namespace khaoz::render::canvas
