#pragma once

#include "common/fp_scope.hpp"
#include "khaoz/worlddata/tiles_read.hpp"
#include "worlddata/tiles/archetypes_channel.hpp"
#include "worlddata/tiles/ground_channel.hpp"
#include "worlddata/tiles/height_channel.hpp"
#include "worlddata/tiles/materials_channel.hpp"
#include "worlddata/tiles/objects_channel.hpp"
#include "worlddata/tiles/product_read.hpp"
#include "worlddata/tiles/reach_channel.hpp"
#include "worlddata/tiles/walk_channel.hpp"
#include "worlddata/tiles/walk_rows.hpp"
#include "worlddata/tiles/water_channel.hpp"
#include "worlddata/tiles/world_description.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <span>
#include <type_traits>
#include <vector>

#include <doctest/doctest.h>

/// The rows of every tile channel, from its builder. Nothing here knows which blocks a stamp lists.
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
    tiles::product_outcome outcome;
    const auto channel = tiles::build_height_channel(from.scope, from.view, 0, at.region, at.plane, outcome);
    REQUIRE_FALSE(outcome.failed());
    add_origin(rows, channel->origin);
    for (const auto& corner : channel->corners) {
        add_sample(rows, corner.legacy);
        add_sample(rows, corner.strict);
        rows.add(corner.availability, corner.inspected_count, corner.blocking_owner.rx, corner.blocking_owner.rz);
        for (const auto region : corner.inspected)
            rows.add(region.rx, region.rz);
    }
}

inline void ground_rows(row_digest& rows, const row_source& from, const channel_at& at) {
    tiles::product_outcome outcome;
    const auto channel = tiles::build_ground_channel(from.scope, from.view, 0, at.region, at.plane, outcome);
    REQUIRE_FALSE(outcome.failed());
    add_origin(rows, channel->origin);
    for (const auto& cell : channel->cells)
        rows.add(cell.underlay, cell.overlay, cell.settings, cell.authored_shape, cell.raw_rotation, cell.effective_cut,
                 cell.split_sw_ne, cell.drawable, cell.triangle_offset, cell.triangle_count);
    for (const auto& triangle : channel->triangles) {
        rows.add(triangle.overlay, triangle.source.x, triangle.source.z, triangle.source.plane, triangle.ordinal);
        for (const auto& vertex : {triangle.a, triangle.b, triangle.c})
            rows.add(vertex.label, vertex.local_metres.x, vertex.local_metres.y, vertex.local_metres.z);
    }
}

inline void water_rows(row_digest& rows, const row_source& from, const channel_at& at) {
    tiles::product_outcome outcome;
    const auto channel = tiles::build_water_channel(from.scope, from.view, 0, at.region, at.plane, outcome);
    REQUIRE_FALSE(outcome.failed());
    add_origin(rows, channel->origin);
    for (const auto& body : channel->bodies)
        rows.add(body.surface_y_metres, body.rectangle_offset, body.rectangle_count);
    for (const auto& cover : channel->rectangles)
        rows.add(cover.x, cover.z, cover.width, cover.height);
}

inline void material_rows(row_digest& rows, const row_source& from) {
    const auto channel = tiles::build_materials_channel(from.view, 0);
    for (const auto& row : channel->materials) {
        rows.add(row.key, row.id, row.kind, row.is_file, row.has_feather, row.tiling, row.has_steep,
                 row.steep_material_key);
        for (const auto& text : {row.name, row.color, row.texture, row.normal_texture, row.roughness_texture,
                                 row.height_texture, row.source_name})
            rows.add(text.offset_bytes, text.length_bytes, text.present);
        for (const auto& scalar : {row.texture_repeats_per_metre, row.height_blend_sharpness, row.feather_width_metres,
                                   row.feather_breakup, row.steep_from_degrees, row.steep_to_degrees})
            rows.add(scalar.value, scalar.present);
    }
    for (const auto byte : channel->text_utf16le)
        rows.add(byte);
}

inline tiles::walk_product walk_of(const row_source& from, tiles::region_coord region, std::int32_t plane) {
    tiles::product_outcome outcome;
    auto product = tiles::build_walk_rows(from.scope, from.snapshot, region, plane, outcome);
    REQUIRE_FALSE(outcome.failed());
    return product;
}

inline void walk_rows(row_digest& rows, const row_source& from, const channel_at& at) {
    tiles::product_outcome outcome;
    const auto channel = tiles::build_walk_channel(from.scope, from.view, 0, at.region, at.plane, outcome);
    REQUIRE_FALSE(outcome.failed());
    add_origin(rows, channel->origin);
    for (const auto& row : channel->surfaces)
        rows.add(row.source.object_slot, row.source.surface_slot, row.object_id, row.archetype_key.offset_bytes,
                 row.archetype_key.length_bytes, row.anchor_tile.x, row.anchor_tile.z, row.rotated_size_x,
                 row.rotated_size_z, row.mesh_min_x, row.mesh_max_x, row.mesh_min_z, row.mesh_max_z, row.anchor_local_x,
                 row.anchor_local_z, row.legacy_world_x, row.legacy_world_z, row.anchor_y, row.local_height, row.top_y,
                 row.cos_yaw, row.sin_yaw, row.roof, row.valid);
    for (const auto byte : channel->text_utf16le)
        rows.add(byte);
}

inline void object_rows(row_digest& rows, const row_source& from, const channel_at& at) {
    tiles::product_outcome outcome;
    const auto channel = tiles::build_objects_channel(from.scope, from.view, 0, at.region, at.plane, outcome);
    REQUIRE_FALSE(outcome.failed());
    add_origin(rows, channel->origin);
    for (const auto& row : channel->objects) {
        const auto& placed = row.placement;
        rows.add(row.object_slot, row.object_id, row.archetype_key.offset_bytes, row.archetype_key.length_bytes,
                 row.archetype_key.present, row.anchor_tile.x, row.anchor_tile.z, row.raw_rotation, placed.resolved,
                 placed.roof, placed.rotated_size_x, placed.rotated_size_z, placed.anchor_local_x,
                 placed.anchor_local_z, placed.anchor_y, placed.yaw_radians);
    }
    for (const auto byte : channel->text_utf16le)
        rows.add(byte);
}

inline void archetype_rows(row_digest& rows, const row_source& from) {
    const auto channel = tiles::build_archetypes_channel(from.view, 0);
    const auto add_range = [&](const tiles::text_range& text) {
        rows.add(text.offset_bytes, text.length_bytes, text.present);
    };
    for (const auto& row : channel->archetypes) {
        for (const auto& text : {row.key, row.mesh, row.lod_mesh, row.source_name})
            add_range(text);
        rows.add(row.is_file, row.roof, row.size_x, row.size_z, row.yaw_offset_degrees, row.collision, row.tag_offset,
                 row.tag_count);
    }
    for (const auto& tag : channel->tags)
        add_range(tag);
    for (const auto byte : channel->text_utf16le)
        rows.add(byte);
}

/// In doubles and in tiles from the origin of the region, with the offsets rounded outward and the edges counted in.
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
            const double tile_x = (x * deck.cos_yaw + z * deck.sin_yaw) / scale;
            const double tile_z = (x * deck.sin_yaw - z * deck.cos_yaw) / scale;
            west = std::min(west, centre_x + std::nextafter(tile_x, -infinite));
            east = std::max(east, centre_x + std::nextafter(tile_x, infinite));
            south = std::min(south, centre_z + std::nextafter(tile_z, -infinite));
            north = std::max(north, centre_z + std::nextafter(tile_z, infinite));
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
    tiles::product_outcome outcome;
    const auto channel = tiles::build_reach_channel(from.scope, from.view, 0, at.region, at.plane, outcome);
    REQUIRE_FALSE(outcome.failed());
    CHECK(std::ranges::equal(channel->sources, decks_over(from, at)));
    for (const auto& source : channel->sources)
        rows.add(source.region.rx, source.region.rz, source.plane, source.object_slot, source.surface_slot);
}

inline void description_rows(row_digest& rows, const row_source& from) {
    const auto described = tiles::build_world_description(from.view, 0);
    rows.add(described->plane_count, described->metres_per_tile, described->resident.size());
    for (const auto& regions : {described->resident, described->known_unloaded})
        for (const auto region : regions)
            rows.add(region.rx, region.rz);
}

[[nodiscard]] inline std::uint64_t rows_of(const row_source& from, const channel_at& at) {
    row_digest rows;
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
        material_rows(rows, from);
        break;
    case tiles::tile_channel::Objects:
        object_rows(rows, from, at);
        break;
    case tiles::tile_channel::Archetypes:
        archetype_rows(rows, from);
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
