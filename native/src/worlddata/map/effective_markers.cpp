#include "effective_markers.hpp"

#include "map_text.hpp"

#include <map>
#include <stdexcept>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

void collect_duplicates(std::span<const effective_marker_candidate> candidates, std::vector<refusal>& findings,
                        std::string_view prefab_marker::* key) {
    std::map<std::string_view, std::vector<std::string_view>, ordinal_less> groups;
    for (const auto& row : candidates)
        groups[row.value->*key].push_back(row.value->id);
    for (auto& [value, markers] : groups) {
        if (markers.size() < 2)
            continue;
        std::ranges::sort(markers, ordinal_less{});
        const auto ids = std::make_shared<const std::vector<std::string>>(markers.begin(), markers.end());
        const auto by_id = key == &prefab_marker::id;
        auto error = refusal(by_id ? reason::identity_duplicate : reason::marker_name_duplicate)
                         .marker_ids(ids)
                         .subject_kind("marker");
        if (by_id)
            error.marker_id(value).entity_id(value);
        else
            error.marker_name(value);
        findings.push_back(std::move(error));
    }
}

} // namespace

effective_marker_capture capture_effective_markers(std::span<const prefab_marker> authored,
                                                   std::span<const standalone_transform> poses,
                                                   std::span<const prefab_binding_transfer> transfers,
                                                   std::span<const effective_child> children) noexcept {
    try {
        std::map<std::string_view, effective_transform> frames;
        for (const auto& pose : poses)
            if (pose.kind == "Marker" && !frames.emplace(pose.owner_id, pose.pose).second)
                return refusal(reason::prefab_state_unreadable);
        std::map<std::string_view, std::string_view> provenance;
        for (const auto& row : transfers)
            if (!row.retired && row.binding.child.kind == "Marker")
                provenance.try_emplace(row.binding.world_id, row.instance_id);
        std::vector<effective_marker_candidate> result;
        result.reserve(authored.size());
        for (const auto& value : authored) {
            const auto frame = frames.find(value.id);
            const auto transfer = provenance.find(value.id);
            result.push_back({&value, frame == frames.end() ? std::nullopt : std::optional(frame->second),
                              transfer == provenance.end() ? std::nullopt : std::optional(transfer->second)});
        }
        std::vector<const effective_child*> local;
        for (const auto& child : children)
            if (child.key.kind == "Marker" && child.instance)
                local.push_back(&child);
        std::ranges::sort(local, [](const auto* a, const auto* b) {
            const auto order = ordinal_compare(a->key.key, b->key.key);
            return order == 0 ? a < b : order < 0;
        });
        result.reserve(result.size() + local.size());
        for (const auto* child : local) {
            const auto* marker = child->payload ? std::get_if<prefab_marker>(&child->payload->value) : nullptr;
            if (!marker)
                return refusal(reason::prefab_state_unreadable);
            result.push_back({marker, child->pose, child->instance});
        }
        return result;
    } catch (const std::bad_alloc&) {
        return refusal(reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(reason::out_of_memory);
    }
}

effective_marker_uniqueness
require_unique_effective_markers(std::span<const effective_marker_candidate> candidates) noexcept {
    try {
        std::vector<refusal> findings;
        collect_duplicates(candidates, findings, &prefab_marker::id);
        collect_duplicates(candidates, findings, &prefab_marker::name);
        if (findings.empty())
            return {};
        auto first = findings.front();
        return findings_refusal{std::move(first), std::move(findings)};
    } catch (const std::bad_alloc&) {
        return refusal(reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(reason::out_of_memory);
    }
}

} // namespace khaoz::worlddata::map
