#include "stand_joins.hpp"

#include <algorithm>
#include <cmath>
#include <limits>

namespace khaoz::worlddata::nav {
namespace {

struct one_block {
    const block_body* body;
    [[nodiscard]] const block_body* at(direction column) const noexcept {
        return in_block(column.x, column.z) ? body : nullptr;
    }
};

/// The most that a height in the column of a stand differs from the one in its middle.
double farthest_rise(const stand_joins<const one_block>& joins, node stand) noexcept {
    double most = 0.0;
    for (const int x : {-1, 1})
        for (const int z : {-1, 1}) {
            const auto [border_x, border_z, corner] = joins.rises(stand, {x, z});
            most = std::max({most, std::abs(border_x), std::abs(border_z), std::abs(corner)});
        }
    return most;
}

} // namespace

// Within a quarter of its column a height is bilinear, so it is farthest from the middle at a border or a corner.
std::vector<float> spread_rests(const block_body& body) {
    const one_block source{&body};
    const stand_joins joins(source);
    std::vector<float> spreads;
    for (int z = 1; z < block_side - 1; ++z)
        for (int x = 1; x < block_side - 1; ++x) {
            const auto stands = body.stand_count(x, z);
            for (unsigned rank = 0; rank < stands; ++rank) {
                const stand_place at{x, z, static_cast<uint8_t>(rank)};
                const auto surface = body.surface_of(at);
                const double most = farthest_rise(joins, {static_cast<int32_t>(rank), x, z});
                if (most == 0.0)
                    continue;
                const double rounding = (std::abs(static_cast<double>(body.resting(surface))) + most) * 0x1p-22;
                spreads.resize(body.columns().size());
                spreads[surface] =
                    std::nextafter(static_cast<float>(most + rounding), std::numeric_limits<float>::infinity());
            }
        }
    return spreads;
}

} // namespace khaoz::worlddata::nav
