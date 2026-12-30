#pragma once

#include "cover_objects.hpp"
#include "ground_triangles.hpp"
#include "manifest_foliage.hpp"
#include "placement.hpp"
#include "product_read.hpp"

#include <array>
#include <cstddef>
#include <cstdint>

namespace khaoz::worlddata::tiles {

/// The first rule that takes the density of a sample, in the order in which they apply.
enum class cover_rejection : std::uint8_t {
    none,
    zero_raster,
    absent_region,
    void_underlay,
    underlay_not_allowed,
    water,
    indoors,
    solid,
    roof,
    door,
    edge_fade
};

struct cover_sample {
    float height;
    vec3 normal;
    float density;
    cover_rejection reason;
    /// The overlay where it covers the point, otherwise the underlay. Zero when no rule came to ask for it.
    std::uint16_t visible_material;
};

/// One layer, what the objects take from its plane and the kind of its normals.
struct cover_source {
    const manifest_foliage& layer;
    const cover_exclusions& exclusions;
    bool smooth_normals;
};

/// Samples the layers of one build and reads each tile and each corner normal once for as long as it holds its slot.
class cover_sampler {
  public:
    /// The view has to outlive it.
    cover_sampler(const fp::FpScope& scope, const product_view& view) noexcept : scope_(scope), view_(view) {}

    /// Samples a layer at a point in world metres, in the region that the exclusions were collected for.
    [[nodiscard]] cover_sample sample(const cover_source& source, planar_point at, product_outcome& outcome);

  private:
    /// The cut of one tile with the heights of its corners, indexed by lattice_point.
    struct tile_ground {
        std::array<float, 4> metres;
        std::array<lattice_triangle, 4> triangles;
        std::uint32_t count;
    };
    struct ground_point {
        float height;
        vec3 normal;
        bool overlay;
    };

    /// A scan that goes along a region row by row comes back to a tile before another one takes its slot. The key is
    /// the whole coordinate, so a tile past the edge of the region or on another plane has a slot like any other.
    template <class Value> class tile_slots {
      public:
        /// The value of a tile until the next call. `read` makes it unless the slot has it, and a failed one is not
        /// kept.
        template <class Read> const Value& at(tile_coord tile, const product_outcome& outcome, Read read) {
            const auto column = static_cast<std::uint32_t>(tile.x) % columns,
                       row = static_cast<std::uint32_t>(tile.z) % rows;
            auto& slot = slots_[row * columns + column];
            if (!slot.filled || slot.tile != tile) {
                slot.value = read();
                slot.tile = tile;
                slot.filled = !outcome.failed();
            }
            return slot.value;
        }

      private:
        struct entry {
            tile_coord tile;
            bool filled;
            Value value;
        };
        static constexpr std::uint32_t columns = 64, rows = 4;
        std::array<entry, std::size_t{columns} * rows> slots_{};
    };

    [[nodiscard]] const tile_ground& ground_of(tile_coord tile, product_outcome& outcome);
    [[nodiscard]] vec3 corner_normal(tile_coord corner, product_outcome& outcome);
    [[nodiscard]] vec3 normal_at(tile_coord tile, lattice_point label, product_outcome& outcome);
    [[nodiscard]] ground_point ground_at(tile_coord tile, plan_point local, bool smooth, product_outcome& outcome);

    const fp::FpScope& scope_;
    const product_view& view_;
    tile_slots<tile_ground> grounds_;
    tile_slots<vec3> normals_;
};

/// One sample on its own, which keeps nothing.
[[nodiscard]] cover_sample sample_cover(const fp::FpScope& scope, const product_view& view, const cover_source& source,
                                        planar_point at, product_outcome& outcome);

} // namespace khaoz::worlddata::tiles
