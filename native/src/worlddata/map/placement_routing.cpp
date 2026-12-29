#include "placement_routing.hpp"

#include "map_text.hpp"
#include "scene_generation.hpp"
#include "scoped_scene.hpp"

#include <algorithm>
#include <map>
#include <new>
#include <set>
#include <stdexcept>

namespace khaoz::worlddata::map {
namespace {

using layer_index = std::map<std::string_view, const placement_layer_routing*, ordinal_less>;
using asset_set = std::set<std::string_view, ordinal_less>;

refusal invalid_route() noexcept {
    return refusal(refusal_reason::value_outside_range).operation("PlacementRouting.Create");
}

std::optional<refusal> validate_policy(const asset_graph& catalog, placement_routing_policy policy) {
    if (std::ranges::any_of(policy.animated, blank))
        return invalid_route();
    for (std::size_t i = 0; i < policy.layers.size(); ++i) {
        const auto& layer = policy.layers[i];
        const auto previous = policy.layers.first(i);
        if (blank(layer.id) || std::ranges::find(previous, layer.id, &placement_layer_routing::id) != previous.end())
            return invalid_route().layer_id(layer.id);
        for (const auto asset : layer.assets) {
            if (blank(asset) || std::ranges::any_of(previous, [asset](const auto& other) {
                    return std::ranges::find(other.assets, asset) != other.assets.end();
                }))
                return invalid_route().layer_id(layer.id).asset_id(asset);
        }
    }
    std::optional<std::string_view> conflicting;
    std::string_view conflicting_layer;
    for (const auto& layer : policy.layers) {
        if (!layer.clustered)
            continue;
        for (const auto asset : layer.assets)
            if ((!conflicting || ordinal_less{}(asset, *conflicting)) &&
                std::ranges::find(policy.animated, asset) != policy.animated.end()) {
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

std::optional<refusal> validate_roofs(const effective_product& product, placement_routing_policy policy) {
    if (policy.animated.empty())
        return std::nullopt;
    const auto& placements = product.seating().placements;
    const effective_resolved_placement* first = nullptr;
    for (const auto& roof : product.roofs().intent.roofs) {
        const auto at =
            std::ranges::lower_bound(placements, roof.id, ordinal_less{}, &effective_resolved_placement::id);
        if (at != placements.end() && at->id == roof.id && (first == nullptr || &*at < first) &&
            std::ranges::find(policy.animated, at->asset.value_or("")) != policy.animated.end())
            first = &*at;
    }
    if (first != nullptr)
        return invalid_route().placement_id(first->id).asset_id(first->asset.value_or(""));
    return std::nullopt;
}

} // namespace

std::variant<std::vector<routed_placement>, refusal>
route_placements(const scoped_scene& scene, placement_routing_policy policy,
                 scene_acquisition_admission::workspace* memory) try {
    if (auto invalid = validate_policy(scene.generation().assets().graph(), policy))
        return std::move(*invalid);
    const auto& product = scene.product();
    if (auto invalid = validate_roofs(product, policy))
        return std::move(*invalid);
    const auto& placements = product.seating().placements;
    const auto roof_intent = product.roofs().intent.roofs;
    std::optional<scene_acquisition_admission::workspace> scratch;
    if (memory) {
        scratch.emplace(memory->subscope());
        scratch->reserve(256);
        memory->reserve(placements.size() * routed_placement_bytes);
        scratch->reserve(48 * (policy.animated.size() + roof_intent.size()));
        for (const auto& layer : policy.layers)
            scratch->reserve(56 * layer.assets.size());
    }
    const asset_set animated(policy.animated.begin(), policy.animated.end());
    layer_index layers;
    for (const auto& layer : policy.layers)
        for (const auto asset : layer.assets)
            layers.try_emplace(asset, &layer);
    asset_set roofs;
    for (const auto& roof : roof_intent)
        roofs.insert(roof.id);
    std::vector<routed_placement> result;
    result.reserve(placements.size());
    for (const auto& placement : placements) {
        const auto asset = placement.asset.value_or("");
        const auto selection = layers.find(asset);
        const auto* layer = selection == layers.end() ? nullptr : selection->second;
        auto route = placement_route::ordinary;
        if (layer != nullptr && layer->clustered)
            route = placement_route::cluster;
        else if (animated.contains(asset))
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
