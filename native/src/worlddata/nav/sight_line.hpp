#pragma once

#include "map.hpp"

namespace khaoz::worlddata::nav {

struct sight_ends {
    ground_point from, to;
};

/// Whether a body of one radius sees one point of a plain grid from another: each cell that the line between them
/// touches must be open to it. The two end cells are not asked. An exact corner is passed along X first.
class sight_line {
  public:
    sight_line(const layer& grid, float radius, const sight_ends& ends) noexcept;
    [[nodiscard]] bool done() const noexcept { return left_ == 0; }
    [[nodiscard]] bool clear() const noexcept { return clear_; }
    /// Tests up to that many cells. Returns how many it took.
    uint64_t step(uint64_t cells) noexcept;

  private:
    struct axis {
        int32_t cell{}, direction{};
        float next{std::numeric_limits<float>::infinity()}, stride{std::numeric_limits<float>::infinity()};

        // Returns how many cells the line crosses on this axis.
        uint64_t start(float from, float to, float cell_size) noexcept;
        void advance() noexcept;
    };

    const layer* grid_;
    float radius_;
    axis x_, z_;
    uint64_t left_{};
    bool clear_{true};
};

} // namespace khaoz::worlddata::nav
