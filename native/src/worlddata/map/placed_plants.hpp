#pragma once

#include "asset_manifest.hpp"
#include "effective_seats.hpp"
#include "plant_chunk_summary.hpp"

#include <span>
#include <string_view>

namespace khaoz::worlddata::map {

class asset_graph;

/// What the models of the plants of a window are checked against.
struct plant_model_rules {
    const asset_graph& assets;
    /// In ascending order of their ids.
    std::span<const plant_model_extent> extents;
    /// The room that the scope of the window leaves for motion.
    double motion_padding;
};

struct plant_model {
    const asset_descriptor& asset;
    const plant_model_extent& extent;
};

/// Whether an extent has the units of its asset, holds all of it and moves no further than the window allows.
[[nodiscard]] bool plant_extent_fits(const asset_descriptor& asset, const plant_model_extent& extent,
                                     double motion_padding) noexcept;

/// Refuses a model without its asset, or without an extent that fits it.
[[nodiscard]] plant_model require_plant_model(const plant_model_rules& rules, std::string_view id);

/// One placement as a chunk of one row. Its matrix counts from the anchor, its box is in the map.
struct placed_plant {
    plant_columns columns;
    plant_chunk_summary summary;
};

[[nodiscard]] placed_plant make_placed_plant(const plant_model& model, const effective_resolved_placement& placement,
                                             const effective_transform& pose, fp::runtime_math math);

} // namespace khaoz::worlddata::map
