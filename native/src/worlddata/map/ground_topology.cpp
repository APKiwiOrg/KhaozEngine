#include "ground_topology.hpp"

#include <cstdlib>

namespace khaoz::worlddata::map {
namespace {

using enum refusal_reason;

constexpr std::uint8_t invalid_resolution = 2;
constexpr std::uint8_t diagonal_half = 1;
constexpr std::uint8_t corner_quarter = 2;
constexpr std::uint8_t corner_three_quarter = 3;
constexpr std::uint8_t force_sw_ne = 1;
constexpr std::uint8_t force_nw_se = 2;

refusal bad_shape(cell_shape shape) noexcept {
    const bool rotation = shape.rotation > 3;
    const bool cut = shape.cut > corner_three_quarter;
    auto error = refusal(rotation ? value_outside_range : schema_enum_unsupported)
                     .resolution_status(invalid_resolution)
                     .field_path(rotation ? "rotation"
                                 : cut    ? "cut"
                                          : "topology")
                     .actual_integer(rotation ? shape.rotation
                                     : cut    ? shape.cut
                                              : shape.topology);
    if (rotation)
        return error.minimum_integer(0).maximum_integer(3);
    return error.enum_type(cut ? "MapOverlayCut" : "MapCellTopology");
}

void corner_cut(std::uint8_t rotation, bool three_quarter, cell_triangles& into) noexcept {
    using enum lattice_point;
    struct corner_points {
        lattice_point corner, along_x, along_z, opposite, mid_x, mid_z;
    };
    constexpr std::array<corner_points, 4> table{{{sw, se, nw, ne, mid_s, mid_w},
                                                  {nw, ne, sw, se, mid_n, mid_w},
                                                  {ne, nw, se, sw, mid_n, mid_e},
                                                  {se, sw, ne, nw, mid_s, mid_e}}};
    const auto& [corner, along_x, along_z, opposite, mid_x, mid_z] = table[rotation & 3U];
    into[0] = {corner, mid_x, mid_z, !three_quarter};
    into[1] = {mid_x, along_x, opposite, three_quarter};
    into[2] = {mid_x, opposite, along_z, three_quarter};
    into[3] = {mid_x, along_z, mid_z, three_quarter};
}

} // namespace

std::variant<bool, refusal> split_sw_ne(cell_corners heights, cell_shape shape) noexcept {
    if (shape.rotation > 3 || shape.cut > corner_three_quarter || shape.topology > force_nw_se)
        return bad_shape(shape);
    const bool even = shape.rotation % 2 == 0;
    if (shape.topology != 0) {
        const bool forced = shape.topology == force_sw_ne;
        if (shape.cut == diagonal_half && forced != even)
            return refusal(surface_forced_topology_conflict)
                .field_path("topology")
                .actual_integer(shape.topology)
                .enum_type("MapCellTopology");
        return forced;
    }
    if (shape.cut == diagonal_half)
        return even;
    const auto rising = std::int64_t{heights.sw} - heights.ne;
    const auto falling = std::int64_t{heights.se} - heights.nw;
    return std::llabs(rising) <= std::llabs(falling);
}

std::size_t triangulate(std::uint8_t cut, std::uint8_t rotation, bool split, cell_triangles& into) noexcept {
    using enum lattice_point;
    std::size_t count = 2;
    if (cut == corner_quarter || cut == corner_three_quarter) {
        corner_cut(rotation, cut == corner_three_quarter, into);
        count = 4;
    } else {
        const bool first = cut != diagonal_half || rotation == (split ? 2 : 3);
        const bool second = cut != diagonal_half || !first;
        into[0] = {sw, se, split ? ne : nw, first};
        into[1] = split ? lattice_triangle{sw, ne, nw, second} : lattice_triangle{se, ne, nw, second};
    }
    for (std::size_t i = 0; i < count; ++i) {
        const auto t = into[i];
        const auto a = local_twice(t.a), b = local_twice(t.b), c = local_twice(t.c);
        if ((b.x - a.x) * (c.z - a.z) - (c.x - a.x) * (b.z - a.z) < 0)
            into[i] = {t.a, t.c, t.b, t.overlay};
    }
    return count;
}

std::optional<edge_run> edge_of(lattice_point from, lattice_point to) noexcept {
    const auto a = local_twice(from), b = local_twice(to);
    if (a.z == b.z && (a.z == 0 || a.z == 2))
        return edge_run{a.z == 0 ? cell_edge::south : cell_edge::north, a.x, b.x};
    if (a.x == b.x && (a.x == 0 || a.x == 2))
        return edge_run{a.x == 0 ? cell_edge::west : cell_edge::east, a.z, b.z};
    return std::nullopt;
}

std::size_t count_children(const lattice_triangle& parent, edge_segments segments) noexcept {
    const std::array sides{std::pair{parent.a, parent.b}, std::pair{parent.b, parent.c}, std::pair{parent.c, parent.a}};
    std::size_t inserted = 0;
    for (const auto& [from, to] : sides) {
        const auto run = edge_of(from, to);
        if (!run)
            continue;
        const std::int32_t k = segments[static_cast<std::size_t>(run->edge)];
        for (std::int32_t i = 1; i < k; ++i)
            inserted += between(i, k, *run) ? 1 : 0;
    }
    return inserted == 0 ? 1 : 3 + inserted;
}

} // namespace khaoz::worlddata::map
