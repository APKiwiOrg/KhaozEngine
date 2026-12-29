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

std::optional<refusal> index_policy(const asset_graph& catalog, placement_routing_policy policy,
                                    const asset_set& animated, layer_index& indexed) {
    asset_set layer_ids;
    for (const auto& layer : policy.layers) {
        if (blank(layer.id) || !layer_ids.insert(layer.id).second)
            return invalid_route().layer_id(layer.id);
        for (const auto asset : layer.assets) {
            const auto [entry, added] = indexed.try_emplace(asset, &layer);
            if (blank(asset) || (!added && entry->second != &layer))
                return invalid_route().layer_id(layer.id).asset_id(asset);
        }
    }
    for (const auto asset : animated) {
        const auto layer = indexed.find(asset);
        if (layer != indexed.end() && layer->second->clustered)
            return invalid_route().asset_id(asset).layer_id(layer->second->id);
    }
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

} // namespace

std::variant<std::vector<routed_placement>, refusal> route_placements(const scoped_scene& scene,
                                                                      placement_routing_policy policy) noexcept try {
    if (std::ranges::any_of(policy.animated, blank))
        return invalid_route();
    const asset_set animated(policy.animated.begin(), policy.animated.end());
    layer_index layers;
    if (auto invalid = index_policy(scene.generation().assets().graph(), policy, animated, layers))
        return std::move(*invalid);

    const auto& product = scene.product();
    asset_set roofs;
    for (const auto& roof : product.roofs().intent.roofs)
        roofs.insert(roof.id);
    const auto& placements = product.seating().placements;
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
        if (roof && route == placement_route::animated)
            return invalid_route().placement_id(placement.id).asset_id(asset);
        result.push_back({&placement, layer, route, roof});
    }
    return result;
} catch (const std::bad_alloc&) {
    return refusal(refusal_reason::out_of_memory);
} catch (const std::length_error&) {
    return refusal(refusal_reason::out_of_memory);
}

} // namespace khaoz::worlddata::map
