#include "pick_objects.hpp"

#include "common/fp_scope.hpp"
#include "pick_cut.hpp"
#include "placement.hpp"
#include "ray_box.hpp"
#include "tile_math.hpp"
#include "worlddata/math/portable_math.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <optional>
#include <span>
#include <tuple>
#include <vector>

namespace khaoz::worlddata::tiles {
namespace {

bool can_pick(const fp::FpScope& scope, const ray_request& ray) noexcept {
    return !(ray.max_metres <= 0.F || dot(scope, ray.direction, ray.direction) <= 1e-12F);
}

struct search_area {
    std::int32_t west, south, east, north;
};

std::optional<search_area> search_for(const fp::FpScope& scope, const ray_request& ray, float tile_size,
                                      product_outcome& outcome) {
    constexpr std::int32_t pad = 8;
    const auto& [plane, origin, direction, reach] = ray;
    const float x0 = world_to_tile_x(scope, origin.x, tile_size);
    const float x1 = world_to_tile_x(scope, origin.x + direction.x * reach, tile_size);
    const float z0 = world_to_tile_z(scope, origin.z, tile_size);
    const float z1 = world_to_tile_z(scope, origin.z + direction.z * reach, tile_size);
    const auto west = truncate_i32(std::floor(minimum_f32(x0, x1)));
    const auto east = truncate_i32(std::ceil(maximum_f32(x0, x1)));
    const auto south = truncate_i32(std::floor(minimum_f32(z0, z1)));
    const auto north = truncate_i32(std::ceil(maximum_f32(z0, z1)));
    const auto start_x = wrap_add(west, -pad);
    const auto start_z = wrap_add(south, -pad);
    const auto width = wrap_add(wrap_add(east, wrap_multiply(west, -1)), 2 * pad + 1);
    const auto height = wrap_add(wrap_add(north, wrap_multiply(south, -1)), 2 * pad + 1);
    if (width <= 0 || height <= 0)
        return std::nullopt;
    const auto end_x = far_edge(start_x, width);
    const auto end_z = far_edge(start_z, height);
    if (!end_x || !end_z) {
        outcome.kind = KHAOZ_TILES_OUTCOME_INVALID_OPERATION;
        return std::nullopt;
    }
    return search_area{start_x, start_z, *end_x, *end_z};
}

bool finite(const vec3& value) noexcept {
    return std::isfinite(value.x) && std::isfinite(value.y) && std::isfinite(value.z);
}

vec3 unrotate(const vec3& value, float cosine, float sine) noexcept {
    return {value.x * cosine + value.z * sine, value.y, -value.x * sine + value.z * cosine};
}

struct turned_ray {
    float cos, sin;
    vec3 direction;
};

turned_ray turn(const fp::FpScope& scope, const vec3& direction, std::int32_t rotation, float offset_degrees) noexcept {
    const float inverted = -yaw_radians(scope, rotation, offset_degrees);
    const float cos = math::cosf(inverted);
    const float sin = math::sinf(inverted);
    return {cos, sin, unrotate(direction, cos, sin)};
}

/// One archetype of a search, looked up at its first object, with the ray in the frame of each quarter turn.
class pick_archetype {
  public:
    /// Null for a key that does not resolve.
    [[nodiscard]] const catalog_archetype* row(const product_view& view, const object_handle& held) {
        if (!looked_up_) {
            row_ = find_archetype(*view.catalog, held.text(held.row().archetype));
            looked_up_ = true;
        }
        return row_;
    }

    [[nodiscard]] turned_ray turned(const fp::FpScope& scope, const vec3& direction, std::int32_t rotation) {
        if (static_cast<std::uint32_t>(rotation) >= turns_.size())
            return turn(scope, direction, rotation, row_->yaw_offset_degrees);
        auto& known = turns_[static_cast<std::uint32_t>(rotation)];
        if (!known)
            known = turn(scope, direction, rotation, row_->yaw_offset_degrees);
        return *known;
    }

  private:
    const catalog_archetype* row_ = nullptr;
    bool looked_up_ = false;
    std::array<std::optional<turned_ray>, 4> turns_;
};

vec3 vector(const khaoz_tiles_vec3& value) noexcept { return {value.x, value.y, value.z}; }

struct box_hit {
    float distance;
    bool starts_inside;
};

std::optional<box_hit> hit_box(const fp::FpScope& scope, const product_view& view, const ray_request& ray,
                               const khaoz_tiles_pick_cut* cut, const object_ref& item, pick_archetype& archetype,
                               const catalog_archetype& row, const khaoz_tiles_pick_box& box,
                               product_outcome& outcome) {
    const auto centre = anchor(scope, view, {row, item}, outcome);
    if (outcome.failed())
        return std::nullopt;
    const auto [cos, sin, direction] = archetype.turned(scope, ray.direction, item.rotation);
    const vec3 low = vector(box.low), high = vector(box.high);
    const auto start = unrotate({ray.origin.x - centre.x, ray.origin.y - centre.y, ray.origin.z - centre.z}, cos, sin);
    ray_span segment;
    if (!intersect_box(start, direction, low, high, segment) || segment.enter >= ray.max_metres)
        return std::nullopt;
    const bool starts_inside = start.x >= low.x && start.x <= high.x && start.y >= low.y && start.y <= high.y &&
                               start.z >= low.z && start.z <= high.z;
    if (cut && box.cut != 0) {
        const float limit = minimum_f32(segment.leave, ray.max_metres);
        if (!finite(ray.origin) || !finite(ray.direction) || !std::isfinite(segment.enter) || !std::isfinite(limit) ||
            limit < segment.enter) {
            outcome.kind = KHAOZ_TILES_OUTCOME_ARGUMENT;
            return std::nullopt;
        }
        const auto visible = pick_first_uncut(scope, *cut, ray.origin, ray.direction, {segment.enter, limit});
        if (!visible || *visible >= limit)
            return std::nullopt;
        segment.enter = *visible;
    }
    return box_hit{segment.enter, starts_inside};
}

/// Gives the archetypes of a search their places. Objects of one region mostly share the text of their key.
class archetype_places {
  public:
    static constexpr auto none = std::numeric_limits<std::uint32_t>::max();

    explicit archetype_places(const catalog_data& catalog)
        : catalog_(catalog), of_row_(catalog.archetypes.size(), none) {}

    void enter_region() noexcept { texts_.fill({}); }

    /// None for a key that does not resolve.
    [[nodiscard]] std::uint32_t of(const object_handle& held) {
        const auto [offset, length] = held.row().archetype;
        auto& known = texts_[(offset * 0x9E3779B1U) >> 26U];
        if (known.offset != offset || known.length != length)
            known = {offset, length, find(held.text(held.row().archetype))};
        return known.place;
    }

  private:
    // The clear entry stands for the empty text, which resolves to nothing.
    struct entry {
        std::uint32_t offset = 0, length = 0, place = none;
    };

    [[nodiscard]] std::uint32_t find(const text_ref& key) {
        const auto* row = find_archetype(catalog_, key);
        if (!row)
            return none;
        auto& place = of_row_.at(static_cast<std::size_t>(row - catalog_.archetypes.data()));
        if (place == none)
            place = used_++;
        return place;
    }

    const catalog_data& catalog_;
    std::vector<std::uint32_t> of_row_;
    std::uint32_t used_ = 0;
    std::array<entry, 64> texts_{};
};

} // namespace

std::size_t pick_object_candidates(const fp::FpScope& scope, const product_view& view, const ray_request& ray,
                                   std::span<khaoz_tiles_pick_object_slot> candidates, product_outcome& outcome) {
    const auto area = can_pick(scope, ray) ? search_for(scope, ray, view.geometry.tile_size, outcome) : std::nullopt;
    if (!area)
        return 0;
    const auto first = region_of(area->west, area->south);
    const auto last = region_of(area->east - 1, area->north - 1);
    if (first.rx > last.rx || first.rz > last.rz)
        return 0;
    archetype_places places(*view.catalog);
    std::size_t found = 0;
    for (auto rz = first.rz; rz <= last.rz; ++rz) {
        for (auto rx = first.rx; rx <= last.rx; ++rx) {
            const region_coord key{rx, rz};
            const auto* body = view.resident(key);
            places.enter_region();
            for (std::size_t slot = 0; body && slot < object_count(*body); ++slot) {
                const auto held = object_in(*body, slot);
                const auto& row = held.row();
                if (row.plane != ray.plane || row.x < area->west || row.x >= area->east || row.z < area->south ||
                    row.z >= area->north)
                    continue;
                const auto archetype = places.of(held);
                if (archetype == archetype_places::none)
                    continue;
                if (found < candidates.size())
                    candidates[found] = {{rx, rz}, static_cast<std::uint32_t>(slot), archetype, row.id};
                ++found;
            }
        }
    }
    return found;
}

std::vector<object_pick_hit> pick_objects(const fp::FpScope& scope, const product_view& view, const ray_request& ray,
                                          const khaoz_tiles_pick_cut* cut, const pick_object_scene& scene,
                                          product_outcome& outcome) {
    if (!can_pick(scope, ray))
        return {};
    std::vector<pick_archetype> archetypes(scene.boxes.size());
    std::vector<object_pick_hit> hits;
    const region_block* body = nullptr;
    for (std::uint32_t index = 0; index < scene.candidates.size(); ++index) {
        const auto& candidate = scene.candidates[index];
        const auto& box = scene.boxes[candidate.archetype];
        if (box.found == 0)
            continue;
        const region_coord key{candidate.region.rx, candidate.region.rz};
        if (!body || body->coord != key)
            body = view.resident(key);
        const auto held = body ? object_at(*body, candidate.slot, outcome) : nullptr;
        if (outcome.failed())
            return {};
        if (!held || held.row().id != candidate.object_id || held.row().plane != ray.plane)
            continue;
        auto& archetype = archetypes[candidate.archetype];
        const auto* row = archetype.row(view, held);
        if (!row)
            continue;
        const auto& place = held.row();
        const object_ref item{place.id, place.x, place.z, place.plane, place.rotation, {}, {}};
        if (const auto hit = hit_box(scope, view, ray, cut, item, archetype, *row, box, outcome))
            hits.push_back({place.id, region_of(place.x, place.z), index, hit->distance, hit->starts_inside});
        if (outcome.failed())
            return {};
    }
    std::ranges::sort(hits, [](const auto& left, const auto& right) {
        return std::tie(left.distance, left.id, left.candidate) < std::tie(right.distance, right.id, right.candidate);
    });
    return hits;
}

} // namespace khaoz::worlddata::tiles
