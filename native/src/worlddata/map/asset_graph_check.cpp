#include "asset_graph_check.hpp"

#include "asset_graph.hpp"
#include "refusal_error.hpp"

#include <algorithm>
#include <cstdint>
#include <memory>
#include <string>

namespace khaoz::worlddata::map::asset_wire {
namespace {

void check_descriptors(const asset_graph& graph, std::span<const asset_descriptor* const> authored) {
    for (const auto* asset : authored) {
        asset->for_each_reference([&](std::string_view id, asset_resource_kind kind) {
            const auto* resource = graph.find_resource(id);
            if (resource != nullptr && resource->declaration().kind == kind)
                return;
            auto error = refusal(resource ? refusal_reason::reference_kind_mismatch : refusal_reason::reference_missing)
                             .asset_id(std::string_view(asset->id))
                             .resource_id(id)
                             .expected_resource_kind(static_cast<std::uint8_t>(kind));
            if (resource != nullptr)
                error.actual_resource_kind(static_cast<std::uint8_t>(resource->declaration().kind));
            reject(error);
        });
    }
}

} // namespace

void check_asset_graph(const asset_graph& graph, const asset_edges& edges,
                       std::span<const asset_descriptor* const> authored,
                       const std::map<std::string_view, std::size_t, ordinal_less>& resource_ids) {
    check_descriptors(graph, authored);
    const auto count = edges.size();
    std::vector<std::size_t> incoming(count);
    std::vector<std::size_t> last_owner(count, count);
    std::vector<std::vector<std::size_t>> links(count);
    for (std::size_t owner = 0; owner < count; ++owner) {
        const auto& declaration = graph.resource_at(owner).declaration();
        const auto add = [&](std::string_view dependency) {
            const auto found = resource_ids.find(dependency);
            if (found == resource_ids.end())
                reject(refusal(refusal_reason::reference_missing)
                           .resource_id(std::string_view(declaration.reference.id))
                           .dependency_id(dependency)
                           .subject_kind("resource dependency"));
            const auto target = found->second;
            if (last_owner[target] != owner) {
                last_owner[target] = owner;
                links[owner].push_back(target);
                ++incoming[target];
            }
        };
        for (const auto& dependency : declaration.dependencies)
            add(dependency);
        for (const auto dependency : edges[owner])
            add(dependency);
    }

    // Zero-incoming nodes can be removed in any order. The residual is sorted when it becomes a refusal.
    std::vector<std::size_t> ready;
    for (std::size_t index = 0; index < count; ++index)
        if (incoming[index] == 0)
            ready.push_back(index);
    for (std::size_t next = 0; next < ready.size(); ++next)
        for (const auto target : links[ready[next]])
            if (--incoming[target] == 0)
                ready.push_back(target);
    if (ready.size() != count) {
        auto blocked = std::make_shared<std::vector<std::string>>();
        blocked->reserve(count - ready.size());
        for (const auto& [id, index] : resource_ids)
            if (incoming[index] != 0)
                blocked->emplace_back(id);
        reject(refusal(refusal_reason::asset_dependency_cycle).resource_ids(blocked));
    }
}

} // namespace khaoz::worlddata::map::asset_wire
