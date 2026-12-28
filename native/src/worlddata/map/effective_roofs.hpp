#pragma once

#include "effective_annotations.hpp"
#include "effective_authored.hpp"
#include "effective_source_input.hpp"
#include "refusal_findings.hpp"
#include "roof_intent.hpp"

namespace khaoz::worlddata::map {

struct effective_roof_intent {
    std::vector<prefab_reference> roofs;
    std::vector<prefab_roof_link> links;
    std::vector<prefab_roof_group> groups;
    std::vector<prefab_storey> storeys;

    [[nodiscard]] roof_intent_view view() const noexcept { return {roofs, groups, links}; }
};

struct effective_roof_input {
    std::span<const prefab_reference> roofs;
    std::span<const prefab_roof_link> links;
    std::span<const prefab_roof_group> groups;
    std::span<const prefab_storey> storeys;
    effective_authored_instances instances;
    std::span<const prefab_binding_transfer> transfers;
    std::span<const std::string_view> live_placements;
    std::span<const effective_child> children;
    std::span<const standalone_transform> transforms;
};

using effective_roof_result = std::variant<effective_roof_intent, refusal>;

/// Copies the selected roof intent in product order and raises thresholds through each current frame.
[[nodiscard]] effective_roof_result build_effective_roof_intent(const effective_roof_input& input) noexcept;

using effective_annotation_validation = std::variant<std::monostate, refusal, findings_refusal>;

/// Validates the copied intent against live placements and the effective context's room records.
[[nodiscard]] effective_annotation_validation validate_effective_annotations(
    roof_intent_view intent, std::span<const effective_annotation_light> lights, std::span<const prefab_marker> markers,
    std::span<const std::string_view> live_placements, std::span<const effective_patch_input> patches) noexcept;

} // namespace khaoz::worlddata::map
