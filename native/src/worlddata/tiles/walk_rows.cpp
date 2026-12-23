#include "walk_rows.hpp"

#include "common/fp_scope.hpp"
#include "ground_lattice.hpp"
#include "placement.hpp"

#include <algorithm>
#include <cmath>
#include <cstddef>
#include <limits>
#include <map>
#include <optional>
#include <span>
#include <stdexcept>
#include <string>
#include <utility>

namespace khaoz::worlddata::tiles {
namespace {

/// A bound on the search window of a query, not on content.
constexpr std::int32_t highest_reach = 4096;

using surface_slots = std::span<const std::optional<catalog_surface>>;

/// Empty for an archetype without a list, which the managed queries treat like an empty one.
surface_slots slots_of(const catalog_archetype& archetype) noexcept {
    return archetype.walk_surfaces ? surface_slots(*archetype.walk_surfaces) : surface_slots{};
}

/// Mesh metres about the anchor, before the turn.
struct mesh_extents {
    float min_x, max_x, min_z, max_z;

    /// A NaN is out of order.
    [[nodiscard]] bool ordered() const noexcept { return min_x <= max_x && min_z <= max_z; }
};

/// A missing extent takes half of the footprint as it is before the turn.
mesh_extents extents_of(const catalog_archetype& archetype, const catalog_surface& surface, float tile_size) noexcept {
    const float half_x = static_cast<float>(archetype.size_x) * tile_size * 0.5F;
    const float half_z = static_cast<float>(archetype.size_z) * tile_size * 0.5F;
    return {surface.min_x.value_or(-half_x), surface.max_x.value_or(half_x), surface.min_z.value_or(-half_z),
            surface.max_z.value_or(half_z)};
}

std::uint32_t narrow(std::size_t count) {
    if (count > std::numeric_limits<std::uint32_t>::max())
        throw std::length_error("A walk product counts in 32 bits");
    return static_cast<std::uint32_t>(count);
}

/// Where the mesh of one object stands.
struct walk_anchor {
    vec3 world;
    planar_point local;
    basis turn;
};

class walk_table {
  public:
    walk_table(const fp::FpScope& scope, const version& snapshot, region_coord region)
        : scope_(scope), view_(product_view_of(snapshot, product_need::catalog)), region_(region) {}

    /// Stops at the first failure.
    void add(std::size_t slot, const region_object& object, product_outcome& outcome) {
        const auto* archetype = find_archetype(*view_.catalog, object.archetype_id);
        const auto slots = archetype ? slots_of(*archetype) : surface_slots{};
        if (slots.empty())
            return;
        const placement placed{*archetype, object};
        walk_descriptor row{};
        row.source = {region_, object.plane, narrow(slot), 0};
        row.object_id = object.id;
        row.archetype_key = key_of(*archetype);
        row.anchor_tile = {object.x, object.z, object.plane};
        const auto turned = rotated_dimensions(*archetype, object.rotation);
        row.rotated_size_x = turned.x;
        row.rotated_size_z = turned.z;
        std::optional<walk_anchor> anchored;
        for (const auto& surface : slots) {
            auto& added = product_.surfaces.emplace_back(row);
            ++row.source.surface_slot;
            if (!surface)
                continue;
            const auto extents = extents_of(*archetype, *surface, view_.geometry.tile_size);
            if (!extents.ordered())
                continue;
            if (!anchored)
                anchored = locate(placed, outcome);
            if (outcome.failed())
                return;
            fill(added, *anchored, extents, surface->height);
            added.roof = archetype->is_roof;
        }
    }

    [[nodiscard]] walk_product finish() && {
        std::ranges::sort(product_.anchor_taps);
        const auto repeats = std::ranges::unique(product_.anchor_taps);
        product_.anchor_taps.erase(repeats.begin(), repeats.end());
        return std::move(product_);
    }

  private:
    static void fill(walk_descriptor& row, const walk_anchor& at, const mesh_extents& extents, float height) noexcept {
        row.mesh_min_x = extents.min_x;
        row.mesh_max_x = extents.max_x;
        row.mesh_min_z = extents.min_z;
        row.mesh_max_z = extents.max_z;
        row.anchor_local_x = at.local.x;
        row.anchor_local_z = at.local.z;
        row.legacy_world_x = at.world.x;
        row.legacy_world_z = at.world.z;
        row.anchor_y = at.world.y;
        row.local_height = height;
        row.top_y = at.world.y + height;
        row.cos_yaw = at.turn.cos;
        row.sin_yaw = at.turn.sin;
        row.valid = true;
    }

    walk_anchor locate(const placement& placed, product_outcome& outcome) {
        const auto tile_size = view_.geometry.tile_size;
        const auto world = anchor(scope_, *view_.snapshot, placed.archetype, placed.object, outcome);
        if (outcome.failed())
            return {};
        std::vector<region_coord> regions;
        add_bilinear_regions(scope_, view_, {world.x, world.z, placed.object.plane}, regions);
        for (const auto region : regions)
            product_.anchor_taps.push_back(tile_key(region_kind, region));
        const tile_origin origin{wrap_multiply(region_.rx, region_edge), wrap_multiply(region_.rz, region_edge),
                                 tile_size};
        return {world, local_anchor(scope_, placed, origin), planar_basis(scope_, placed)};
    }

    text_range key_of(const catalog_archetype& archetype) {
        const auto [found, added] = keys_.try_emplace(&archetype);
        if (added) {
            const auto key = ordinal_key(archetype.key).value_or(std::u16string{});
            auto& text = product_.text_utf16le;
            found->second = {narrow(text.size()), narrow(key.size() * 2), true};
            for (const char16_t unit : key) {
                text.push_back(static_cast<std::uint8_t>(unit & 0xffU));
                text.push_back(static_cast<std::uint8_t>(unit >> 8U));
            }
        }
        return found->second;
    }

    const fp::FpScope& scope_;
    product_view view_;
    region_coord region_;
    walk_product product_;
    std::map<const catalog_archetype*, text_range> keys_;
};

} // namespace

walk_product build_walk_rows(const fp::FpScope& scope, const version& snapshot, region_coord region, std::int32_t plane,
                             product_outcome& outcome) {
    const auto view = product_view_of(snapshot, product_need::catalog);
    product_outcome outside;
    const auto* body = check_plane(view, plane, outside) ? view.resident(region) : nullptr;
    const auto walkable = [](const catalog_archetype& archetype) { return !slots_of(archetype).empty(); };
    if (!body || std::ranges::none_of(view.catalog->archetypes, walkable))
        return {};
    walk_table table(scope, snapshot, region);
    for (std::size_t slot = 0; slot < body->objects.size(); ++slot) {
        const auto* object = object_at(*body, slot, outcome);
        if (object && object->plane == plane)
            table.add(slot, *object, outcome);
        if (outcome.failed())
            return {};
    }
    return std::move(table).finish();
}

std::int32_t walk_reach(const fp::FpScope&, const version& snapshot) {
    const auto view = product_view_of(snapshot, product_need::catalog);
    const float tile_size = view.geometry.tile_size;
    bool any = false;
    std::int32_t side = 0;
    float radius = 0.0F;
    for (const auto& archetype : view.catalog->archetypes) {
        const auto slots = slots_of(archetype);
        if (slots.empty())
            continue;
        any = true;
        side = std::max({side, archetype.size_x, archetype.size_z});
        for (const auto& surface : slots) {
            if (!surface)
                continue;
            const auto extents = extents_of(archetype, *surface, tile_size);
            const float x = maximum_f32(std::abs(extents.min_x), std::abs(extents.max_x));
            const float z = maximum_f32(std::abs(extents.min_z), std::abs(extents.max_z));
            const float corner = std::sqrt(x * x + z * z);
            // A NaN corner does not count, as in the managed comparison.
            if (corner > radius)
                radius = corner;
        }
    }
    if (!any)
        return -1;
    const double tiles = std::ceil(double{radius} / double{tile_size}) + side + 1;
    if (!(tiles < highest_reach))
        return highest_reach;
    // Only a negative tile size reaches this, where the managed cast saturates.
    constexpr auto lowest = std::numeric_limits<std::int32_t>::min();
    return tiles <= lowest ? lowest : static_cast<std::int32_t>(tiles);
}

} // namespace khaoz::worlddata::tiles
