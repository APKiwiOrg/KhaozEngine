#include "effective_marker_resolution.hpp"

#include "effective_annotation_geometry.hpp"
#include "map_text.hpp"

#include "common/fp_scope.hpp"

#include <stdexcept>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

prefab_placement_binding support_binding(const prefab_marker_binding& binding) noexcept {
    if (binding.kind == "Surface")
        return {binding.kind, binding.id, {}, {}, {}, {}};
    return {binding.kind, {}, binding.id, binding.reference_y, binding.search_below, binding.search_above};
}

prefab_marker_binding local_binding(const prefab_placement_binding& binding) noexcept {
    return {binding.kind, binding.surface_id.value_or(binding.space_id.value_or(std::string_view{})),
            binding.reference_y.value_or(0), binding.search_below.value_or(0), binding.search_above.value_or(0)};
}

void sample_marker(const fp::FpScope& scope, effective_marker& resolved, prefab_marker& intent,
                   const prefab_marker_binding& authored, const std::optional<effective_transform>& frame,
                   const effective_support_query& query, std::vector<effective_marker_support>& supports) {
    auto binding = support_binding(authored);
    if (frame)
        binding = world_support_request(scope, binding, *frame);
    auto answer = [&] {
        try {
            return sample_effective_support(scope, resolved.point, binding, query);
        } catch (const refusal_error& error) {
            if (error.detail.reason != reason::geometry_not_representable)
                reject(error.detail);
            reject(refusal(reason::geometry_not_representable)
                       .marker_id(intent.id)
                       .support_status(static_cast<std::uint8_t>(support_status::not_representable))
                       .operation("Sample"));
        }
    }();
    const auto& support = answer.result;
    resolved.height =
        effective_marker_height{"Support", binding, support.face, support.space, support.via, support.world_y};
    resolved.point.y = exact_annotation_value(support.world_y);
    if (frame) {
        intent.position.y = 0.F;
        intent.support_binding = local_binding(binding);
    }
    supports.push_back({intent.id, std::move(answer)});
}

} // namespace

effective_marker_resolution_result resolve_effective_markers(std::span<const effective_marker_candidate> candidates,
                                                             const effective_product_source& source,
                                                             std::span<const std::string_view> asset_hashes,
                                                             const space_query_limits& limits,
                                                             scene_surface_admission* admission) noexcept {
    try {
        const fp::FpScope scope;
        effective_marker_resolution output;
        output.intent.reserve(candidates.size());
        output.markers.reserve(candidates.size());
        for (const auto& candidate : candidates) {
            auto row = *candidate.value;
            exact_point point{exact_annotation_value(row.position.x), exact_annotation_value(row.position.y),
                              exact_annotation_value(row.position.z)};
            if (candidate.frame) {
                point = annotation_geometry(resource_pose(*candidate.frame).point(scope, point));
                row.yaw_radians =
                    static_cast<float>(static_cast<double>(row.yaw_radians) + candidate.frame->yaw_radians);
                row.position = {point.x.to_single(), point.y.to_single(), point.z.to_single()};
            }
            auto& resolved = output.markers.emplace_back(
                effective_marker{candidate.value, point, row.yaw_radians, candidate.instance, {}});
            if (row.height_mode == "Support" && row.support_binding)
                sample_marker(scope, resolved, row, *row.support_binding, candidate.frame,
                              {source, asset_hashes, limits, row.id, true, admission}, output.supports);
            else if (row.height_mode == "Explicit")
                resolved.height = effective_marker_height{"Explicit", {}, {}, {}, {}, {}};
            output.intent.push_back(std::move(row));
        }
        const auto id = [](const auto& row) { return row.value->id; };
        const auto sorted = [](const auto& a, const auto& b) { return ordinal_less{}(a.id, b.id); };
        std::ranges::sort(output.intent, sorted);
        std::ranges::sort(output.markers, ordinal_less{}, id);
        for (std::size_t index = 0; index < output.markers.size(); ++index)
            output.markers[index].value = &output.intent[index];
        std::ranges::sort(output.supports, sorted);
        return output;
    } catch (refusal_error& error) {
        return std::move(error.detail);
    } catch (const std::bad_alloc&) {
        return refusal(reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(reason::out_of_memory);
    }
}

} // namespace khaoz::worlddata::map
