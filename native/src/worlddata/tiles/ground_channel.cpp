#include "ground_channel.hpp"

#include "common/fp_scope.hpp"
#include "ground_lattice.hpp"
#include "ground_triangles.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <memory>
#include <span>
#include <vector>

namespace khaoz::worlddata::tiles {
namespace {

struct ground_rows {
    std::array<cell_desc, ground_channel::stride * ground_channel::stride> cells{};
    std::vector<ground_triangle> triangles;
    ground_channel channel;

    ground_rows(std::uint64_t generation, tile_origin origin) noexcept : channel{generation, origin, cells, {}} {}
    ground_rows(const ground_rows&) = delete;
    ground_rows& operator=(const ground_rows&) = delete;
};

/// The cut leaves out what an undrawn cell stores.
void read_stored(const product_view& view, tile_coord tile, cell_desc& cell, product_outcome& outcome) {
    cell.overlay = tile_value(view, tile, overlay_layer, outcome);
    cell.settings = tile_value(view, tile, settings_layer, outcome);
    cell.authored_shape = tile_value(view, tile, overlay_shape_layer, outcome);
    cell.raw_rotation = tile_value(view, tile, overlay_rotation_layer, outcome);
}

} // namespace

std::shared_ptr<const ground_channel> build_ground_channel(const fp::FpScope& scope, const product_view& view,
                                                           std::uint64_t generation, region_coord region,
                                                           std::int32_t plane, product_outcome& outcome) {
    constexpr auto first = -ground_channel::halo, last = region_edge + ground_channel::halo - 1;
    const auto origin = region_origin(view, region);
    const auto rows = std::make_shared<ground_rows>(generation, origin);
    std::array<ground_triangle, 4> cut{};
    std::size_t next = 0;
    for (auto z = first; z <= last; ++z)
        for (auto x = first; x <= last; ++x) {
            auto& cell = rows->cells.at(next++);
            const auto tile_x = far_edge(origin.x, x), tile_z = far_edge(origin.z, z);
            if (!tile_x || !tile_z)
                continue;
            const tile_coord tile{*tile_x, *tile_z, plane};
            cell = describe_ground(scope, view, tile, false, origin, cut, outcome);
            if (cell.drawable)
                cell.triangle_offset = static_cast<std::uint32_t>(rows->triangles.size());
            else
                read_stored(view, tile, cell, outcome);
            if (outcome.failed())
                return nullptr;
            const auto own = std::span(cut).first(cell.triangle_count);
            rows->triangles.insert(rows->triangles.end(), own.begin(), own.end());
        }
    rows->triangles.shrink_to_fit();
    rows->channel.triangles = rows->triangles;
    return {rows, &rows->channel};
}

} // namespace khaoz::worlddata::tiles
