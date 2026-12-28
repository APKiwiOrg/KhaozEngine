#include "cover_objects.hpp"

#include "collision_bake.hpp"
#include "common/fp_scope.hpp"
#include "ground_lattice.hpp"
#include "manifest.hpp"
#include "version_facts.hpp"

#include <algorithm>
#include <cmath>
#include <cstddef>
#include <cstdlib>
#include <limits>
#include <string_view>
#include <type_traits>

namespace khaoz::worlddata::tiles {
namespace {

constexpr std::int64_t past_last_tile = std::int64_t{std::numeric_limits<std::int32_t>::max()} + 1,
                       world_tiles = 2 * past_last_tile;

constexpr std::string_view door_tag = "door";

struct tile_run {
    std::int32_t start, size;
};

/// Hands on the part of a run that lies in a window, from its start. The second turn finds what is behind the last
/// tile.
template <class Visit> void visit_part(tile_run window, tile_run run, Visit visit) {
    const std::int64_t first = run.start, last = std::min(first + run.size, past_last_tile);
    for (const auto turn : {std::int64_t{0}, world_tiles}) {
        const auto inside = [&](std::int64_t tile) {
            return std::clamp(tile + turn - window.start, std::int64_t{0}, std::int64_t{window.size});
        };
        if (const auto from = inside(first), to = inside(last); from < to)
            visit(from, to);
    }
}

/// As OrdinalIgnoreCase. Only a small letter and its capital, which differ in one bit, fold to one of these four, so
/// UTF-8 and raw units compare alike.
bool is_door(const text_ref& tag) {
    constexpr std::uint32_t small_letter = 0x20;
    const auto same = [](auto unit, char letter) {
        using code = std::make_unsigned_t<decltype(unit)>;
        return (static_cast<code>(unit) | small_letter) == static_cast<unsigned char>(letter);
    };
    if (const auto* bytes = tag.bytes())
        return std::ranges::equal(*bytes, door_tag, same);
    const auto* units = tag.units();
    return units && std::ranges::equal(*units, door_tag, same);
}

bool has_door(const tags_ref& tags) { return std::ranges::any_of(tags.texts(), is_door); }

/// Rounding keeps the order of distances, so no point of the area is closer than the one that its edges clamp to.
bool reaches(const fp::FpScope& scope, planar_point door, float clearance, const cover_area& area) noexcept {
    const planar_point nearest{std::clamp(door.x, area.min_x, area.max_x), std::clamp(door.z, area.min_z, area.max_z)};
    return planar_distance(scope, nearest, door) < clearance;
}

void add_object(const fp::FpScope& scope, const placement& placed, float tile_size, cover_objects& into) {
    const auto& [archetype, object] = placed;
    const auto area = footprint(archetype, object);
    for (auto& [plane, clearance, solid, roofed, doors] : into.planes) {
        if (archetype.is_roof && object.plane > plane)
            roofed.mark(area);
        if (object.plane != plane)
            continue;
        if (archetype.collision == collision_kind::solid)
            solid.mark(area);
        if (has_door(object.tags) || has_door(tags_ref(archetype.tags)))
            doors.push_back(world_anchor(scope, placed, tile_size));
    }
}

} // namespace

cover_area area_of(const fp::FpScope& scope, const product_view& view, region_coord region) noexcept {
    const auto [x, z, metres] = region_origin(view, region);
    const auto end_of = [](std::int32_t origin) { return static_cast<float>(std::int64_t{origin} + region_edge); };
    return {tile_to_world_x(scope, static_cast<float>(x), metres), tile_to_world_z(scope, end_of(z), metres),
            tile_to_world_x(scope, end_of(x), metres), tile_to_world_z(scope, static_cast<float>(z), metres)};
}

tile_window sampled_window(const fp::FpScope& scope, const product_view& view, region_coord region) noexcept {
    const auto area = area_of(scope, view, region);
    const float metres = view.geometry.tile_size;
    const auto between = [](float first_edge, float last_edge) {
        const auto first = truncate_i32(std::floor(first_edge)), last = truncate_i32(std::floor(last_edge));
        return tile_run{wrap_add(first, -1), static_cast<std::int32_t>(std::int64_t{last} - first + 3)};
    };
    const auto [west, width] =
        between(world_to_tile_x(scope, area.min_x, metres), world_to_tile_x(scope, area.max_x, metres));
    const auto [south, height] =
        between(world_to_tile_z(scope, area.max_z, metres), world_to_tile_z(scope, area.min_z, metres));
    return {west, south, width, height};
}

float planar_distance(const fp::FpScope&, planar_point from, planar_point to) noexcept {
    const float x = from.x - to.x, z = from.z - to.z;
    return std::sqrt(x * x + z * z);
}

bool anchor_range::holds(std::int32_t x, std::int32_t z) const noexcept {
    const auto within = [&](std::int32_t tile, std::int32_t first, std::int32_t size) {
        const std::int64_t past = static_cast<std::uint32_t>(tile) - static_cast<std::uint32_t>(first);
        return past < size + reach_ || past >= world_tiles - reach_;
    };
    return within(x, window_.west, window_.width) && within(z, window_.south, window_.height);
}

anchor_range anchors_around(const fp::FpScope&, const product_view& view, const foliage_rows& layers,
                            const tile_window& window) {
    double clearance = 0.0;
    for (const auto& layer : layers)
        clearance = std::max(clearance, double{required_row(layer).door_clearance});
    clearance = std::ceil(clearance / double{view.geometry.tile_size});
    // The two tiles are spare.
    const auto reach =
        longest_side(*view.catalog) + 2 +
        (clearance < static_cast<double>(world_tiles) ? static_cast<std::int64_t>(clearance) : world_tiles);
    // A door is measured in float metres, which are off by up to one tile in each 2^22 from zero.
    constexpr std::int64_t exact_tiles = 1'048'576;
    const auto farthest = std::max(std::abs(std::int64_t{window.west}), std::abs(std::int64_t{window.south})) +
                          std::max(window.width, window.height) + reach;
    return {window, reach + farthest / exact_tiles};
}

tile_bits::tile_bits(const tile_window& window)
    : window_(window), bits_(static_cast<std::size_t>(window.width) * static_cast<std::size_t>(window.height)) {}

void tile_bits::mark(const tile_rect& area) {
    const auto [west, south, width, height] = window_;
    visit_part({south, height}, {area.z, area.height}, [&](std::int64_t first_row, std::int64_t last_row) {
        visit_part({west, width}, {area.x, area.width}, [&](std::int64_t first, std::int64_t last) {
            for (auto row = first_row; row < last_row; ++row)
                std::fill_n(bits_.begin() + static_cast<std::ptrdiff_t>(row * width + first), last - first, true);
        });
    });
}

bool tile_bits::holds(tile_coord tile) const {
    const auto column = static_cast<std::uint32_t>(tile.x) - static_cast<std::uint32_t>(window_.west);
    const auto row = static_cast<std::uint32_t>(tile.z) - static_cast<std::uint32_t>(window_.south);
    const auto width = static_cast<std::uint32_t>(window_.width);
    return column < width && row < static_cast<std::uint32_t>(window_.height) &&
           bits_[std::size_t{row} * width + column];
}

const cover_exclusions& cover_objects::on(std::int32_t plane) const& {
    const auto found = std::ranges::find(planes, plane, &cover_exclusions::plane);
    return planes.at(static_cast<std::size_t>(found - planes.begin()));
}

cover_objects collect_cover_objects(const fp::FpScope& scope, const product_view& view, const foliage_rows& layers,
                                    region_coord region, std::span<const region_coord> searched,
                                    product_outcome& outcome) {
    const auto window = sampled_window(scope, view, region);
    const auto anchors = anchors_around(scope, view, layers, window);
    const tile_bits clear(window);
    cover_objects found;
    for (const auto& row : layers) {
        const auto& layer = required_row(row);
        const auto known = std::ranges::find(found.planes, layer.plane, &cover_exclusions::plane);
        if (known == found.planes.end())
            found.planes.push_back({layer.plane, layer.door_clearance, clear, clear, {}});
        else
            known->door_clearance = std::max(known->door_clearance, layer.door_clearance);
    }
    for (const auto coord : searched) {
        const auto* body = view.resident(coord);
        for (std::size_t slot = 0; body && slot < object_count(*body); ++slot) {
            const auto held = object_at(*body, slot, outcome);
            if (!held)
                return {};
            const auto object = borrowed(held);
            // Before the search for the key, which would cost more than the rest when every region is searched.
            if (!anchors.holds(object.x, object.z))
                continue;
            if (const auto* archetype = find_archetype(*view.catalog, object.archetype_id))
                add_object(scope, {*archetype, object}, view.geometry.tile_size, found);
        }
    }
    const auto area = area_of(scope, view, region);
    for (auto& taken : found.planes)
        std::erase_if(taken.doors,
                      [&](planar_point door) { return !reaches(scope, door, taken.door_clearance, area); });
    return found;
}

} // namespace khaoz::worlddata::tiles
