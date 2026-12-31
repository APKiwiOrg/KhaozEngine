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
    explicit scope(std::vector<clip>& clips) noexcept : clips_(clips) {}
    [[nodiscard]] bool read(const khaoz_canvas_row& row, uint32_t index);
    void finish() const;
    void place(instance& primitive) const;

  private:
    struct level {
        transform mapping;
        transform inverse;
        vector bounds{};
        uint32_t clip_index{};
        uint32_t row{};
        uint32_t kind{};
    };

    struct marker {
        uint32_t kind;
        uint32_t row;
    };

    void push(marker control);
    void push_clip(const khaoz_canvas_row& row, uint32_t index);
    void push_transform(const khaoz_canvas_row& row, uint32_t index);
    void pop(marker control);

    std::vector<clip>& clips_;
    level current_{};
    std::array<level, KHAOZ_CANVAS_MAX_NESTING> ancestors_{};
    size_t depth_{};
};

} // namespace khaoz::render::canvas
