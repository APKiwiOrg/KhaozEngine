#pragma once

#include "canvas_transform.hpp"
#include "khaoz/khaoz_canvas.h"

#include <array>
#include <exception>
#include <span>

namespace khaoz::render::canvas {

inline constexpr float coordinate_limit = 1.0e7F;
inline constexpr uint32_t layer_composite = 0x100u;

struct input_failure final : std::exception {
    explicit input_failure(khaoz_canvas_reason reason, uint32_t row = KHAOZ_CANVAS_NO_ROW) noexcept
        : reason(reason), row(row) {}

    [[nodiscard]] const char* what() const noexcept override { return "The canvas refused its input"; }

    khaoz_canvas_reason reason;
    uint32_t row;
};

struct alignas(16) instance {
    vector bounds;
    vector geometry;
    vector radii;
    vector color;
    vector parameters;
    std::array<vector, 3> extra;
    std::array<uint32_t, 4> meta;
    transform mapping{};
    transform inverse{};
    std::array<uint32_t, 4> scope_meta{};
};

static_assert(sizeof(khaoz_canvas_row) == 128);
static_assert(sizeof(instance) == 224);
static_assert(sizeof(khaoz_canvas_fill) == 208);

[[nodiscard]] bool bounded(float coordinate) noexcept;
void require_coordinates(std::span<const float> values, uint32_t index);
void require_sampler(const khaoz_canvas_picture& picture, uint32_t index);
[[nodiscard]] bool make_primitive(const khaoz_canvas_row& row, uint32_t index, instance& output);
void fit_frame_margins(instance& output, point size) noexcept;
void snap_primitive(instance& output) noexcept;
void require_fill(const khaoz_canvas_fill& fill, uint32_t index);

} // namespace khaoz::render::canvas
