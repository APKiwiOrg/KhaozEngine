#include "placement_render_rows.hpp"

#include "common/fp_scope.hpp"
#include "effective_annotation_geometry.hpp"

#include <algorithm>
#include <cmath>
#include <limits>
#include <new>
#include <stdexcept>

namespace khaoz::worlddata::map {
namespace {

float single(double value) {
    const auto result = static_cast<float>(value);
    if (!std::isfinite(result))
        reject(refusal(refusal_reason::geometry_not_representable)
                   .actual_number(value)
                   .operation("RenderTransform.Single"));
    return result;
}

struct yaw_components {
    double sine;
    double cosine;
};

std::array<float, 16> local_matrix(const effective_transform& pose, submission_anchor anchor, yaw_components yaw) {
    const auto scale = single(pose.scale);
    if (scale == 0.0F)
        reject(refusal(refusal_reason::geometry_not_representable)
                   .field_path("Scale")
                   .actual_number(pose.scale)
                   .operation("RenderTransform.ToLocal"));
    const auto diagonal = single(yaw.cosine * pose.scale);
    return {diagonal,
            0.0F,
            single(-yaw.sine * pose.scale),
            0.0F,
            0.0F,
            scale,
            0.0F,
            0.0F,
            single(yaw.sine * pose.scale),
            0.0F,
            diagonal,
            0.0F,
            single(pose.x - static_cast<double>(anchor.x)),
            single(pose.y - static_cast<double>(anchor.y)),
            single(pose.z - static_cast<double>(anchor.z)),
            1.0F};
}

scene_box extents(const asset_descriptor& asset, const effective_transform& pose, yaw_components yaw) noexcept {
    constexpr auto infinity = std::numeric_limits<double>::infinity();
    constexpr auto allowance = .0001;
    scene_box bounds{infinity, infinity, infinity, -infinity, -infinity, -infinity};
    const std::array boxes{&asset.render_bounds, asset.lod_bounds ? &*asset.lod_bounds : nullptr,
                           asset.light_bounds ? &*asset.light_bounds : nullptr};
    const auto unit = static_cast<double>(asset.source_units_to_metres);
    for (const auto* box : boxes) {
        if (box == nullptr)
            continue;
        for (unsigned corner = 0; corner < 8; ++corner) {
            const double x = ((corner & 1U) == 0 ? box->minimum[0] : box->maximum[0]) * unit * pose.scale;
            const double y = ((corner & 2U) == 0 ? box->minimum[1] : box->maximum[1]) * unit * pose.scale;
            const double z = ((corner & 4U) == 0 ? box->minimum[2] : box->maximum[2]) * unit * pose.scale;
            const auto wx = pose.x + yaw.cosine * x + yaw.sine * z, wy = pose.y + y;
            const auto wz = pose.z - yaw.sine * x + yaw.cosine * z;
            bounds.min_x = std::min(bounds.min_x, wx);
            bounds.min_y = std::min(bounds.min_y, wy);
            bounds.min_z = std::min(bounds.min_z, wz);
            bounds.max_x = std::max(bounds.max_x, wx);
            bounds.max_y = std::max(bounds.max_y, wy);
            bounds.max_z = std::max(bounds.max_z, wz);
        }
    }
    return {std::nextafter(bounds.min_x - allowance, -infinity), std::nextafter(bounds.min_y - allowance, -infinity),
            std::nextafter(bounds.min_z - allowance, -infinity), std::nextafter(bounds.max_x + allowance, infinity),
            std::nextafter(bounds.max_y + allowance, infinity),  std::nextafter(bounds.max_z + allowance, infinity)};
}

} // namespace

effective_transform placement_pose(std::span<const standalone_transform> frames,
                                   const effective_resolved_placement& placement) noexcept {
    return frames[placement.transform_rank].pose;
}

std::variant<placement_render_geometry, refusal> make_placement_geometry(const asset_descriptor& asset,
                                                                         effective_transform authored) noexcept try {
    const fp::FpScope fp;
    const auto x = placement_anchor_metres(authored.x), y = placement_anchor_metres(authored.y);
    const auto z = placement_anchor_metres(authored.z);
    if (!x || !y || !z)
        return refusal(refusal_reason::geometry_not_representable);
    const submission_anchor anchor{*x, *y, *z};
    const auto pose = annotation_geometry(valid_pose(fp, authored));
    const auto [sine, cosine] = yaw_sin_cos(fp, pose.yaw_radians);
    const yaw_components yaw{sine, cosine};
    return placement_render_geometry{anchor, local_matrix(pose, anchor, yaw), extents(asset, pose, yaw)};
} catch (const refusal_error& error) {
    return error.detail;
}

std::variant<weld_placement, refusal> make_weld_placement(const effective_transform& pose) noexcept try {
    return weld_placement{single(pose.x), single(pose.y), single(pose.z), single(pose.scale), single(pose.yaw_radians)};
} catch (const refusal_error& error) {
    return error.detail;
}

std::variant<placement_render_row, refusal> make_placement_row(const asset_graph& graph,
                                                               const placement_row_input& input) noexcept try {
    const auto id = input.placement.asset.value_or("");
    const auto* asset = graph.find_asset(id);
    if (asset == nullptr)
        return refusal(refusal_reason::reference_missing).placement_id(input.placement.id).asset_id(id);
    auto placed = make_placement_geometry(*asset, input.pose);
    if (auto* failed = std::get_if<refusal>(&placed))
        return failed->placement_id(input.placement.id).asset_id(id);
    placement_render_row result{input.placement.id,
                                id,
                                input.placement.number,
                                input.cell,
                                input.roof_index,
                                *std::get_if<placement_render_geometry>(&placed),
                                {},
                                input.roof};
    result.stamp = placement_row_stamp(graph, *asset, result);
    return result;
} catch (const std::bad_alloc&) {
    return refusal(refusal_reason::out_of_memory);
} catch (const refusal_error& error) {
    return error.detail;
} catch (const std::length_error&) {
    return refusal(refusal_reason::out_of_memory);
}

} // namespace khaoz::worlddata::map
