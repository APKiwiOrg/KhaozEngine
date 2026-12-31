#pragma once

#include "common/fp_scope.hpp"
#include "khaoz/worlddata/tiles_read.hpp"
#include "tiles_product_reads.hpp"
#include "worlddata/terrain/cover.hpp"
#include "worlddata/tiles/archetypes_channel.hpp"
#include "worlddata/tiles/cover_channel.hpp"
#include "worlddata/tiles/cover_objects.hpp"
#include "worlddata/tiles/cover_settings.hpp"
#include "worlddata/tiles/cover_surface.hpp"
#include "worlddata/tiles/ground_channel.hpp"
#include "worlddata/tiles/height_channel.hpp"
#include "worlddata/tiles/interior_volumes.hpp"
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

/// Not a mask bit. The world description has no region, so it goes under region (0, 0) and plane zero.
inline constexpr std::uint32_t description = 1U << 31U;
/// The interiors go under the same region and plane.
inline constexpr std::uint32_t interiors = 0x10000;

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

inline void add_rows(row_digest& rows, const tiles::height_channel& channel) {
    add_origin(rows, channel.origin);
    for (const auto& corner : channel.corners) {
        add_sample(rows, corner.legacy);
        add_sample(rows, corner.strict);
        rows.add(corner.availability, corner.inspected_count, corner.blocking_owner.rx, corner.blocking_owner.rz);
        for (const auto region : corner.inspected)
            rows.add(region.rx, region.rz);
    }
}

inline void add_rows(row_digest& rows, const tiles::ground_channel& channel) {
    add_origin(rows, channel.origin);
    for (const auto& cell : channel.cells)
        rows.add(cell.underlay, cell.overlay, cell.settings, cell.authored_shape, cell.raw_rotation, cell.effective_cut,
                 cell.split_sw_ne, cell.drawable, cell.triangle_offset, cell.triangle_count);
    for (const auto& triangle : channel.triangles) {
        rows.add(triangle.overlay, triangle.source.x, triangle.source.z, triangle.source.plane, triangle.ordinal);
        for (const auto& vertex : {triangle.a, triangle.b, triangle.c})
            rows.add(vertex.label, vertex.local_metres.x, vertex.local_metres.y, vertex.local_metres.z);
    }
}

inline void add_rows(row_digest& rows, const tiles::water_channel& channel) {
    add_origin(rows, channel.origin);
    for (const auto& body : channel.bodies)
        rows.add(body.surface_y_metres, body.rectangle_offset, body.rectangle_count);
    for (const auto& cover : channel.rectangles)
        rows.add(cover.x, cover.z, cover.width, cover.height);
}

inline void add_rows(row_digest& rows, const tiles::materials_channel& channel) {
    for (const auto& row : channel.materials) {
        rows.add(row.key, row.id, row.kind, row.is_file, row.has_feather, row.tiling, row.has_steep,
                 row.steep_material_key);
        for (const auto& text : {row.name, row.color, row.texture, row.normal_texture, row.roughness_texture,
                                 row.height_texture, row.source_name})
            rows.add(text.offset_bytes, text.length_bytes, text.present);
        for (const auto& scalar : {row.texture_repeats_per_metre, row.height_blend_sharpness, row.feather_width_metres,
                                   row.feather_breakup, row.steep_from_degrees, row.steep_to_degrees})
            rows.add(scalar.value, scalar.present);
    }
    for (const auto byte : channel.text_utf16le)
        rows.add(byte);
}

inline tiles::walk_product walk_of(const row_source& from, tiles::region_coord region, std::int32_t plane) {
    tiles::product_outcome outcome;
    auto product = tiles::build_walk_rows(from.scope, from.snapshot, region, plane, outcome);
    REQUIRE_FALSE(outcome.failed());
    return product;
}

inline void add_rows(row_digest& rows, const tiles::walk_channel& channel) {
    add_origin(rows, channel.origin);
    for (const auto& row : channel.surfaces)
        rows.add(row.source.object_slot, row.source.surface_slot, row.object_id, row.archetype_key.offset_bytes,
                 row.archetype_key.length_bytes, row.anchor_tile.x, row.anchor_tile.z, row.rotated_size_x,
                 row.rotated_size_z, row.mesh_min_x, row.mesh_max_x, row.mesh_min_z, row.mesh_max_z, row.anchor_local_x,
                 row.anchor_local_z, row.legacy_world_x, row.legacy_world_z, row.anchor_y, row.local_height, row.top_y,
                 row.cos_yaw, row.sin_yaw, row.roof, row.valid);
    for (const auto byte : channel.text_utf16le)
        rows.add(byte);
}

inline void add_rows(row_digest& rows, const tiles::objects_channel& channel) {
    add_origin(rows, channel.origin);
    for (const auto& row : channel.objects) {
        const auto& placed = row.placement;
        rows.add(row.object_slot, row.object_id, row.archetype_key.offset_bytes, row.archetype_key.length_bytes,
                 row.archetype_key.present, row.anchor_tile.x, row.anchor_tile.z, row.raw_rotation, placed.resolved,
                 placed.roof, placed.rotated_size_x, placed.rotated_size_z, placed.anchor_local_x,
                 placed.anchor_local_z, placed.anchor_y, placed.yaw_radians);
    }
    for (const auto byte : channel.text_utf16le)
        rows.add(byte);
}

inline void add_rows(row_digest& rows, const tiles::archetypes_channel& channel) {
    const auto add_range = [&](const tiles::text_range& text) {
        rows.add(text.offset_bytes, text.length_bytes, text.present);
    };
    for (const auto& row : channel.archetypes) {
        for (const auto& text : {row.key, row.mesh, row.lod_mesh, row.source_name})
            add_range(text);
        rows.add(row.is_file, row.roof, row.size_x, row.size_z, row.yaw_offset_degrees, row.collision, row.tag_offset,
                 row.tag_count);
    }
    for (const auto& tag : channel.tags)
        add_range(tag);
    for (const auto byte : channel.text_utf16le)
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

inline void add_rows(row_digest& rows, const tiles::reach_channel& channel) {
    for (const auto& source : channel.sources)
        rows.add(source.region.rx, source.region.rz, source.plane, source.object_slot, source.surface_slot);
}

inline void add_rows(row_digest& rows, const tiles::cover_channel& channel) {
    for (const auto& row : channel.instances)
        rows.add(row.position.x, row.position.y, row.position.z, row.normal.x, row.normal.y, row.normal.z, row.scale,
                 row.yaw_radians, row.thinning_rank, row.layer, row.model);
    for (const auto& row : channel.layers)
        rows.add(row.model_offset, row.model_count, row.instance_offset, row.instance_count);
    for (const auto& key : channel.models)
        rows.add(key.offset_bytes, key.length_bytes, key.present);
    for (const auto byte : channel.text_utf16le)
        rows.add(byte);
}

/// A layer and the address of a plant in it.
struct plant_place {
    std::uint32_t layer;
    float x, z;
    bool operator==(const plant_place&) const = default;
};

/// The plants over one region without their root offset. It looks at every stored body, so a list that names too few
/// regions cannot hide one.
inline std::vector<plant_place> plants_over(const row_source& from, tiles::region_coord region) {
    namespace terrain = worlddata::terrain;
    constexpr std::uint32_t density_channel = 2;
    std::vector<plant_place> found;
    tiles::product_outcome outcome;
    const auto& layers = tiles::foliage_of(from.snapshot);
    const auto objects = tiles::collect_cover_objects(from.scope, from.view, layers, region, from.view.order, outcome);
    const auto area = tiles::area_of(from.scope, from.view, region);
    std::uint32_t index = 0;
    for (const auto& row : layers) {
        const auto& layer = tiles::required_row(row);
        const auto scan = tiles::required_row(tiles::lattice_over(from.scope, area, layer.spacing));
        for (auto z = scan.first_z; z <= scan.last_z; ++z)
            for (auto x = scan.first_x; x <= scan.last_x; ++x) {
                const terrain::cover_address address{x, z, layer.seed};
                const auto candidate = terrain::make_cover_candidate(from.scope, address, layer.spacing);
                const tiles::planar_point at{candidate.world_x, candidate.world_z};
                if (area.holds(at) && terrain::cover_channel(from.scope, address, density_channel) <
                                          tiles::cover_sampler(from.scope, from.view)
                                              .sample({layer, objects.on(layer.plane), true}, at, outcome)
                                              .density)
                    found.push_back({index, at.x, at.z});
            }
        ++index;
    }
    REQUIRE_FALSE(outcome.failed());
    return found;
}

inline void add_rows(row_digest& rows, const tiles::world_description& described) {
    rows.add(described.plane_count, described.metres_per_tile, described.resident.size());
    for (const auto& regions : {described.resident, described.known_unloaded})
        for (const auto region : regions)
            rows.add(region.rx, region.rz);
}

inline void add_rows(row_digest& rows, const tiles::world_interiors& built) {
    const auto add_sides = [&](const tiles::tile_sides& sides) {
        rows.add(sides.west_x, sides.east_x, sides.north_z, sides.south_z);
    };
    const auto add_range = [&](const tiles::text_range& text) {
        rows.add(text.offset_bytes, text.length_bytes, text.present);
    };
    rows.add(built.cell_metres, built.volumes.size(), built.roofs.size(), built.unsafe_walls.size());
    for (const auto& row : built.volumes) {
        rows.add(row.tiles.x, row.tiles.z, row.tiles.width, row.tiles.height, row.lowest_plane, row.top_plane,
                 row.floor_y_metres, row.ceiling_y_metres, row.roof_offset, row.roof_count);
        add_sides(row.sides);
    }
    for (const auto roof : built.roof_references)
        rows.add(roof);
    for (const auto& row : built.roofs) {
        rows.add(row.object_id, row.anchor_tile.x, row.anchor_tile.z, row.anchor_tile.plane, row.rotated_size_x,
                 row.rotated_size_z);
        for (const auto& text : {row.archetype_key, row.archetype_id, row.mesh})
            add_range(text);
        add_sides(row.sides);
        for (const auto& axis : row.local_to_world.rows)
            for (const float value : axis)
                rows.add(value);
    }
    for (const auto& row : built.unsafe_walls) {
        rows.add(row.object_id, row.tile.x, row.tile.z, row.tile.plane, row.reason);
        add_range(row.archetype_key);
        add_sides(row.sides);
    }
    for (const auto byte : built.text_utf16le)
        rows.add(byte);
}

/// The rows of a finished channel or description, without its generation.
template <class Product> [[nodiscard]] std::uint64_t digest_of(const Product& product) {
    row_digest rows;
    add_rows(rows, product);
    return rows.value();
}

/// Zero for an empty slot.
[[nodiscard]] inline slot_values<std::uint64_t> digests_of(const tiles::tile_region_products& products) {
    return each_slot(products, [](const auto& slot) { return slot ? digest_of(*slot) : 0; });
}

/// The channel that a builder makes of one region. The read of it has to succeed.
template <class Build> auto built_channel(const row_source& from, const channel_at& at, Build build) {
    tiles::product_outcome outcome;
    auto channel = build(from.scope, from.view, 0, at.region, at.plane, outcome);
    REQUIRE_FALSE(outcome.failed());
    return channel;
}

/// A batch belongs to a region and to no plane. The layers of these worlds have no root offset.
[[nodiscard]] inline std::uint64_t cover_rows_of(const row_source& from, const channel_at& at) {
    tiles::product_outcome outcome;
    const auto channel = tiles::build_cover_channel(from.scope, from.view, 0, at.region,
                                                    at.channel == tiles::tile_channel::Cover, outcome);
    REQUIRE_FALSE(outcome.failed());
    std::vector<plant_place> planted;
    for (const auto& row : channel->instances)
        planted.push_back({row.layer, row.position.x, row.position.z});
    CHECK((planted == plants_over(from, at.region)));
    return digest_of(*channel);
}

[[nodiscard]] inline std::uint64_t rows_of(const row_source& from, const channel_at& at) {
    switch (at.channel) {
    case tiles::tile_channel::Height:
        return digest_of(*built_channel(from, at, tiles::build_height_channel));
    case tiles::tile_channel::Ground:
        return digest_of(*built_channel(from, at, tiles::build_ground_channel));
    case tiles::tile_channel::Walk:
        return digest_of(*built_channel(from, at, tiles::build_walk_channel));
    case tiles::tile_channel::Reach: {
        const auto channel = built_channel(from, at, tiles::build_reach_channel);
        CHECK(std::ranges::equal(channel->sources, decks_over(from, at)));
        return digest_of(*channel);
    }
    case tiles::tile_channel::Water:
        return digest_of(*built_channel(from, at, tiles::build_water_channel));
    case tiles::tile_channel::Materials:
        return digest_of(*tiles::build_materials_channel(from.view, 0));
    case tiles::tile_channel::Objects:
        return digest_of(*built_channel(from, at, tiles::build_objects_channel));
    case tiles::tile_channel::Archetypes:
        return digest_of(*tiles::build_archetypes_channel(from.view, 0));
    case tiles::tile_channel::Cover:
    case tiles::tile_channel::CoverFlat:
        return cover_rows_of(from, at);
    case description:
        return digest_of(*tiles::build_world_description(from.view, 0));
    case interiors: {
        tiles::product_outcome outcome;
        const auto built = tiles::build_world_interiors(from.scope, from.view, 0, outcome);
        REQUIRE_FALSE(outcome.failed());
        return digest_of(*built);
    }
    default:
        FAIL("No such channel");
        return 0;
    }
}

} // namespace khaoz::test::channels
