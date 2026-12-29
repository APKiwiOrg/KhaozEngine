#include "placement_routing.hpp"

#include "map_text.hpp"
#include "refusal_error.hpp"
#include "scene_generation.hpp"
#include "scoped_scene.hpp"

#include <algorithm>
#include <map>
#include <new>
#include <set>
#include <stdexcept>

namespace khaoz::worlddata::map {
namespace {

using asset_set = std::set<std::string_view, ordinal_less>;

refusal invalid_route() noexcept {
    return refusal(refusal_reason::value_outside_range).operation("PlacementRouting.Create");
}

struct policy_scan {
    placement_routing_policy policy;

    bool add_layer(const placement_layer_routing& layer) const {
        const auto previous = policy.layers.first(static_cast<std::size_t>(&layer - policy.layers.data()));
        return std::ranges::find(previous, layer.id, &placement_layer_routing::id) == previous.end();
    }

    bool add_asset(std::string_view asset, const placement_layer_routing& layer) const {
        const auto previous = policy.layers.first(static_cast<std::size_t>(&layer - policy.layers.data()));
        return std::ranges::none_of(previous, [asset](const auto& earlier) {
            return std::ranges::find(earlier.assets, asset) != earlier.assets.end();
        });
    }

    bool animated(std::string_view asset) const {
        return std::ranges::find(policy.animated, asset) != policy.animated.end();
    }
};

struct policy_builder {
    checked_placement_policy& policy;
    std::set<std::string_view, std::less<>> layer_ids;

    bool add_layer(const placement_layer_routing& layer) { return layer_ids.insert(layer.id).second; }

    bool add_asset(std::string_view asset, const placement_layer_routing& layer) {
        return policy.layers.try_emplace(asset, &layer).first->second == &layer;
    }

    bool animated(std::string_view asset) const { return policy.animated.contains(asset); }
};

template <typename Lookup>
std::optional<refusal> validate_policy(const asset_graph& catalog, placement_routing_policy policy, Lookup& lookup) {
    if (std::ranges::any_of(policy.animated, blank))
        return invalid_route();
    for (const auto& layer : policy.layers) {
        if (blank(layer.id) || !lookup.add_layer(layer))
            return invalid_route().layer_id(layer.id);
        for (const auto asset : layer.assets)
            if (blank(asset) || !lookup.add_asset(asset, layer))
                return invalid_route().layer_id(layer.id).asset_id(asset);
    }
    std::optional<std::string_view> conflicting;
    std::string_view conflicting_layer;
    for (const auto& layer : policy.layers) {
        if (!layer.clustered)
            continue;
        for (const auto asset : layer.assets)
            if ((!conflicting || ordinal_less{}(asset, *conflicting)) && lookup.animated(asset)) {
                conflicting = asset;
                conflicting_layer = layer.id;
            }
    }
    if (conflicting)
        return invalid_route().asset_id(*conflicting).layer_id(conflicting_layer);
    for (const auto& layer : policy.layers)
        for (const auto asset : layer.assets) {
            const auto* descriptor = catalog.find_asset(asset);
            if (descriptor == nullptr)
                return invalid_route().layer_id(layer.id).asset_id(asset);
            if (layer.lods != 0 && layer.lods != descriptor->lod_resource_ids.size())
                return invalid_route()
                    .layer_id(layer.id)
                    .asset_id(asset)
                    .actual_count(static_cast<std::int64_t>(layer.lods))
                    .expected_count(static_cast<std::int64_t>(descriptor->lod_resource_ids.size()));
        }
    return std::nullopt;
}

template <typename IsAnimated>
std::optional<refusal> validate_roofs(const effective_product& product, IsAnimated is_animated) {
    const auto& placements = product.seating().placements;
    const effective_resolved_placement* first = nullptr;
    for (const auto& roof : product.roofs().intent.roofs) {
        const auto at =
            std::ranges::lower_bound(placements, roof.id, ordinal_less{}, &effective_resolved_placement::id);
        if (at != placements.end() && at->id == roof.id && (first == nullptr || &*at < first) &&
            is_animated(at->asset.value_or("")))
            first = &*at;
    }
    if (first != nullptr)
        return invalid_route().placement_id(first->id).asset_id(first->asset.value_or(""));
    return std::nullopt;
}

std::optional<refusal> policy_before_memory(const scoped_scene& scene, placement_routing_policy policy) {
    // A policy refusal still takes precedence when the routing index cannot be admitted.
    policy_scan scan{policy};
    if (auto invalid = validate_policy(scene.generation().assets().graph(), policy, scan))
        return invalid;
    if (!policy.animated.empty())
        if (auto invalid = validate_roofs(scene.product(), [&](auto asset) { return scan.animated(asset); }))
            return invalid;
    return std::nullopt;
}

} // namespace

std::variant<checked_placement_policy, refusal>
check_placement_policy(const scoped_scene& scene, placement_routing_policy policy,
                       scene_acquisition_admission::workspace* memory) try {
    std::optional<scene_acquisition_admission::workspace> layer_ids;
    if (memory) {
        memory->reserve(256);
        layer_ids.emplace(memory->subscope());
        layer_ids->reserve(48U * policy.layers.size());
        memory->reserve(48U * policy.animated.size());
        for (const auto& layer : policy.layers)
            memory->reserve(56U * layer.assets.size());
    }
    checked_placement_policy checked;
    checked.animated.insert(policy.animated.begin(), policy.animated.end());
    policy_builder builder{checked, {}};
    if (auto invalid = validate_policy(scene.generation().assets().graph(), policy, builder))
        return std::move(*invalid);
    return checked;
} catch (const refusal_error&) {
    if (auto invalid = policy_before_memory(scene, policy))
        return std::move(*invalid);
    throw;
} catch (const std::bad_alloc&) {
    return policy_before_memory(scene, policy).value_or(refusal(refusal_reason::out_of_memory));
} catch (const std::length_error&) {
    return policy_before_memory(scene, policy).value_or(refusal(refusal_reason::out_of_memory));
}

std::variant<std::vector<routed_placement>, refusal> route_placements(const scoped_scene& scene,
                                                                      placement_routing_policy policy,
                                                                      scene_acquisition_admission::workspace* memory) {
    std::optional<scene_acquisition_admission::workspace> policy_memory;
    if (memory)
        policy_memory.emplace(memory->subscope());
    auto checked = check_placement_policy(scene, policy, policy_memory ? &*policy_memory : nullptr);
    if (auto* invalid = std::get_if<refusal>(&checked))
        return std::move(*invalid);
    return route_checked_placements(scene, std::get<checked_placement_policy>(checked), memory);
}

std::variant<std::vector<routed_placement>, refusal>
route_checked_placements(const scoped_scene& scene, const checked_placement_policy& policy,
                         scene_acquisition_admission::workspace* memory) try {
    const auto& product = scene.product();
    if (!policy.animated.empty())
        if (auto invalid = validate_roofs(product, [&](auto asset) { return policy.animated.contains(asset); }))
            return std::move(*invalid);
    const auto& placements = product.seating().placements;
    const auto roof_intent = product.roofs().intent.roofs;
    std::optional<scene_acquisition_admission::workspace> scratch;
    if (memory) {
        scratch.emplace(memory->subscope());
        memory->reserve(placements.size() * routed_placement_bytes);
        scratch->reserve(48U * roof_intent.size());
    }
    asset_set roofs;
    for (const auto& roof : roof_intent)
        roofs.insert(roof.id);
    std::vector<routed_placement> result;
    result.reserve(placements.size());
    for (const auto& placement : placements) {
        const auto asset = placement.asset.value_or("");
        const auto selection = policy.layers.find(asset);
        const auto* layer = selection == policy.layers.end() ? nullptr : selection->second;
        auto route = placement_route::ordinary;
        if (layer != nullptr && layer->clustered)
            route = placement_route::cluster;
        else if (policy.animated.contains(asset))
            route = placement_route::animated;
        const bool roof = roofs.contains(placement.id);
        result.push_back({&placement, layer, route, roof});
    }
    return result;
} catch (const std::bad_alloc&) {
    return refusal(refusal_reason::out_of_memory);
} catch (const std::length_error&) {
    return refusal(refusal_reason::out_of_memory);
}

} // namespace khaoz::worlddata::map
