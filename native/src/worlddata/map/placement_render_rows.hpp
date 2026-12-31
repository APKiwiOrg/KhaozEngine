#pragma once

#include "../common/sha256.hpp"
#include "placement_cells.hpp"
#include "placement_routing.hpp"

#include <array>
#include <cstdint>
#include <optional>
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
    digest256 stamp;
    bool roof = false;
    /// The place of its layer in the policy, none for the default distances.
    std::optional<std::uint32_t> layer{};
};

/// A member as MapRenderTransform.ToWeldPlacement gives it to the mesh that is welded in world space.
struct weld_placement {
    float x;
    float y;
    float z;
    float scale;
    float yaw;
};

struct placement_row_input {
    const effective_resolved_placement& placement;
    effective_transform pose;
    std::optional<placement_cell_key> cell;
    std::optional<std::size_t> roof_index;
    bool roof;
};

[[nodiscard]] effective_transform placement_pose(std::span<const standalone_transform> frames,
                                                 const effective_resolved_placement& placement) noexcept;

[[nodiscard]] std::variant<placement_render_geometry, refusal>
make_placement_geometry(const asset_descriptor& asset, effective_transform authored) noexcept;

[[nodiscard]] std::variant<placement_render_row, refusal> make_placement_row(const asset_graph& graph,
                                                                             const placement_row_input& input) noexcept;

[[nodiscard]] std::variant<weld_placement, refusal> make_weld_placement(const effective_transform& pose) noexcept;

/// The members are in ordinal placement ID order.
[[nodiscard]] std::string managed_cluster_stamp(std::string_view closure,
                                                std::span<const placement_render_row> members);
[[nodiscard]] digest256 placement_row_stamp(const asset_graph& graph, const asset_descriptor& asset,
                                            const placement_render_row& row);

} // namespace khaoz::worlddata::map
