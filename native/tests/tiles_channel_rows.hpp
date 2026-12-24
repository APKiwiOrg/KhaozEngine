#pragma once

#include "common/fp_scope.hpp"
#include "khaoz/khaoz_tiles.h"
#include "khaoz/worlddata/tiles_read.hpp"
#include "worlddata/tiles/catalog_rows.hpp"
#include "worlddata/tiles/ground_lattice.hpp"
#include "worlddata/tiles/ground_triangles.hpp"
#include "worlddata/tiles/product_read.hpp"
#include "worlddata/tiles/walk_rows.hpp"
#include "worlddata/tiles/water_bodies.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <span>
#include <string>
#include <string_view>
#include <type_traits>
#include <vector>

#include <doctest/doctest.h>

/// The rows of every tile channel, straight from the kernels. Nothing here knows which blocks a stamp lists.
namespace khaoz::test::channels {

namespace tiles = khaoz::worlddata::tiles;

inline constexpr std::array<std::uint32_t, 8> region_channels{
    tiles::tile_channel::Height,  tiles::tile_channel::Ground,    tiles::tile_channel::Walk,
    tiles::tile_channel::Reach,   tiles::tile_channel::Water,     tiles::tile_channel::Materials,
    tiles::tile_channel::Objects, tiles::tile_channel::Archetypes};
inline constexpr std::uint32_t every_channel = 255;
/// Not a mask bit. The world description has no region, so it goes under region (0, 0) and plane zero.
inline constexpr std::uint32_t description = 256;

/// The rows of one channel for one request.
struct channel_at {
    std::uint32_t channel;
    tiles::region_coord region{};
    std::int32_t plane = 0;
};

/// One number for a list of rows. Lists that differ in a single value never share it.
class row_digest {
  public:
    template <class... Values> void add(Values... values) noexcept { (mix(word_of(values)), ...); }
    void add_text(std::string_view text) noexcept {
        add(text.size());
        for (const char byte : text)
            add(static_cast<unsigned char>(byte));
    }
    [[nodiscard]] std::uint64_t value() const noexcept { return state_; }

  private:
    template <class T> static std::uint64_t word_of(T value) noexcept {
        if constexpr (std::is_same_v<T, float>)
            return std::bit_cast<std::uint32_t>(value);
        else
            return static_cast<std::uint64_t>(value);
    }
    void mix(std::uint64_t word) noexcept {
        state_ = (state_ ^ word) * 0x9e3779b97f4a7c15U;
        state_ ^= state_ >> 29U;
    }

    std::uint64_t state_ = 1;
};

/// One version for the time of its reads.
struct row_source {
    const fp::FpScope& scope;
    const worlddata::version& snapshot;
    tiles::product_view view;

    row_source(const fp::FpScope& fp_scope, const worlddata::version& read)
        : scope(fp_scope), snapshot(read), view(tiles::product_view_of(read, tiles::product_need::catalog)) {}

    [[nodiscard]] tiles::tile_origin origin_of(tiles::region_coord region) const noexcept {
        return {tiles::wrap_multiply(region.rx, tiles::region_edge),
                tiles::wrap_multiply(region.rz, tiles::region_edge), view.geometry.tile_size};
    }
};

inline void add_origin(row_digest& rows, const tiles::tile_origin& origin) {
    rows.add(origin.x, origin.z, origin.metres_per_tile);
}

inline void add_sample(row_digest& rows, const tiles::corner_sample& sample) {
    rows.add(sample.height_cm, sample.height_metres, sample.has_owner, sample.owner.rx, sample.owner.rz,
             sample.source_plane, sample.source_cm, sample.authored);
}

inline void height_rows(row_digest& rows, const row_source& from, const channel_at& at) {
    const auto origin = from.origin_of(at.region);
    add_origin(rows, origin);
    tiles::product_outcome outcome;
    for (std::int32_t z = -1; z <= 65; ++z)
        for (std::int32_t x = -1; x <= 65; ++x) {
            const tiles::tile_coord corner{tiles::wrap_add(origin.x, x), tiles::wrap_add(origin.z, z), at.plane};
            add_sample(rows, tiles::legacy_corner(from.scope, from.view, corner, outcome));
            // Inside this frame the region itself owns the corner, and then the strict answer is the legacy one.
            if (x > 0 && x < tiles::region_edge && z > 0 && z < tiles::region_edge)
                continue;
            const auto strict =
                tiles::read_corner(from.scope, from.snapshot, corner, tiles::corner_mode::strict, outcome);
            add_sample(rows, strict.strict);
            rows.add(strict.availability, strict.inspected_count, strict.blocking_owner.rx, strict.blocking_owner.rz);
            for (const auto region : strict.inspected)
                rows.add(region.rx, region.rz);
        }
    REQUIRE_FALSE(outcome.failed());
}

inline void ground_rows(row_digest& rows, const row_source& from, const channel_at& at) {
    const auto origin = from.origin_of(at.region);
    add_origin(rows, origin);
    const auto on_map = [](std::int64_t tile) {
        return tile >= std::numeric_limits<std::int32_t>::min() && tile <= std::numeric_limits<std::int32_t>::max();
    };
    tiles::product_outcome outcome;
    for (std::int32_t z = -2; z <= 65; ++z)
        for (std::int32_t x = -2; x <= 65; ++x) {
            if (!on_map(std::int64_t{origin.x} + x) || !on_map(std::int64_t{origin.z} + z))
                continue;
            const tiles::tile_coord tile{origin.x + x, origin.z + z, at.plane};
            const auto stored = [&](auto layer) { return tiles::tile_value(from.view, tile, layer, outcome); };
            rows.add(stored(tiles::underlay_layer), stored(tiles::overlay_layer), stored(tiles::overlay_shape_layer),
                     stored(tiles::overlay_rotation_layer), stored(tiles::settings_layer));
            std::array<tiles::ground_triangle, 4> triangles{};
            const auto cell = tiles::describe_ground(from.scope, from.view, tile, false, origin, triangles, outcome);
            rows.add(cell.effective_cut, cell.split_sw_ne, cell.drawable, cell.triangle_count);
            for (const auto& triangle : std::span(triangles).first(cell.triangle_count)) {
                rows.add(triangle.overlay);
                for (const auto& vertex : {triangle.a, triangle.b, triangle.c})
                    rows.add(vertex.label, vertex.local_metres.x, vertex.local_metres.y, vertex.local_metres.z);
            }
        }
    REQUIRE_FALSE(outcome.failed());
}

inline void water_rows(row_digest& rows, const row_source& from, const channel_at& at) {
    add_origin(rows, from.origin_of(at.region));
    tiles::product_outcome outcome;
    const auto product = tiles::collect_water(from.scope, from.snapshot, at.region, at.plane, outcome);
    REQUIRE_FALSE(outcome.failed());
    for (const auto& body : product.bodies)
        rows.add(body.surface_y_metres, body.rectangle_offset, body.rectangle_count);
    for (const auto& cover : product.rectangles)
        rows.add(cover.x, cover.z, cover.width, cover.height);
}

inline tiles::walk_product walk_of(const row_source& from, tiles::region_coord region, std::int32_t plane) {
    tiles::product_outcome outcome;
    auto product = tiles::build_walk_rows(from.scope, from.snapshot, region, plane, outcome);
    REQUIRE_FALSE(outcome.failed());
    return product;
}

inline void walk_rows(row_digest& rows, const row_source& from, const channel_at& at) {
    add_origin(rows, from.origin_of(at.region));
    const auto product = walk_of(from, at.region, at.plane);
    for (const auto& row : product.surfaces)
        rows.add(row.source.object_slot, row.source.surface_slot, row.object_id, row.archetype_key.offset_bytes,
                 row.archetype_key.length_bytes, row.anchor_tile.x, row.anchor_tile.z, row.rotated_size_x,
                 row.rotated_size_z, row.mesh_min_x, row.mesh_max_x, row.mesh_min_z, row.mesh_max_z, row.anchor_local_x,
                 row.anchor_local_z, row.legacy_world_x, row.legacy_world_z, row.anchor_y, row.local_height, row.top_y,
                 row.cos_yaw, row.sin_yaw, row.roof, row.valid);
    for (const auto byte : product.text_utf16le)
        rows.add(byte);
}

inline void object_rows(row_digest& rows, const row_source& from, const channel_at& at) {
    const auto origin = from.origin_of(at.region);
    add_origin(rows, origin);
    const auto* body = from.view.resident(at.region);
    REQUIRE(body);
    for (std::size_t slot = 0; slot < body->objects.size(); ++slot) {
        const auto& object = tiles::required_row(body->objects[slot]);
        if (object.plane != at.plane)
            continue;
        const auto key = tiles::ordinal_key(tiles::required_row(object.archetype_id)).value_or(std::u16string{});
        const auto placed = tiles::place_object(from.scope, from.snapshot, key, {object.x, object.z, object.plane},
                                                object.rotation, origin);
        rows.add(slot, object.id, key.size(), object.x, object.z, object.rotation, placed.resolved, placed.roof,
                 placed.rotated_size_x, placed.rotated_size_z, placed.anchor_local_x, placed.anchor_local_z,
                 placed.anchor_y, placed.yaw_radians);
        for (const auto unit : key)
            rows.add(unit);
    }
}

/// In doubles and in tiles from the origin of the region, with the edges counted in.
inline bool touches(const tiles::walk_descriptor& deck, const tiles::tile_origin& origin) {
    const double scale = origin.metres_per_tile, edge = tiles::region_edge;
    const double centre_x = static_cast<double>(std::int64_t{deck.anchor_tile.x} - origin.x) +
                            static_cast<double>(deck.rotated_size_x) / 2.0;
    const double centre_z = static_cast<double>(std::int64_t{deck.anchor_tile.z} - origin.z) +
                            static_cast<double>(deck.rotated_size_z) / 2.0;
    constexpr double infinite = std::numeric_limits<double>::infinity();
    double west = infinite, east = -infinite, south = infinite, north = -infinite;
    for (const double x : {deck.mesh_min_x, deck.mesh_max_x})
        for (const double z : {deck.mesh_min_z, deck.mesh_max_z}) {
            const double tile_x = centre_x + (x * deck.cos_yaw + z * deck.sin_yaw) / scale;
            const double tile_z = centre_z - (z * deck.cos_yaw - x * deck.sin_yaw) / scale;
            west = std::min(west, tile_x);
            east = std::max(east, tile_x);
            south = std::min(south, tile_z);
            north = std::max(north, tile_z);
        }
    return west <= edge && east >= 0.0 && south <= edge && north >= 0.0;
}

/// The decks over one region. It scans every stored body, so a list that names too few regions cannot hide one.
inline std::vector<tiles::surface_source> decks_over(const row_source& from, const channel_at& at) {
    std::vector<tiles::surface_source> found;
    const auto origin = from.origin_of(at.region);
    for (const auto& entry : from.snapshot.entries())
        if (entry.key.kind == tiles::region_kind)
            for (const auto& deck : walk_of(from, {entry.key.x, entry.key.z}, at.plane).surfaces)
                if (deck.valid && touches(deck, origin))
                    found.push_back(deck.source);
    return found;
}

inline void reach_rows(row_digest& rows, const row_source& from, const channel_at& at) {
    for (const auto& source : decks_over(from, at))
        rows.add(source.region.rx, source.region.rz, source.plane, source.object_slot, source.surface_slot);
}

inline void description_rows(row_digest& rows, const row_source& from) {
    rows.add(from.view.geometry.plane_count, from.view.geometry.tile_size);
    for (const auto& [key, fields] : from.view.state->regions)
        if (fields.membership == KHAOZ_TILES_RESIDENT || fields.membership == KHAOZ_TILES_UNLOADED)
            rows.add(key.x, key.z, fields.membership);
}

[[nodiscard]] inline std::uint64_t rows_of(const row_source& from, const channel_at& at) {
    row_digest rows;
    std::size_t archetypes = 0;
    switch (at.channel) {
    case tiles::tile_channel::Height:
        height_rows(rows, from, at);
        break;
    case tiles::tile_channel::Ground:
        ground_rows(rows, from, at);
        break;
    case tiles::tile_channel::Walk:
        walk_rows(rows, from, at);
        break;
    case tiles::tile_channel::Reach:
        reach_rows(rows, from, at);
        break;
    case tiles::tile_channel::Water:
        water_rows(rows, from, at);
        break;
    case tiles::tile_channel::Materials:
        rows.add_text(tiles::encode_catalog_rows(*from.view.catalog, &archetypes).substr(0, archetypes));
        break;
    case tiles::tile_channel::Objects:
        object_rows(rows, from, at);
        break;
    case tiles::tile_channel::Archetypes:
        rows.add_text(tiles::encode_catalog_rows(*from.view.catalog, &archetypes).substr(archetypes));
        break;
    case description:
        description_rows(rows, from);
        break;
    default:
        FAIL("No such channel");
    }
    return rows.value();
}

} // namespace khaoz::test::channels
