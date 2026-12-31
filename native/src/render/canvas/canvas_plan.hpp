#pragma once

#include "khaoz/khaoz_canvas.h"

#include <array>
#include <exception>
#include <span>
#include <vector>

namespace khaoz::render::canvas {

inline constexpr float coordinate_limit = 1.0e7F;

struct input_failure final : std::exception {
    explicit input_failure(khaoz_canvas_reason reason, uint32_t row = KHAOZ_CANVAS_NO_ROW) noexcept
        : reason(reason), row(row) {}

    [[nodiscard]] const char* what() const noexcept override { return "The canvas refused its input"; }

    khaoz_canvas_reason reason;
    uint32_t row;
};

using vector = std::array<float, 4>;

struct alignas(16) instance {
    vector bounds;
    vector color;
};

struct alignas(16) view {
    float inverse_width;
    float inverse_height;
    float origin_x;
    float origin_y;
};

static_assert(sizeof(khaoz_canvas_row) == 128);
static_assert(sizeof(instance) == 32);
static_assert(sizeof(view) == 16);

class plan {
  public:
    void read(std::span<const khaoz_canvas_row> rows);
    [[nodiscard]] std::span<const instance> instances() const noexcept { return instances_; }

  private:
    std::vector<instance> instances_;
};

} // namespace khaoz::render::canvas
