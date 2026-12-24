#include "cover_objects.hpp"

#include "collision_bake.hpp"
#include "common/fp_scope.hpp"
#include "ground_lattice.hpp"
#include "manifest.hpp"

#include <algorithm>
#include <cmath>
#include <cstddef>
#include <limits>
#include <optional>
#include <string_view>
#include <type_traits>
#include <variant>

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
bool is_door(const nullable_manifest_text& tag) {
    constexpr std::uint32_t small_letter = 0x20;
    const auto same = [](auto unit, char letter) {
        using code = std::make_unsigned_t<decltype(unit)>;
        return (static_cast<code>(unit) | small_letter) == static_cast<unsigned char>(letter);
    };
    return tag && std::visit([&](const auto& units) { return std::ranges::equal(units, door_tag, same); }, *tag);
}

bool has_door(const std::optional<manifest_text_rows>& tags) { return tags && std::ranges::any_of(*tags, is_door); }

void add_object(const fp::FpScope& scope, const placement& placed, float tile_size, cover_objects& into) {
    const auto& [archetype, object] = placed;
    const auto area = footprint(archetype, object);
    for (auto& [plane, solid, roofed, doors] : into.planes) {
        if (archetype.is_roof && object.plane > plane)
            roofed.mark(area);
        if (object.plane != plane)
            continue;
        if (archetype.collision == collision_kind::solid)
            solid.mark(area);
        if (has_door(object.tags) || has_door(archetype.tags))
            doors.push_back(world_anchor(scope, placed, tile_size));
    }
}

} // namespace

tile_window sampled_window(const fp::FpScope& scope, const product_view& view, region_coord region) noexcept {
    const auto origin = region_origin(view, region);
    const auto tile_at = [&](std::int64_t edge) {
        const float metres = tile_to_world_x(scope, static_cast<float>(edge), origin.metres_per_tile);
        return truncate_i32(std::floor(world_to_tile_x(scope, metres, origin.metres_per_tile)));
    };
    const auto run_from = [&](std::int32_t first_tile) {
        const auto first = tile_at(first_tile), last = tile_at(std::int64_t{first_tile} + region_edge);
        return tile_run{wrap_add(first, -1), static_cast<std::int32_t>(std::int64_t{last} - first + 3)};
    };
    const auto [west, width] = run_from(origin.x);
    const auto [south, height] = run_from(origin.z);
    return {west, south, width, height};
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
    const tile_bits clear(sampled_window(scope, view, region));
    cover_objects found;
    for (const auto& layer : layers) {
        const auto plane = required_row(layer).plane;
        if (std::ranges::find(found.planes, plane, &cover_exclusions::plane) == found.planes.end())
            found.planes.push_back({plane, clear, clear, {}});
    }
    for (const auto coord : searched) {
        const auto* body = view.resident(coord);
        for (std::size_t slot = 0; body && slot < body->objects.size(); ++slot) {
            const auto* object = object_at(*body, slot, outcome);
            if (!object)
                return {};
            if (const auto* archetype = find_archetype(*view.catalog, object->archetype_id))
                add_object(scope, {*archetype, *object}, view.geometry.tile_size, found);
        }
    }
    return found;
}

} // namespace khaoz::worlddata::tiles
