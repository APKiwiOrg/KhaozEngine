#pragma once

#include "effective_annotation_geometry.hpp"
#include "placement_cells.hpp"
#include "placement_routing.hpp"

#include <array>
#include <span>
#include <string>
#include <variant>

namespace khaoz::worlddata::map {

struct placement_render_geometry {
    submission_anchor anchor;
    std::array<float, 16> matrix;
    scene_box bounds;
};

struct placement_render_row {
    std::string_view id;
    std::string_view asset;
    std::optional<std::int64_t> number;
    std::optional<placement_cell_key> cell;
    std::optional<std::size_t> roof_index;
    placement_render_geometry geometry;
    std::string stamp;
    bool roof = false;
};

struct placement_row_input {
    const effective_resolved_placement& placement;
    effective_transform pose;
    std::optional<placement_cell_key> cell;
    std::optional<std::size_t> roof_index;
};

[[nodiscard]] effective_transform placement_pose(const effective_annotation_frames& frames,
                                                 const effective_resolved_placement& placement);

[[nodiscard]] std::variant<placement_render_geometry, refusal>
make_placement_geometry(const asset_descriptor& asset, effective_transform authored) noexcept;

[[nodiscard]] std::variant<placement_render_row, refusal> make_placement_row(const asset_graph& graph,
                                                                             const placement_row_input& input) noexcept;

/// The members are in ordinal placement ID order.
[[nodiscard]] std::string managed_cluster_stamp(std::string_view closure,
                                                std::span<const placement_render_row> members);
[[nodiscard]] std::string placement_row_stamp(const asset_graph& graph, const asset_descriptor& asset,
                                              const placement_render_row& row);

} // namespace khaoz::worlddata::map
