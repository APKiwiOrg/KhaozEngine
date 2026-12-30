#include "effective_seats.hpp"

#include "effective_annotation_geometry.hpp"
#include "map_write.hpp"

#include "common/fp_scope.hpp"

#include <cmath>
#include <set>
#include <stdexcept>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

const prefab_placement_binding& require_binding(std::string_view id,
                                                const std::optional<prefab_placement_binding>& support) {
    if (!support)
        reject(refusal(reason::support_binding_missing).placement_id(id));
    if (support->kind == "Space" && (!support->reference_y || !support->search_below || !support->search_above)) {
        auto error = refusal(reason::support_space_search_missing).placement_id(id);
        if (support->space_id)
            error.space_id(*support->space_id);
        reject(error);
    }
    return *support;
}

prefab_transform presentation(const fp::FpScope& scope, std::string_view id, const effective_transform& pose,
                              exact_point& point) {
    if (const auto error = require_within_world(scope, id, pose.x, pose.y, pose.z))
        reject(*error);
    point = annotation_geometry(resource_pose(pose).point(scope, {}));
    const auto scale = static_cast<float>(pose.scale);
    const auto yaw = static_cast<float>(pose.yaw_radians);
    const bool bad_scale = !std::isfinite(scale) || scale <= 0;
    if (bad_scale || !std::isfinite(yaw))
        reject(refusal(reason::geometry_not_representable)
                   .placement_id(id)
                   .operation("ResolveEffectivePlacements")
                   .field_path(bad_scale ? "$.scale" : "$.yawRadians")
                   .actual_number(bad_scale ? pose.scale : pose.yaw_radians));
    return {{static_cast<float>(pose.x), static_cast<float>(pose.y), static_cast<float>(pose.z)}, yaw, scale};
}

void apply_deltas(effective_seats& result, const effective_enumeration& enumeration) {
    if (result.supports.empty())
        return;
    result.seated_transforms = enumeration.transforms;
    using key = std::pair<std::string_view, std::string_view>;
    std::map<key, effective_transform*> poses;
    for (auto& row : result.seated_transforms)
        poses.emplace(key{row.kind, row.owner_id}, &row.pose);
    std::multimap<std::string_view, effective_transform*> owned;
    for (const auto& owner : enumeration.owners) {
        const auto at = poses.find({owner.key.kind, owner.key.key});
        if (at == poses.end())
            reject(refusal(reason::prefab_state_unreadable));
        owned.emplace(owner.placement, at->second);
    }
    for (const auto& support : result.supports) {
        const auto at = poses.find({"Placement", support.id});
        if (at == poses.end())
            reject(refusal(reason::prefab_state_unreadable));
        auto& y = at->second->y;
        const auto height = static_cast<double>(support.answer.result.world_y);
        const auto delta = height - y;
        y = height;
        const auto [first, last] = owned.equal_range(support.id);
        for (auto row = first; row != last; ++row)
            row->second->y += delta;
    }
}

} // namespace

effective_seat_result resolve_effective_seats(const effective_enumeration& enumeration,
                                              const effective_product_source& source,
                                              std::span<const std::string_view> asset_hashes,
                                              const space_query_limits& limits,
                                              scene_surface_admission* admission) noexcept {
    try {
        const fp::FpScope scope;
        const effective_annotation_frames frames(enumeration.transforms);
        const std::set<std::string_view> standalone(enumeration.standalone_ids.begin(),
                                                    enumeration.standalone_ids.end());
        std::set<std::string_view> missing;
        std::map<std::string_view, std::string_view> provider;
        std::map<std::string_view, const prefab_placement*, ordinal_less> placements;
        for (const auto& row : enumeration.children) {
            if (row.key.kind != "Placement")
                continue;
            const auto* placed = row.payload ? std::get_if<prefab_placement>(&row.payload->value) : nullptr;
            if (!placed || !placements.emplace(row.key.key, placed).second)
                return refusal(reason::prefab_state_unreadable);
            if (!placed->y)
                missing.insert(placed->id);
        }
        for (const auto& row : enumeration.owners)
            if (row.key.kind == "Surface")
                provider.emplace(row.key.key, row.placement);
        effective_seats output;
        output.placements.reserve(placements.size());
        std::size_t tags = 0;
        for (const auto& [id, row] : placements)
            tags += row->tags.size();
        output.placement_tags.reserve(tags);
        std::vector<std::optional<prefab_placement_binding>> bindings;
        bindings.reserve(placements.size());
        for (const auto& [id, row] : placements) {
            const auto* pose = frames.find("Placement", id);
            if (!pose)
                return refusal(reason::prefab_state_unreadable);
            auto binding = row->support_binding;
            if (binding && !standalone.contains(id)) {
                binding = world_support_request(scope, *binding, *pose);
                output.requests.push_back({id, *binding});
            }
            bindings.push_back(binding);
        }
        std::size_t index = 0;
        for (const auto& [id, row] : placements) {
            const auto* transform = frames.find_row("Placement", id);
            const auto& pose = transform->pose;
            const auto rank = static_cast<std::size_t>(transform - enumeration.transforms.data());
            exact_point point;
            auto display = presentation(scope, id, pose, point);
            const auto& binding = bindings[index++];
            if (!row->y) {
                auto support = sample_effective_support(scope, point, require_binding(id, binding),
                                                        {source, asset_hashes, limits, id, false, admission});
                if (support.result.face) {
                    const auto owner = provider.find(support.result.face->owner);
                    if (owner != provider.end() && missing.contains(owner->second))
                        return refusal(reason::support_provider_height_missing)
                            .placement_id(id)
                            .provider_placement_id(owner->second);
                }
                display.position.y = support.result.world_y;
                output.supports.push_back({id, std::move(support)});
            }
            const auto first = output.placement_tags.size();
            output.placement_tags.insert(output.placement_tags.end(), row->tags.begin(), row->tags.end());
            const auto placement_tags = std::span(output.placement_tags).subspan(first, row->tags.size());
            output.placements.push_back({id, row->kind, row->asset_id, row->numeric_id, display, placement_tags, rank});
        }
        apply_deltas(output, enumeration);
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
