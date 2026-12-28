#include "prefab_asset_rules.hpp"

#include "refusal_error.hpp"
#include "water_block.hpp"

#include <set>
#include <stdexcept>

namespace khaoz::worlddata::map {

std::optional<refusal> validate_leaf_resources(std::span<const prefab_child> children, const verified_assets& assets,
                                               std::optional<std::span<const std::string>> dependencies) noexcept {
    using reason = refusal_reason;
    try {
        std::set<std::string_view, std::less<>> declared;
        if (dependencies)
            declared.insert(dependencies->begin(), dependencies->end());
        const auto require_edge = [&](std::string_view id) {
            if (dependencies && !declared.contains(id))
                reject(refusal(reason::reference_missing).resource_id(id).subject_kind("prefab dependency"));
        };
        for (const auto& child : children) {
            if (const auto* placement = std::get_if<prefab_placement>(&child.value)) {
                const auto id = placement->asset_id.value_or(std::string_view{});
                const auto* leaf = assets.graph().find_asset(id);
                if (!leaf)
                    return refusal(reason::reference_missing).asset_id(id).subject_kind("asset");
                leaf->for_each_reference(
                    [&](std::string_view resource_id, asset_resource_kind) { require_edge(resource_id); });
            } else if (const auto* water = std::get_if<prefab_water_child>(&child.value)) {
                const auto& block = static_cast<const water_block&>(*water->water);
                const auto id = block.bodies().front().render_material;
                const auto* resource = assets.graph().find_resource(id);
                if (!resource)
                    return refusal(reason::reference_missing).resource_id(id).subject_kind("resource");
                const auto kind = resource->declaration().kind;
                if (kind != asset_resource_kind::material)
                    return refusal(reason::reference_kind_mismatch)
                        .resource_id(id)
                        .expected_resource_kind(static_cast<std::uint8_t>(asset_resource_kind::material))
                        .actual_resource_kind(static_cast<std::uint8_t>(kind))
                        .child_key_kind(child.key.kind)
                        .child_key(child.key.key);
                require_edge(id);
            }
        }
        return {};
    } catch (refusal_error& error) {
        return std::move(error.detail);
    } catch (const std::bad_alloc&) {
        return refusal(reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(reason::out_of_memory);
    }
}

} // namespace khaoz::worlddata::map
