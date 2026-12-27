#include "skinned_plan.hpp"

#include "document.hpp"
#include "geometry_budget.hpp"
#include "refusal.hpp"
#include "skin_budget.hpp"
#include "tables.hpp"
#include "work.hpp"

#include <cstdint>
#include <limits>
#include <optional>
#include <vector>

namespace khaoz::render::gltf {

skinned_plan plan_skinned(const loaded_document& document, work_count& work, bool split_material, bool read_vertices) {
    const auto& tables = document.tables;
    const auto& accessors = document.content.accessors;
    const auto budget = budget_skin(tables, accessors, work, read_vertices);

    constexpr auto unused = std::numeric_limits<std::uint32_t>::max();
    std::vector<std::uint32_t> material_parts(split_material ? tables.materials.size() + 1 : 1, unused);
    skinned_plan plan{budget, {}, {}};
    std::uint32_t ordinal = 0;
    for (std::uint32_t mesh = 0; mesh < tables.meshes.size(); ++mesh) {
        const auto& primitives = tables.meshes[mesh].primitives;
        for (std::uint32_t primitive_in_mesh = 0; primitive_in_mesh < primitives.size(); ++primitive_in_mesh) {
            const auto& primitive = primitives[primitive_in_mesh];
            const auto primitive_ordinal = ordinal++;
            const auto attributes = skin_attributes_of(primitive);
            if (!attributes)
                continue;
            const auto material_key = primitive.material ? primitive.material->get() : tables.materials.size();
            auto& part = material_parts[split_material ? material_key : 0];
            if (part == unused) {
                part = static_cast<std::uint32_t>(plan.parts.size());
                plan.parts.push_back({primitive.material});
            }
            auto& output = plan.parts[part];
            const auto vertices = accessors[attributes->position.get()].count;
            const std::uint64_t end = std::uint64_t{output.vertices} + vertices;
            constexpr auto managed_max = std::numeric_limits<std::int32_t>::max();
            if (end > managed_max)
                refuse(refusal_reason::arithmetic_overflow, {gltf_table::primitives, primitive_ordinal}, end,
                       managed_max);
            output.uses.push_back(static_cast<std::uint32_t>(plan.uses.size()));
            plan.uses.push_back(
                {primitive, *attributes, mesh, primitive_in_mesh, primitive_ordinal, part, output.vertices, vertices});
            output.vertices = static_cast<std::uint32_t>(end);
            output.corners += static_cast<std::uint32_t>(primitive_corner_bound(primitive, accessors));
        }
    }
    return plan;
}

void verify_coverage_skin(const document_tables& tables, const skinned_plan& plan) {
    struct candidate_skin {
        std::optional<skin_index> first;
        bool multiple = false;
    };

    const auto fallback =
        tables.skins.empty() ? std::nullopt : std::optional{skin_index::check(0, tables.skins.size(), {})};
    std::vector<candidate_skin> candidates(tables.meshes.size());
    for (const auto& node : tables.nodes) {
        if (!node.mesh || !node.skin)
            continue;
        auto& candidate = candidates[node.mesh->get()];
        if (!candidate.first)
            candidate.first = node.skin;
        else if (candidate.first != node.skin)
            candidate.multiple = true;
    }
    std::optional<skin_index> selected;
    for (const auto& use : plan.uses) {
        const auto& candidate = candidates[use.mesh];
        const auto skin = candidate.first ? candidate.first : fallback;
        if (candidate.multiple || !skin || (selected && selected != skin))
            refuse(refusal_reason::incompatible_skin, {gltf_table::meshes, use.mesh});
        selected = skin;
    }
}

skin_index choose_skin(const document_tables& tables, std::uint32_t mesh) {
    if (tables.skins.empty())
        refuse(refusal_reason::no_skinned_mesh, {gltf_table::meshes, mesh});
    for (const auto& node : tables.nodes)
        if (node.mesh && node.mesh->get() == mesh && node.skin)
            return *node.skin;
    return skin_index::check(0, tables.skins.size(), {});
}

} // namespace khaoz::render::gltf
