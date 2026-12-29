#include "version_facts.hpp"

#include "catalog.hpp"
#include "common/fp_scope.hpp"
#include "cover_settings.hpp"
#include "product_read.hpp"
#include "region_things.hpp"
#include "resident_order.hpp"
#include "tile_math.hpp"
#include "walk_extents.hpp"

#include <algorithm>
#include <bitset>
#include <cmath>
#include <cstddef>
#include <cstdlib>
#include <ranges>
#include <span>
#include <utility>
#include <vector>

namespace khaoz::worlddata::tiles {
namespace {

constexpr std::size_t region_tiles = std::size_t{region_edge} * region_edge;

/// The bound within which the anchor of an object, sampled in floats, stays in the regions around its own.
constexpr float smallest_tile = 0.001F, largest_tile = 1000.0F;
constexpr std::int64_t farthest_side = 120;
constexpr double farthest_reach = 62.0;
/// An object outside the ring starts at least 65 tiles before the region or 64 past its end, and a sample looks at most
/// two tiles past the edges.
constexpr std::int64_t farthest_cover = 62;

region_coord region_at(block_key key) noexcept { return {key.x, key.z}; }

bool is_astray(const version_entry& entry) noexcept {
    const auto* body = dynamic_cast<const region_block*>(entry.value);
    return body && holds_stray(*body);
}

template <class T> bool is_whole(const std::optional<layer<T>>& layer) noexcept {
    return !layer || layer->size() >= region_tiles;
}

bool is_whole(const region_plane& plane) noexcept {
    return is_whole(plane.heights) && is_whole(plane.underlay) && is_whole(plane.overlay) &&
           is_whole(plane.overlay_shape) && is_whole(plane.overlay_rotation) && is_whole(plane.settings);
}

/// Whether the body holds every plane of the world, each with whole layers.
template <class Whole> bool holds_planes(const region_block& body, std::size_t planes, Whole whole) noexcept {
    return body.planes.size() >= planes && std::ranges::all_of(body.planes | std::views::take(planes), whole);
}

/// The managed collector walks the whole settings layer, so surplus values would become tiles of another region.
bool has_interior_layers(const region_plane& plane) noexcept {
    return is_whole(plane.heights) && (!plane.settings || plane.settings->size() == region_tiles);
}

/// The document plane check compares as unsigned, so a negative count asks for more planes than any body holds.
constexpr std::uint32_t planes_of(std::int32_t plane_count) noexcept { return static_cast<std::uint32_t>(plane_count); }

bool holds_interiors(const region_block& body, const catalog_data& rows, std::uint32_t planes) {
    const auto stands = [&](std::size_t slot) {
        const auto object = borrowed(object_in(body, slot));
        if (static_cast<std::uint32_t>(object.plane) < planes)
            return true;
        const auto* archetype = find_archetype(rows, object.archetype_id);
        return !archetype || !archetype->is_roof;
    };
    return holds_planes(body, planes, has_interior_layers) &&
           std::ranges::all_of(std::views::iota(std::size_t{0}, object_count(body)), stands);
}

/// From the anchor to the farthest corner of a deck in tiles, or zero for one that never becomes a valid row.
double deck_radius(const mesh_extents& extents, float tile_size) noexcept {
    if (!extents.ordered())
        return 0.0;
    const double x = std::max(std::abs(double{extents.min_x}), std::abs(double{extents.max_x}));
    const double z = std::max(std::abs(double{extents.min_z}), std::abs(double{extents.max_z}));
    return std::ceil(std::sqrt(x * x + z * z) / double{tile_size});
}

bool is_within_bound(const fp::FpScope& scope, const catalog_data& rows, float tile_size) {
    if (!is_bounded_tile(tile_size))
        return false;
    const auto side = longest_side(rows);
    double radius = 0.0;
    for (const auto& archetype : rows.archetypes)
        for (const auto& surface : slots_of(archetype))
            if (surface)
                radius = std::max(radius, deck_radius(extents_of(scope, archetype, *surface, tile_size), tile_size));
    // An infinite radius fails the comparison.
    return side <= farthest_side && static_cast<double>(side) / 2.0 + radius <= farthest_reach;
}

/// A solid or a roof can reach in with its whole side, a door with half of it and the clearance.
bool is_cover_within_bound(const catalog_data& rows, const foliage_rows& layers, float tile_size) {
    if (!is_bounded_tile(tile_size))
        return false;
    const auto side = longest_side(rows);
    double clearance = 0.0;
    for (const auto& layer : layers) {
        if (!layer || !std::isfinite(layer->door_clearance))
            return false;
        clearance = std::max(clearance, double{layer->door_clearance});
    }
    return side <= farthest_cover &&
           static_cast<double>(side) / 2.0 + clearance / double{tile_size} <= static_cast<double>(farthest_cover);
}

/// Every reader asks for a region by this key, while the world description lists each entry that it meets.
bool is_plain(block_key key) noexcept { return key == tile_key(region_kind, region_at(key)); }

/// The unloaded regions are the ones with a source and no resident. A resident read from a file keeps its source.
std::optional<block_key> source_mismatch(const version& snapshot) {
    const bool from_files = admission_of(snapshot)->from_files;
    std::optional<block_key> first;
    for (const auto& source : tile_entries(snapshot, source_kind))
        if (const auto held = state_of(snapshot, region_at(source.key));
            held != KHAOZ_TILES_UNLOADED && (!from_files || held != KHAOZ_TILES_RESIDENT)) {
            first = source.key;
            break;
        }
    if (!from_files)
        return first;
    for (const auto entry : known_regions(snapshot)) {
        const auto source = tile_key(source_kind, entry.coord());
        if (!snapshot.find(source))
            return first ? std::min(*first, source) : source;
    }
    return first;
}

/// Whether the body names the region that its key names. Everything that looks for strays trusts the body.
bool is_at_home(const version_entry& entry) noexcept {
    const auto* body = dynamic_cast<const region_block*>(entry.value);
    return body && body->coord == region_at(entry.key);
}

} // namespace

bool order_has_repeats(const version& snapshot) {
    // The marks are on the stack, because a generation read allocates nothing.
    constexpr std::size_t marks = 65536;
    const auto* order = tile_part<std::vector<region_coord>>(snapshot, order_kind);
    const auto bodies = tile_entries(snapshot, region_kind);
    for (std::size_t first = 0; order && first < bodies.size(); first += marks) {
        std::bitset<marks> seen;
        for (const auto region : *order) {
            const auto place = bodies.rank(tile_key(region_kind, region));
            if (place < first || place - first >= marks)
                continue;
            if (seen[place - first])
                return true;
            seen.set(place - first);
        }
    }
    return false;
}

namespace {

std::optional<block_key> find_mismatch(const version& snapshot) {
    const auto& state = *admission_of(snapshot);
    const bool handed_over = state.family == family::tiles && !state.from_files;
    if (handed_over && !tile_part<manifest>(snapshot, geometry_kind))
        return tile_key(geometry_kind);
    const auto bodies = tile_entries(snapshot, region_kind);
    for (const auto& body : bodies)
        if (state_of(snapshot, region_at(body.key)) != KHAOZ_TILES_RESIDENT || !is_at_home(body) ||
            (handed_over && !is_plain(body.key)))
            return body.key;
    if (handed_over) {
        const auto order = order_of(snapshot);
        if (!order || order->size() != bodies.size() ||
            !std::ranges::all_of(*order, [&](region_coord coord) { return find_region(snapshot, coord) != nullptr; }))
            return tile_key(order_kind);
    }
    if (order_has_repeats(snapshot))
        return tile_key(order_kind);
    if (const auto source = source_mismatch(snapshot))
        return source;
    constexpr auto strays = tile_key(strays_kind);
    const bool stored = snapshot.first_candidate(tile_key(region_kind), stray_candidate, is_astray) != nullptr;
    return stored == (snapshot.find(strays) != nullptr) ? std::nullopt : std::optional(strays);
}

} // namespace

bool is_bounded_tile(float metres) noexcept { return metres >= smallest_tile && metres <= largest_tile; }

bool holds_stray(const region_block& body) noexcept {
    for (std::size_t slot = 0; slot < object_count(body); ++slot)
        if (const auto held = object_in(body, slot)) {
            const auto object = borrowed(held);
            if (region_of(object.x, object.z) != body.coord)
                return true;
        }
    return false;
}

std::uint32_t handover_candidates(const region_block& body) noexcept {
    std::uint32_t candidates = 0;
    for (std::size_t slot = 0; slot < object_count(body); ++slot) {
        const auto object = borrowed(object_in(body, slot));
        if (region_of(object.x, object.z) != body.coord)
            candidates |= stray_candidate;
        if (static_cast<std::uint32_t>(object.plane) >= body.planes.size())
            candidates |= interior_candidate;
    }
    return candidates;
}

bool stores_stray(const version& snapshot, const std::set<block_key>& replaced) {
    return snapshot.first_candidate(tile_key(region_kind), stray_candidate, [&](const version_entry& entry) {
        return !replaced.contains(entry.key) && is_astray(entry);
    }) != nullptr;
}

bool is_readable(const version& snapshot) {
    if (snapshot.remembers(version_fact::readable))
        return true;
    const auto* geometry = tile_part<manifest>(snapshot, geometry_kind);
    if (!geometry)
        return false;
    const auto planes = std::max(planes_of(geometry->plane_count), 1U);
    const bool readable =
        !snapshot.first_unproved(tile_key(region_kind), 0, planes, 0, [planes](const version_entry& entry) {
            const auto* body = dynamic_cast<const region_block*>(entry.value);
            return body && holds_planes(*body, planes, [](const region_plane& plane) { return is_whole(plane); });
        });
    if (readable)
        snapshot.remember(version_fact::readable);
    return readable;
}

std::optional<block_key> first_without_interiors(const product_view& view) {
    if (view.snapshot->remembers(version_fact::interiors_sound))
        return std::nullopt;
    constexpr std::array inputs{tile_key(geometry_kind), tile_key(catalog_kind)};
    const auto stamp = product_generation(inputs, *view.snapshot);
    const auto candidates = view.snapshot->remembers(version_fact::handover_shapes) ? interior_candidate : 0;
    const auto* found =
        view.snapshot->first_unproved(tile_key(region_kind), 1, stamp, candidates, [&](const version_entry& entry) {
            const auto* body = dynamic_cast<const region_block*>(entry.value);
            return body && holds_interiors(*body, *view.catalog, planes_of(view.geometry.plane_count));
        });
    if (found)
        return found->key;
    view.snapshot->remember(version_fact::interiors_sound);
    return std::nullopt;
}

std::int64_t longest_side(const catalog_data& rows) noexcept {
    std::int64_t side = 0;
    for (const auto& archetype : rows.archetypes)
        side = std::max({side, std::abs(std::int64_t{archetype.size_x}), std::abs(std::int64_t{archetype.size_z})});
    return side;
}

std::optional<bool> is_compact(const fp::FpScope& scope, const version& snapshot) {
    if (snapshot.remembers(version_fact::compact))
        return true;
    if (snapshot.remembers(version_fact::wide))
        return false;
    const auto* geometry = tile_part<manifest>(snapshot, geometry_kind);
    const auto* selected = catalog(snapshot);
    if (!geometry || !selected)
        return std::nullopt;
    const bool compact = is_within_bound(scope, selected->rows(), geometry->tile_size);
    snapshot.remember(compact ? version_fact::compact : version_fact::wide);
    return compact;
}

std::optional<bool> is_cover_compact(const fp::FpScope&, const version& snapshot) {
    if (snapshot.remembers(version_fact::cover_compact))
        return true;
    if (snapshot.remembers(version_fact::cover_wide))
        return false;
    const auto* geometry = tile_part<manifest>(snapshot, geometry_kind);
    const auto* selected = catalog(snapshot);
    if (!geometry || !selected)
        return std::nullopt;
    const bool compact = is_cover_within_bound(selected->rows(), foliage_of(snapshot), geometry->tile_size);
    snapshot.remember(compact ? version_fact::cover_compact : version_fact::cover_wide);
    return compact;
}

std::optional<block_key> first_mismatch(const version& snapshot) {
    if (snapshot.remembers(version_fact::consistent))
        return std::nullopt;
    const auto* state = admission_of(snapshot);
    if (!state)
        return tile_key(admission_kind);
    const auto mismatch = find_mismatch(snapshot);
    if (!mismatch)
        snapshot.remember(version_fact::consistent);
    return mismatch;
}

} // namespace khaoz::worlddata::tiles
