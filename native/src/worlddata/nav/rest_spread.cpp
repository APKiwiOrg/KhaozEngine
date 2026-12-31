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
    for (const int x : {-1, 1}) {
        most = std::max(
            {most, std::abs(joins.rise_at_border(stand, {x, 0})), std::abs(joins.rise_at_border(stand, {0, x}))});
        for (const int z : {-1, 1})
            most = std::max(most, std::abs(joins.rise_at_corner(stand, {x, z})));
    }
    return most;
}

/// The same rise where steps join a stand with one of its rank in every column beside it, as on most ground.
double farthest_rise_on_open_ground(const block_body& body, stand_place at) noexcept {
    const auto rests = [&](int x, int z) -> double {
        return body.resting(body.surface_of({at.x + x, at.z + z, at.rank}));
    };
    const double own = rests(0, 0), west = rests(-1, 0), east = rests(1, 0), north = rests(0, -1), south = rests(0, 1);
    const auto border = [&](double side) { return std::abs(side - own) * 0.5; };
    const auto corner = [&](double along_x, double along_z, double across) {
        return std::abs((own + along_x + along_z + across) / 4.0 - own);
    };
    return std::max({border(west), border(east), border(north), border(south), corner(west, north, rests(-1, -1)),
                     corner(east, north, rests(1, -1)), corner(west, south, rests(-1, 1)),
                     corner(east, south, rests(1, 1))});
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
                const bool open = body.steps(surface) == 0xffu && !body.noted(surface);
                const double most = open ? farthest_rise_on_open_ground(body, at)
                                         : farthest_rise(joins, {static_cast<int32_t>(rank), x, z});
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
