#pragma once

#include "canvas_scope.hpp"

#include <cstddef>
#include <vector>

namespace khaoz::render::canvas {

enum class quad_kind : uint8_t {
    exact,
    plain,
    frame,
    picture,
    color,
    gradient,
    shadow_y,
    frame_sample,
    picture_sample
};
enum class quad_mode : uint8_t { normal, whole, reference };

struct alignas(16) quad {
    vector bounds;
    uint32_t row;
    quad_kind kind;
    std::array<uint8_t, 3> padding{};
    uint32_t part{};
    uint32_t reserved{};
    vector data{};
};

static_assert(sizeof(quad) == 48);
static_assert(offsetof(quad, row) == 16);
static_assert(offsetof(quad, kind) == 20);
static_assert(offsetof(quad, part) == 24);
static_assert(offsetof(quad, data) == 32);

class canvas_quads {
  public:
    void clear() noexcept { pieces_.clear(); }
    void reserve(size_t rows) { pieces_.reserve(rows); }
    struct tables {
        std::span<const clip> clips;
        std::span<const khaoz_canvas_fill> fills;
    };

    struct source {
        uint32_t row;
        uint32_t sampler;
    };

    void append(const instance& item, source draw, quad_mode mode, tables lookups);
    [[nodiscard]] std::span<const quad> pieces() const noexcept { return pieces_; }

  private:
    enum class frame_mode : uint8_t { tiles, repeat, point };
    [[nodiscard]] bool frame(const instance& item, const quad& whole, const vector& middle, frame_mode mode);
    [[nodiscard]] bool box(const instance& item, const quad& whole, const vector& inside_clip,
                           std::span<const khaoz_canvas_fill> fills);
    [[nodiscard]] bool shadow(const instance& item, const quad& whole, const vector& inside_clip);
    std::vector<quad> pieces_;
};

} // namespace khaoz::render::canvas
