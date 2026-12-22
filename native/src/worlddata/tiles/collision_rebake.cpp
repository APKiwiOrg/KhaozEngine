#include "collision_rebake.hpp"

#include "product_read.hpp"

#include <algorithm>
#include <cstddef>
#include <iterator>
#include <optional>
#include <span>
#include <stdexcept>
#include <utility>
#include <vector>

namespace khaoz::worlddata::tiles {
namespace {

struct region_changes {
    std::vector<region_coord> order;
    std::vector<collision_operation> operations;
};

/// A part of one region in local tiles, with exclusive far edges.
struct local_area {
    std::int32_t x0, z0, x1, z1;
};

struct cleared_part {
    const region_block* body;
    std::span<std::uint16_t> flags;
    local_area tiles;
};

bool is_empty(const tile_rect& area) noexcept { return area.width <= 0 || area.height <= 0; }

/// The managed TileRect.Expand, or nothing when it refuses.
std::optional<tile_rect> expanded(const tile_rect& area, std::int64_t by) noexcept {
    return checked_rect(area.x - by, area.z - by, area.width + 2 * by, area.height + 2 * by);
}

/// Both far edges fit, because expanded returned the rectangles.
bool share_a_tile(const tile_rect& left, const tile_rect& right) noexcept {
    return std::max(left.x, right.x) < std::min(left.x + left.width, right.x + right.width) &&
           std::max(left.z, right.z) < std::min(left.z + left.height, right.z + right.height);
}

/// The listed regions that a nonempty rectangle touches, by Z, then X.
std::vector<region_coord> touched(std::span<const region_coord> regions, const tile_rect& area) {
    const auto low = region_of(area.x, area.z);
    const auto high = region_of(area.x + (area.width - 1), area.z + (area.height - 1));
    std::vector<region_coord> found;
    std::ranges::copy_if(regions, std::back_inserter(found), [&](region_coord region) {
        return region.rx >= low.rx && region.rx <= high.rx && region.rz >= low.rz && region.rz <= high.rz;
    });
    std::ranges::sort(found, {}, [](region_coord region) { return std::pair(region.rz, region.rx); });
    return found;
}

/// A new key takes the slot that this call freed last, then the end. Slots freed earlier are not in the prior map.
region_changes change_regions(const product_view& view, const collision_map_view& prior, const tile_rect& cleared) {
    std::vector<std::optional<region_coord>> slots(prior.order.begin(), prior.order.end());
    std::vector<std::size_t> freed;
    region_changes changes;
    for (const auto region : touched(prior.order, cleared)) {
        if (view.resident(region))
            continue;
        const auto slot = std::ranges::find(prior.order, region);
        freed.push_back(static_cast<std::size_t>(std::distance(prior.order.begin(), slot)));
        slots.at(freed.back()).reset();
        changes.operations.push_back({region, KHAOZ_TILES_REMOVE});
    }
    for (const auto region : touched(view.order, cleared)) {
        if (prior.flags(region))
            continue;
        if (freed.empty()) {
            slots.emplace_back(region);
        } else {
            slots.at(freed.back()) = region;
            freed.pop_back();
        }
        changes.operations.push_back({region, KHAOZ_TILES_UPSERT});
    }
    for (const auto& slot : slots)
        if (slot)
            changes.order.push_back(*slot);
    return changes;
}

flag_canvas copied_flags(const collision_map_view& prior, std::span<const region_coord> order) {
    flag_canvas canvas(prior.plane_count, order.size());
    for (const auto region : order) {
        canvas.add(region);
        if (const auto* held = prior.flags(region))
            std::ranges::copy(*held, canvas.planes(region).begin());
    }
    return canvas;
}

local_area part_of(region_coord region, const tile_rect& area) noexcept {
    const auto inside = [](std::int64_t tile) {
        return static_cast<std::int32_t>(std::clamp(tile, std::int64_t{0}, std::int64_t{region_edge}));
    };
    const auto x = area.x - std::int64_t{region.rx} * region_edge, z = area.z - std::int64_t{region.rz} * region_edge;
    return {inside(x), inside(z), inside(x + area.width), inside(z + area.height)};
}

/// Goes row by row across the regions of one Z, because the first bad tile decides the failure.
void bake_strip(std::span<const cleared_part> strip, std::int32_t plane, product_outcome& outcome) {
    for (auto z = strip.front().tiles.z0; z < strip.front().tiles.z1; ++z)
        for (const auto& [body, flags, tiles] : strip)
            for (auto x = tiles.x0; x < tiles.x1; ++x) {
                const auto index = z * region_edge + x;
                const bool blocked = ground_blocked(*body, plane, index, outcome);
                if (outcome.failed())
                    return;
                flags[static_cast<std::size_t>(index)] = blocked ? blocked_flags : std::uint16_t{0};
            }
}

/// Every resident region in the rectangle has storage by now, and no other stored one is left in it.
void bake_cleared(const product_view& view, const tile_rect& cleared, std::int32_t plane, flag_canvas& canvas,
                  product_outcome& outcome) {
    const auto regions = touched(view.order, cleared);
    for (auto left = std::span(regions); !left.empty() && !outcome.failed();) {
        std::vector<cleared_part> strip;
        for (const auto rz = left.front().rz; !left.empty() && left.front().rz == rz; left = left.subspan(1)) {
            const auto region = left.front();
            strip.push_back({view.resident(region), canvas.layer(region, plane), part_of(region, cleared)});
        }
        bake_strip(strip, plane, outcome);
    }
}

/// Applies each object of the plane whose footprint, grown by one tile, touches the cleared tiles.
void apply_near(const product_view& view, region_coord region, const tile_rect& cleared, std::int32_t plane,
                flag_canvas& canvas, product_outcome& outcome) {
    const auto& body = *view.resident(region);
    for (std::size_t slot = 0; slot < body.objects.size() && !outcome.failed(); ++slot) {
        const auto* object = object_at(body, slot, outcome);
        if (!object || object->plane != plane)
            continue;
        const auto* archetype = find_archetype(*view.catalog, object->archetype_id);
        if (!archetype)
            continue;
        const auto around = expanded(footprint(*archetype, *object), 1);
        if (!around)
            fail(outcome, {KHAOZ_TILES_OUTCOME_ARGUMENT_OUT_OF_RANGE, KHAOZ_TILES_PARAMETER_N,
                           KHAOZ_TILES_OUTCOME_FIELD_OBJECTS, region, std::nullopt, static_cast<std::int32_t>(slot)});
        else if (share_a_tile(*around, cleared))
            apply_object(*view.catalog, *object, region, canvas, outcome);
    }
}

/// How far outside the cleared tiles an anchor can lie, by the largest side in the whole catalog.
std::int32_t anchor_margin(const catalog_data& catalog) noexcept {
    std::int32_t margin = 2;
    for (const auto& archetype : catalog.archetypes)
        margin = std::max({margin, archetype.size_x, archetype.size_z});
    return margin;
}

void apply_objects_near(const product_view& view, const tile_rect& cleared, std::int32_t plane, flag_canvas& canvas,
                        product_outcome& outcome) {
    const auto reach = expanded(cleared, anchor_margin(*view.catalog));
    if (!reach)
        return fail_argument(outcome, KHAOZ_TILES_PARAMETER_N);
    for (const auto region : touched(view.order, *reach))
        if (!outcome.failed())
            apply_near(view, region, cleared, plane, canvas, outcome);
}

} // namespace

bool can_rebake(const version& snapshot, const collision_map_view& prior, const tile_rect& dirty) {
    auto regions = prior.order.size();
    if (!is_empty(dirty)) {
        const auto view = product_view_of(snapshot, product_need::world);
        if (view.geometry.plane_count != prior.plane_count)
            return false;
        if (const auto cleared = expanded(dirty, 1))
            regions = change_regions(view, prior, *cleared).order.size();
    }
    return copy_sizes(regions, prior.plane_count).has_value();
}

collision_result rebake_collision(const fp::FpScope&, const version& snapshot, const collision_map_view& prior,
                                  tile_rect dirty, std::int32_t plane, product_outcome& outcome) {
    if (is_empty(dirty))
        return copied_flags(prior, prior.order).finish({});
    const auto view = product_view_of(snapshot, product_need::catalog);
    if (view.geometry.plane_count != prior.plane_count)
        throw std::logic_error("A rebake needs one plane count for the world and the map");
    const auto cleared = expanded(dirty, 1);
    if (!cleared) {
        fail_argument(outcome, KHAOZ_TILES_PARAMETER_N);
        return {};
    }
    auto [order, operations] = change_regions(view, prior, *cleared);
    auto canvas = copied_flags(prior, order);
    for (const auto& [region, action] : operations)
        if (action == KHAOZ_TILES_UPSERT && !outcome.failed())
            bake_region_ground(view, region, canvas, outcome);
    // The managed rebake checks the plane only after the regions have changed.
    if (outcome.failed() || !check_plane(view, plane, outcome))
        return {};
    bake_cleared(view, *cleared, plane, canvas, outcome);
    if (!outcome.failed())
        apply_objects_near(view, *cleared, plane, canvas, outcome);
    if (outcome.failed())
        return {};
    return std::move(canvas).finish(std::move(operations));
}

} // namespace khaoz::worlddata::tiles
