#include "effective_roofs.hpp"

#include "annotation_rules.hpp"
#include "effective_annotation_geometry.hpp"
#include "map_write.hpp"
#include "prefab_document_values.hpp"

#include "common/fp_scope.hpp"

#include <set>
#include <stdexcept>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;
using ids = std::set<std::string_view>;

int compare_reference(const prefab_reference& a, const prefab_reference& b) noexcept {
    if (const auto order = ordinal_compare(a.scope, b.scope); order != 0)
        return order;
    if (const auto order = ordinal_compare(a.kind, b.kind); order != 0)
        return order;
    return ordinal_compare(a.id, b.id);
}

void sort_references(std::vector<prefab_reference>& rows) {
    std::ranges::sort(rows, [](const auto& a, const auto& b) { return compare_reference(a, b) < 0; });
}

ids inactive_placements(const effective_roof_input& input) {
    ids inactive;
    for (const auto& instance : input.instances)
        for (const auto& binding : instance.bindings.entries)
            if (binding.child.kind == "Placement" && (instance.removed || binding.removed))
                inactive.insert(binding.world_id);
    for (const auto& transfer : input.transfers)
        if (transfer.retired && transfer.binding.child.kind == "Placement")
            inactive.insert(transfer.binding.world_id);
    return inactive;
}

std::vector<prefab_reference> inventory(const effective_roof_input& input) {
    const auto inactive = inactive_placements(input);
    const ids live(input.live_placements.begin(), input.live_placements.end());
    std::vector<prefab_reference> rows;
    for (const auto& roof : input.roofs)
        if (roof.scope != "World" || !inactive.contains(roof.id) || live.contains(roof.id))
            rows.push_back(roof);
    sort_references(rows);
    std::set<std::pair<std::string_view, std::string_view>> seen;
    std::erase_if(rows, [&](const auto& roof) { return !seen.emplace(roof.kind, roof.id).second; });
    const auto order = stable_row_order(std::span<const prefab_reference>(rows),
                                        [](const auto& a, const auto& b) { return ordinal_compare(a.id, b.id); });
    std::vector<prefab_reference> output;
    output.reserve(order.size());
    for (const auto* row : order)
        output.push_back(*row);
    return output;
}

template <typename T>
auto ordered_roof_rows(std::span<const T> authored, std::span<const effective_child> children, std::string_view kind) {
    std::vector<std::pair<const T*, std::size_t>> rows;
    rows.reserve(authored.size());
    for (const auto& item : authored)
        rows.emplace_back(&item, rows.size());
    for (const auto& child : children)
        if (child.key.kind == kind) {
            const auto* value = child.payload ? std::get_if<T>(&child.payload->value) : nullptr;
            if (!value)
                reject(refusal(reason::prefab_state_unreadable));
            rows.emplace_back(value, rows.size());
        }
    std::ranges::sort(rows, [](const auto& a, const auto& b) {
        const auto order = ordinal_compare(a.first->id, b.first->id);
        return order == 0 ? a.second < b.second : order < 0;
    });
    return rows;
}

void require_reference(const prefab_reference& row, std::string_view kind, const ids& targets,
                       std::string_view subject) {
    if (row.scope == "World" && row.kind == kind && targets.contains(row.id))
        return;
    const auto cause = row.scope != "World" ? reason::authored_value_mismatch
                       : row.kind != kind   ? reason::authored_reference_kind_invalid
                                            : reason::reference_missing;
    reject(refusal(cause)
               .entity_id(row.id)
               .reference_scope(row.scope == "World" ? 1 : 0)
               .expected_reference_scope(1)
               .child_kind(row.kind)
               .expected_child_kind(kind)
               .subject_kind(subject));
}

ids room_ids(std::span<const effective_patch_input> patches) {
    ids rooms;
    for (const auto& patch : patches)
        for (const auto& record : patch.patch->data().records)
            if (const auto* space = std::get_if<space_record>(&record.value); space && space->kind == space_kind::room)
                rooms.insert(record.id);
    return rooms;
}

} // namespace

effective_roof_result build_effective_roof_intent(const effective_roof_input& input) noexcept {
    try {
        const fp::FpScope scope;
        const effective_annotation_frames frames(input.transforms);
        effective_roof_intent output;
        const auto links = ordered_roof_rows(input.links, input.children, "RoofLink");
        output.links.reserve(links.size());
        for (const auto& row : links) {
            auto& link = output.links.emplace_back(*row.first);
            sort_references(link.rooms);
            sort_references(link.groups);
            if (const auto* frame = frames.find("RoofLink", link.id))
                link.above_y =
                    annotation_geometry(resource_pose(*frame).height(scope, exact_annotation_value(link.above_y)))
                        .to_single();
        }
        const auto groups = ordered_roof_rows(input.groups, input.children, "RoofGroup");
        output.groups.reserve(groups.size());
        for (const auto& row : groups)
            sort_references(output.groups.emplace_back(*row.first).rooms);
        const auto storeys =
            stable_row_order(input.storeys, [](const auto& a, const auto& b) { return ordinal_compare(a.id, b.id); });
        output.storeys.reserve(storeys.size());
        for (const auto* row : storeys)
            output.storeys.push_back(*row);
        output.roofs = inventory(input);
        return output;
    } catch (refusal_error& error) {
        return std::move(error.detail);
    } catch (const std::bad_alloc&) {
        return refusal(reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(reason::out_of_memory);
    }
}

effective_annotation_validation validate_effective_annotations(
    roof_intent_view intent, std::span<const effective_annotation_light> lights, std::span<const prefab_marker> markers,
    std::span<const std::string_view> live_placements, std::span<const effective_patch_input> patches) noexcept {
    try {
        if (intent.roofs.empty() && intent.links.empty() && intent.groups.empty() && lights.empty() && markers.empty())
            return {};
        prefab_document::unique(
            lights, "effective light", [](const auto& row) { return row.value.id; },
            [](refusal& error, const auto& row) { error.entity_id(row.value.id); });
        prefab_document::unique_id(markers, "effective marker");
        prefab_document::unique(
            markers, "effective marker name", [](const auto& row) { return row.name; },
            [](refusal& error, const auto& row) { error.entity_id(row.name); });
        prefab_document::unique_id(intent.links, "effective roof link");
        prefab_document::unique_id(intent.groups, "effective roof group");
        const ids placements(live_placements.begin(), live_placements.end());
        const auto rooms = room_ids(patches);
        ids roofs;
        ids groups;
        for (const auto& roof : intent.roofs) {
            require_reference(roof, "Placement", placements, "roof placement");
            roofs.insert(roof.id);
        }
        for (const auto& group : intent.groups) {
            groups.insert(group.id);
            for (const auto& room : group.rooms)
                require_reference(room, "Record", rooms, "roof room");
        }
        for (const auto& link : intent.links) {
            require_reference(link.roof, "Placement", roofs, "inventoried roof");
            for (const auto& room : link.rooms)
                require_reference(room, "Record", rooms, "roof room");
            for (const auto& group : link.groups)
                require_reference(group, "RoofGroup", groups, "roof group");
        }
        for (const auto& light : lights) {
            if (auto error = validate_light(light.value))
                return std::move(*error);
            if (light.value.owner)
                require_reference(*light.value.owner, "Placement", placements, "light owner");
        }
        for (const auto& marker : markers)
            if (auto error = validate_marker(marker))
                return std::move(*error);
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
