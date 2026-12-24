#pragma once

#include "cover_objects.hpp"
#include "manifest_foliage.hpp"
#include "placement.hpp"
#include "product_read.hpp"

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
struct cover_surface {
    const manifest_foliage& layer;
    const cover_exclusions& exclusions;
    bool smooth_normals;
};

/// Samples a layer at a point in world metres. It needs a density of width times height with both at least one, a plane
/// that the world has, a finite point, and a view with its catalog. No object counts outside the window that the
/// exclusions were collected for.
[[nodiscard]] cover_sample sample_cover(const fp::FpScope& scope, const product_view& view,
                                        const cover_surface& surface, planar_point at, product_outcome& outcome);

} // namespace khaoz::worlddata::tiles
