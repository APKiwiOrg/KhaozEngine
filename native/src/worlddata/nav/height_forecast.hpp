#pragma once

#include "block_facts.hpp"

namespace khaoz::worlddata::nav {

/// A difference with its sign in the lowest bit, so that small ones on both sides of zero have empty upper bytes.
[[nodiscard]] constexpr uint32_t folded(uint32_t difference) noexcept {
    return difference << 1u ^ (0u - (difference >> 31u));
}
[[nodiscard]] constexpr uint32_t unfolded(uint32_t value) noexcept { return value >> 1u ^ (0u - (value & 1u)); }

struct surface_place {
    std::size_t column;
    unsigned in_column;
};

/// Foretells the bits of the next height: of the lowest surface of a column from the one at the same X before it, and
/// of the others from the surface below.
class height_forecast {
  public:
    [[nodiscard]] uint32_t next(surface_place at) const noexcept {
        if (at.in_column != 0)
            return below_;
        const auto before = lowest_[at.column % block_side];
        return before != 0 ? before : last_;
    }
    void saw(surface_place at, uint32_t bits) noexcept {
        below_ = bits;
        if (at.in_column == 0)
            last_ = lowest_[at.column % block_side] = bits;
    }

  private:
    std::array<uint32_t, block_side> lowest_{};
    uint32_t last_{}, below_{};
};

} // namespace khaoz::worlddata::nav
