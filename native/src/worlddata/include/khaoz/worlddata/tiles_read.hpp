#pragma once

#include "common/fp_scope.hpp"
#include "khaoz/khaoz_core.h"
#include "worlddata/store/version.hpp"
#include "worlddata/tiles/read_types.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <memory>
#include <span>
#include <string_view>

namespace khaoz::worlddata::tiles {

namespace tile_channel {
inline constexpr uint32_t Height = 1;
inline constexpr uint32_t Ground = 2;
inline constexpr uint32_t Walk = 4;
inline constexpr uint32_t Reach = 8;
inline constexpr uint32_t Water = 16;
inline constexpr uint32_t Materials = 32;
inline constexpr uint32_t Objects = 64;
inline constexpr uint32_t Archetypes = 128;
// Both hold the whole document's cover of one region, with smooth or with flat ground normals.
inline constexpr uint32_t Cover = 256;
inline constexpr uint32_t CoverFlat = 512;
} // namespace tile_channel

namespace tile_setting {
inline constexpr uint8_t Blocked = 1;
inline constexpr uint8_t Indoors = 2;
inline constexpr uint8_t Bridge = 4;
inline constexpr uint8_t NoDraw = 8;
inline constexpr uint8_t FeatherOverlay = 16;
} // namespace tile_setting

namespace tile_cut {
inline constexpr uint8_t Full = 0;
inline constexpr uint8_t DiagonalHalf = 1;
inline constexpr uint8_t CornerQuarter = 2;
inline constexpr uint8_t CornerThreeQuarter = 3;
} // namespace tile_cut

struct region_read_request {
    region_coord region;
    int32_t plane;
    uint32_t mask;
    uint64_t expected_lineage, expected_binding;
};

enum class region_read_refusal_reason : uint8_t {
    None,
    InvalidMask,
    AbsentPlane,
    MissingTarget,
    WrongFamily,
    WrongLineage,
    IncompleteCoverage,
    WrongCatalog,
    ManagedOnlyInputs,
    ReentrantRead
};

struct region_read_refusal {
    region_read_request request;
    region_read_refusal_reason reason;
    bool has_key;
    block_key offending_key;
};

struct tile_coord {
    int32_t x, z, plane;
    bool operator==(const tile_coord&) const = default;
};

struct tile_origin {
    int32_t x, z;
    float metres_per_tile;
};

struct vec3 {
    float x, y, z;
    bool operator==(const vec3&) const = default;
};

// Rows M11 to M44 for row vectors, so the last row is the translation.
struct world_matrix {
    std::array<std::array<float, 4>, 4> rows;
    bool operator==(const world_matrix&) const = default;
};

// Exclusive far edges. Add them up in 64 bits, because the last tile of the world ends past the signed 32-bit range.
struct tile_rectangle {
    int32_t x, z, width, height;
    bool operator==(const tile_rectangle&) const = default;
};

enum class lattice_point : uint8_t { Sw, Se, Nw, Ne, MidS, MidE, MidN, MidW };

vec3 lattice_position(const fp::FpScope& scope, const version& snapshot, tile_coord tile, lattice_point point,
                      tile_origin origin);

struct corner_heights_cm {
    int16_t sw, se, nw, ne;
};

struct cell_cut {
    uint8_t shape, raw_rotation;
};

struct lattice_triangle {
    lattice_point a, b, c;
    bool overlay;
};

[[nodiscard]] bool split_sw_ne(corner_heights_cm corners, cell_cut authored) noexcept;
[[nodiscard]] uint32_t triangulate(cell_cut cut, bool sw_ne, std::span<lattice_triangle, 4> into) noexcept;

// Clear when the archetype key does not resolve. The local anchor is the centre of the turned footprint in metres from
// the origin tile, and anchor_y is absolute metres. The yaw is unsnapped, with one quarter turn at minus half pi.
struct object_placement {
    bool resolved, roof;
    int32_t rotated_size_x, rotated_size_z;
    float anchor_local_x, anchor_local_z, anchor_y;
    float yaw_radians;
};

// Places the archetype with this ordinal key on a tile, after a raw count of quarter turns. The caller names the key,
// so an override moves the anchor with its own footprint. The local anchor is scaled by origin.metres_per_tile, as in
// lattice_position. The version needs a catalog. Throws std::out_of_range when the key resolves but the height of its
// anchor cannot be read.
[[nodiscard]] object_placement place_object(const fp::FpScope& scope, const version& snapshot,
                                            std::u16string_view archetype_key, tile_coord anchor_tile, int32_t rotation,
                                            tile_origin origin);

struct corner_sample {
    int16_t height_cm;
    float height_metres;
    bool has_owner;
    region_coord owner;
    int32_t source_plane;
    int16_t source_cm;
    bool authored;
};

enum class corner_availability : uint8_t { Missing, KnownUnloaded, Available };

struct corner_result {
    corner_sample legacy, strict;
    corner_availability availability;
    std::array<region_coord, 4> inspected;
    uint8_t inspected_count;
    // Meaningful only when availability is Missing or KnownUnloaded.
    region_coord blocking_owner;
};

struct height_channel {
    static constexpr std::size_t stride = 67;
    static constexpr int32_t halo = 1;
    uint64_t generation;
    tile_origin origin;
    std::span<const corner_result, stride * stride> corners;
};

struct cell_desc {
    uint16_t underlay, overlay;
    uint8_t settings, authored_shape, raw_rotation, effective_cut;
    bool split_sw_ne, drawable;
    uint32_t triangle_offset, triangle_count;
};

struct ground_vertex {
    lattice_point label;
    vec3 local_metres;
};

struct ground_triangle {
    ground_vertex a, b, c;
    // The raw triangulation flag, set even without an overlay: paint cell.overlay only when it is nonzero.
    bool overlay;
    tile_coord source;
    uint32_t ordinal;
};

struct ground_channel {
    static constexpr std::size_t stride = 68;
    static constexpr int32_t halo = 2;
    uint64_t generation;
    tile_origin origin;
    std::span<const cell_desc, stride * stride> cells;
    std::span<const ground_triangle> triangles;
};

struct text_range {
    uint32_t offset_bytes, length_bytes;
    bool present;
    bool operator==(const text_range&) const = default;
};

struct optional_scalar {
    float value;
    bool present;
};

struct material_row {
    uint16_t key, id;
    material_kind kind;
    text_range name, color, texture, normal_texture, roughness_texture, height_texture;
    text_range source_name;
    bool is_file;
    optional_scalar texture_repeats_per_metre, height_blend_sharpness;
    bool has_feather;
    optional_scalar feather_width_metres, feather_breakup;
    anti_tiling tiling;
    bool has_steep;
    uint16_t steep_material_key;
    optional_scalar steep_from_degrees, steep_to_degrees;
};

struct materials_channel {
    uint64_t generation;
    std::span<const material_row> materials;
    std::span<const uint8_t> text_utf16le;
};

struct surface_source {
    region_coord region;
    int32_t plane;
    uint32_t object_slot, surface_slot;
    bool operator==(const surface_source&) const = default;
};

struct walk_descriptor {
    surface_source source;
    int64_t object_id;
    text_range archetype_key;
    tile_coord anchor_tile;
    int32_t rotated_size_x, rotated_size_z;
    float mesh_min_x, mesh_max_x, mesh_min_z, mesh_max_z;
    float anchor_local_x, anchor_local_z;
    // For parity with the managed query only: float32 world metres are too coarse for placement far from the origin.
    float legacy_world_x, legacy_world_z;
    float anchor_y, local_height, top_y;
    float cos_yaw, sin_yaw;
    bool roof, valid;
};

struct walk_channel {
    uint64_t generation;
    tile_origin origin;
    std::span<const walk_descriptor> surfaces;
    std::span<const uint8_t> text_utf16le;
};

struct reach_channel {
    uint64_t generation;
    std::span<const surface_source> sources;
};

struct water_rectangle {
    int32_t x, z, width, height;
};

struct water_body {
    float surface_y_metres;
    uint32_t rectangle_offset, rectangle_count;
};

struct water_channel {
    uint64_t generation;
    tile_origin origin;
    std::span<const water_body> bodies;
    std::span<const water_rectangle> rectangles;
};

struct object_row {
    // Indexes the region's objects over all planes, as in surface_source.
    uint32_t object_slot;
    int64_t object_id;
    text_range archetype_key;
    tile_coord anchor_tile;
    int32_t raw_rotation;
    object_placement placement;
};

struct objects_channel {
    uint64_t generation;
    tile_origin origin;
    std::span<const object_row> objects;
    std::span<const uint8_t> text_utf16le;
};

struct archetype_row {
    text_range key, mesh, lod_mesh, source_name;
    bool is_file, roof;
    // The footprint in tiles, before any turn.
    int32_t size_x, size_z;
    float yaw_offset_degrees;
    collision_kind collision;
    // Elements of the channel's tags, not bytes.
    uint32_t tag_offset, tag_count;
};

struct archetypes_channel {
    uint64_t generation;
    std::span<const archetype_row> archetypes;
    std::span<const text_range> tags;
    std::span<const uint8_t> text_utf16le;
};

// The position is in float32 world metres, as in the managed instance, and not relative to a region.
struct cover_instance {
    vec3 position, normal;
    float scale, yaw_radians;
    // From 0 up to but not including 1. The rows are not sorted by it.
    float thinning_rank;
    // Elements of the channel's layers and models.
    uint32_t layer, model;
    bool operator==(const cover_instance&) const = default;
};

// Elements of the channel's models and instances, not bytes.
struct cover_layer {
    uint32_t model_offset, model_count;
    uint32_t instance_offset, instance_count;
    bool operator==(const cover_layer&) const = default;
};

struct cover_channel {
    uint64_t generation;
    std::span<const cover_instance> instances;
    // In the order of the document, layers without an instance here included.
    std::span<const cover_layer> layers;
    // Archetype lookup keys, each layer's in its own order. Equal keys have equal ranges.
    std::span<const text_range> models;
    std::span<const uint8_t> text_utf16le;
};

// The matrix of GroundCoverCandidateEvaluator.SurfaceTransform.
[[nodiscard]] world_matrix cover_transform(const fp::FpScope& scope, const cover_instance& row) noexcept;

// Both region lists are sorted by z, then x.
struct world_description {
    uint64_t generation;
    int32_t plane_count;
    float metres_per_tile;
    std::span<const region_coord> resident, known_unloaded;
};

// World metres of the four sides of a tile rectangle, on the cell lattice of interiors. North is the smaller z, except
// for a footprint with a negative size, which keeps its raw edges.
struct tile_sides {
    float west_x, east_x, north_z, south_z;
    bool operator==(const tile_sides&) const = default;
};

struct interior_volume {
    tile_rectangle tiles;
    tile_sides sides;
    int32_t lowest_plane, top_plane;
    float floor_y_metres, ceiling_y_metres;
    // Elements of the product's roof_references, which index its roofs.
    uint32_t roof_offset, roof_count;
    bool operator==(const interior_volume&) const = default;
};

struct interior_roof {
    int64_t object_id;
    // The key that the object stores, then the id and the mesh of the archetype record it resolves to.
    text_range archetype_key, archetype_id, mesh;
    tile_coord anchor_tile;
    int32_t rotated_size_x, rotated_size_z;
    tile_sides sides;
    world_matrix local_to_world;
    bool operator==(const interior_roof&) const = default;
};

enum class unsafe_wall_reason : uint8_t { DiagonalWall, InnerEdge };

struct unsafe_wall {
    int64_t object_id;
    text_range archetype_key;
    tile_coord tile;
    tile_sides sides;
    unsafe_wall_reason reason;
    bool operator==(const unsafe_wall&) const = default;
};

struct world_interiors {
    uint64_t generation;
    // The cell of an interior window for this tile size, at most 0.25 m.
    float cell_metres;
    std::span<const interior_volume> volumes;
    std::span<const uint32_t> roof_references;
    // Every roof of the world by object id, those that no volume names included.
    std::span<const interior_roof> roofs;
    std::span<const unsafe_wall> unsafe_walls;
    std::span<const uint8_t> text_utf16le;
};

struct world_read_request {
    uint64_t expected_lineage, expected_binding;
};

struct tile_column {
    int32_t x, z;
    bool operator==(const tile_column&) const = default;
};

// The indoor tiles that an observer's tile reaches over shared edges, on its plane. It owns its rows.
struct interior_fill {
    static constexpr std::size_t max_tiles = 4096;
    int32_t plane;
    uint32_t tile_count;
    tile_rectangle bounds;
    // One more tile was in reach after max_tiles. A fill of exactly max_tiles without one is complete.
    bool cut_off;
    // The first tile_count by z, then x. The rest have no meaning.
    std::array<tile_column, max_tiles> tiles;
};

// Each handle retains its channel's backing rows independently of the lease and other channels.
struct tile_region_products {
    std::shared_ptr<const height_channel> height;
    std::shared_ptr<const ground_channel> ground;
    std::shared_ptr<const walk_channel> walk;
    std::shared_ptr<const reach_channel> reach;
    std::shared_ptr<const water_channel> water;
    std::shared_ptr<const materials_channel> materials;
    std::shared_ptr<const objects_channel> objects;
    std::shared_ptr<const archetypes_channel> archetypes;
    std::shared_ptr<const cover_channel> cover, cover_flat;
};

struct region_generations {
    uint64_t height, ground, walk, reach, water, materials, objects, archetypes, cover, cover_flat;
};

class tile_product_cache {
  public:
    tile_product_cache();
    ~tile_product_cache();
    tile_product_cache(const tile_product_cache&) = delete;
    tile_product_cache& operator=(const tile_product_cache&) = delete;

    void retire(region_coord region, int32_t plane, uint32_t channels) noexcept;

  private:
    friend khaoz_status read_region_products(tile_product_cache&, const version_lease&, region_read_request,
                                             tile_region_products&, region_read_refusal&) noexcept;
    friend khaoz_status read_world_description(tile_product_cache&, const version_lease&, uint64_t,
                                               std::shared_ptr<const world_description>&,
                                               region_read_refusal&) noexcept;
    friend khaoz_status read_world_interiors(tile_product_cache&, const version_lease&, world_read_request,
                                             std::shared_ptr<const world_interiors>&, region_read_refusal&) noexcept;
    struct impl;
    std::unique_ptr<impl> impl_;
};

[[nodiscard]] khaoz_status read_region_products(tile_product_cache& cache, const version_lease& snapshot,
                                                region_read_request request, tile_region_products& result,
                                                region_read_refusal& refusal) noexcept;
[[nodiscard]] khaoz_status read_region_generations(const version_lease& snapshot, region_read_request request,
                                                   region_generations& result, region_read_refusal& refusal) noexcept;
[[nodiscard]] khaoz_status read_world_description(tile_product_cache& cache, const version_lease& snapshot,
                                                  uint64_t expected_lineage,
                                                  std::shared_ptr<const world_description>& result,
                                                  region_read_refusal& refusal) noexcept;
[[nodiscard]] khaoz_status read_world_interiors(tile_product_cache& cache, const version_lease& snapshot,
                                                world_read_request request,
                                                std::shared_ptr<const world_interiors>& result,
                                                region_read_refusal& refusal) noexcept;
[[nodiscard]] khaoz_status read_world_interiors_generation(const version_lease& snapshot, world_read_request request,
                                                           uint64_t& generation, region_read_refusal& refusal) noexcept;
[[nodiscard]] khaoz_status fill_interior(const version_lease& snapshot, uint64_t expected_lineage, tile_coord seed,
                                         interior_fill& result, region_read_refusal& refusal) noexcept;

} // namespace khaoz::worlddata::tiles
