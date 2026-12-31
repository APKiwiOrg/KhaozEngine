#pragma once

#include "collision_bake.hpp"
#include "collision_map.hpp"
#include "movement.hpp"

#include <array>
#include <cstdint>

namespace khaoz::worlddata::tiles {
namespace collision_marks {

using namespace collision_flag;

/// The bit on an object's own tile, the step to the tile behind that wall or corner and the bit there.
struct mirrored_bit {
    std::uint16_t own;
    std::int32_t dx, dz;
    std::uint16_t mirror;
};

/// Indexed by quarter turn. The wall corner of a turn stands between the wall of that turn and the next one.
constexpr std::array walls{mirrored_bit{wall_w, -1, 0, wall_e}, mirrored_bit{wall_n, 0, 1, wall_s},
                           mirrored_bit{wall_e, 1, 0, wall_w}, mirrored_bit{wall_s, 0, -1, wall_n}};
constexpr std::array corners{mirrored_bit{corner_nw, -1, 1, corner_se}, mirrored_bit{corner_ne, 1, 1, corner_sw},
                             mirrored_bit{corner_se, 1, -1, corner_nw}, mirrored_bit{corner_sw, -1, -1, corner_ne}};

void mark_both(auto& canvas, tile_coord tile, const mirrored_bit& bit) {
    canvas.mark(tile, bit.own);
    canvas.mark({wrap_add(tile.x, bit.dx), wrap_add(tile.z, bit.dz), tile.plane}, bit.mirror);
}

void block_area(auto& canvas, const tile_rect& area, std::int32_t plane, region_coord region,
                product_outcome& outcome) {
    const auto z1 = rect_z1(area, region, outcome);
    // The managed loop reads the X edge only when it has a row.
    if (outcome.failed() || area.z >= z1)
        return;
    const auto x1 = rect_x1(area, region, outcome);
    if (!outcome.failed() && area.x < x1)
        canvas.block(area, plane);
}

void apply_collision_object(const catalog_archetype& archetype, const object_ref& object, region_coord region,
                            auto& canvas, product_outcome& outcome) {
    if (static_cast<std::uint32_t>(object.plane) >= static_cast<std::uint32_t>(canvas.plane_count()))
        return;
    const tile_coord anchor{object.x, object.z, object.plane};
    const auto turn = static_cast<std::uint32_t>(object.rotation) % walls.size();
    switch (archetype.collision) {
    case collision_kind::none:
        break;
    case collision_kind::solid:
        block_area(canvas, footprint(archetype, object), object.plane, region, outcome);
        break;
    case collision_kind::diagonal:
        canvas.mark(anchor, blocked_flags);
        break;
    case collision_kind::wall:
        mark_both(canvas, anchor, walls.at(turn));
        break;
    case collision_kind::wall_corner:
        mark_both(canvas, anchor, walls.at(turn));
        mark_both(canvas, anchor, walls.at((turn + 1) % walls.size()));
        mark_both(canvas, anchor, corners.at(turn));
        break;
    }
}

} // namespace collision_marks
} // namespace khaoz::worlddata::tiles
