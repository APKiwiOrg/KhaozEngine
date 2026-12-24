#include "walk_rows.hpp"

#include "common/fp_scope.hpp"
#include "ground_lattice.hpp"
#include "placement.hpp"
#include "row_tally.hpp"
#include "walk_extents.hpp"

#include <algorithm>
#include <cmath>
#include <cstddef>
#include <limits>
#include <map>
#include <optional>
#include <stdexcept>
#include <string>
#include <utility>

namespace khaoz::worlddata::tiles {
namespace {

/// A bound on the search window of a query, not on content.
constexpr std::int32_t highest_reach = 4096;

std::uint32_t narrow(std::uint64_t count) {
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

/// The arrays of a walk product.
struct walk_arrays {
    row_tally<walk_descriptor> surfaces;
    row_tally<std::uint8_t> text;

    [[nodiscard]] bool overflowed() const noexcept { return surfaces.overflowed() || text.overflowed(); }
};

class walk_pass {
  public:
    walk_pass(const fp::FpScope& scope, const product_view& view, region_coord region, const walk_arrays& arrays)
        : scope_(scope), view_(view), region_(region), arrays_(arrays) {}

    [[nodiscard]] bool overflowed() const noexcept { return arrays_.overflowed(); }

    /// Stops at the first failure or overflow.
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
            if (overflowed())
                return;
            auto added = row;
            ++row.source.surface_slot;
            const auto extents = deck_of(scope_, *archetype, surface, view_.geometry.tile_size);
            if (surface && extents) {
                if (!anchored)
                    anchored = locate(placed, outcome);
                if (outcome.failed())
                    return;
                fill(added, *anchored, *extents, surface->height);
                added.roof = archetype->is_roof;
            }
            arrays_.surfaces.add(added);
        }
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
        const auto world = anchor(scope_, view_, placed, outcome);
        if (outcome.failed())
            return {};
        return {world, local_anchor(scope_, placed, region_origin(view_, region_)), planar_basis(scope_, placed)};
    }

    text_range key_of(const catalog_archetype& archetype) {
        const auto [found, added] = keys_.try_emplace(&archetype);
        if (added) {
            const auto key = ordinal_key(archetype.key).value_or(std::u16string{});
            found->second = {narrow(arrays_.text.size()), narrow(key.size() * 2), true};
            add_utf16le(arrays_.text, key);
        }
        return found->second;
    }

    const fp::FpScope& scope_;
    const product_view& view_;
    region_coord region_;
    walk_arrays arrays_;
    std::map<const catalog_archetype*, text_range> keys_;
};

void list_walk_rows(const fp::FpScope& scope, const product_view& view, region_coord region, std::int32_t plane,
                    const walk_arrays& arrays, product_outcome& outcome) {
    product_outcome outside;
    const auto* body = check_plane(view, plane, outside) ? view.resident(region) : nullptr;
    const auto walkable = [](const catalog_archetype& archetype) { return !slots_of(archetype).empty(); };
    if (!body || std::ranges::none_of(view.catalog->archetypes, walkable))
        return;
    walk_pass pass(scope, view, region, arrays);
    for (std::size_t slot = 0; slot < body->objects.size() && !outcome.failed() && !pass.overflowed(); ++slot) {
        const auto* object = object_at(*body, slot, outcome);
        if (object && object->plane == plane)
            pass.add(slot, *object, outcome);
    }
}

} // namespace

walk_product build_walk_rows(const fp::FpScope& scope, const version& snapshot, region_coord region, std::int32_t plane,
                             product_outcome& outcome) {
    return place_walk_rows(scope, product_view_of(snapshot, product_need::catalog), region, plane, outcome);
}

walk_product place_walk_rows(const fp::FpScope& scope, const product_view& view, region_coord region,
                             std::int32_t plane, product_outcome& outcome) {
    walk_product product;
    list_walk_rows(scope, view, region, plane, {row_tally(product.surfaces), row_tally(product.text_utf16le)}, outcome);
    if (outcome.failed())
        return {};
    return product;
}

void count_walk_rows(const fp::FpScope& scope, const version& snapshot, region_coord region, std::int32_t plane,
                     walk_sizes& sizes, product_outcome& outcome) {
    list_walk_rows(scope, product_view_of(snapshot, product_need::catalog), region, plane,
                   {row_tally<walk_descriptor>(sizes.surfaces), row_tally<std::uint8_t>(sizes.text_bytes)}, outcome);
}

std::int32_t walk_reach(const fp::FpScope& scope, const version& snapshot) {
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
            const auto extents = extents_of(scope, archetype, *surface, tile_size);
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
