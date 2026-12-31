#pragma once

#include "effective_annotations.hpp"
#include "effective_authored.hpp"
#include "effective_source_input.hpp"
#include "refusal_findings.hpp"
#include "roof_intent.hpp"
#include "scene_roofs.hpp"

namespace khaoz::worlddata::map {

struct effective_roof_intent {
    std::vector<prefab_reference> roofs;
    std::vector<prefab_roof_link> links;
    std::vector<prefab_roof_group> groups;
    std::vector<std::string_view> roof_ids;

    std::vector<compact_roof_link> compact_links;
    std::vector<compact_roof_group> compact_groups;
    std::vector<std::string_view> reference_ids;

    [[nodiscard]] roof_intent_view view() const noexcept {
        if (!links.empty() || !groups.empty())
            return {roofs.empty() ? roof_reference_view::resolved(roof_ids) : roof_reference_view(roofs), groups,
                    links};
        return {roofs.empty() ? roof_reference_view::resolved(roof_ids) : roof_reference_view(roofs),
                {compact_groups, reference_ids},
                {compact_links, reference_ids}};
    }

    [[nodiscard]] std::uint64_t reference_count() const noexcept;
    [[nodiscard]] std::uint64_t publication_bytes() const noexcept;
    void seal_roofs(std::span<const std::string_view> live_placements);
};

struct effective_roof_input {
    std::span<const prefab_reference> roofs;
    std::span<const prefab_roof_link> links;
    std::span<const prefab_roof_group> groups;
    effective_authored_instances instances;
    std::span<const prefab_binding_transfer> transfers;
    std::span<const std::string_view> live_placements;
    std::span<const effective_child> children;
    std::span<const standalone_transform> transforms;
};

using effective_roof_result = std::variant<effective_roof_intent, refusal>;

[[nodiscard]] std::uint64_t roof_draft_bytes(const effective_roof_input& input) noexcept;

/// Copies the selected roof intent in product order and raises thresholds through each current frame.
[[nodiscard]] effective_roof_result build_effective_roof_intent(const effective_roof_input& input) noexcept;
/// Visits the world ids of placements whose building, binding or transfer has retired.
template <class Visit>
void visit_gone_placements(effective_authored_instances instances, std::span<const prefab_binding_transfer> transfers,
                           Visit visit) {
    for (const auto& instance : instances)
        for (const auto& binding : instance.bindings.entries)
            if (binding.child.kind == "Placement" && (instance.removed || binding.removed))
                visit(binding.world_id);
    for (const auto& transfer : transfers)
        if (transfer.retired && transfer.binding.child.kind == "Placement")
            visit(transfer.binding.world_id);
}
void select_roof_inventory(std::vector<prefab_reference>& rows, effective_authored_instances instances,
                           std::span<const prefab_binding_transfer> transfers,
                           std::span<const std::string_view> live_placements);
/// The objects of a scene that are roofs of its map, and what a building of the scene names in vain.
void select_scene_roofs(std::vector<prefab_reference>& rows, const scene_roofs& roofs,
                        std::span<const std::string_view> live_placements);

using effective_annotation_validation = std::variant<std::monostate, refusal, findings_refusal>;

/// Validates the copied intent against live placements and the effective context's room records.
[[nodiscard]] effective_annotation_validation validate_effective_annotations(
    roof_intent_view intent, std::span<const effective_annotation_light> lights, std::span<const prefab_marker> markers,
    std::span<const std::string_view> live_placements, std::span<const effective_patch_input> patches) noexcept;

} // namespace khaoz::worlddata::map
