#include "effective_markers.hpp"

#include "map_text.hpp"

#include <map>
#include <stdexcept>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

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

} // namespace khaoz::worlddata::map
