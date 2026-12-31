#include "effective_roofs.hpp"

#include "annotation_rules.hpp"
#include "effective_annotation_geometry.hpp"
#include "map_write.hpp"
#include "prefab_document_values.hpp"

#include "common/fp_scope.hpp"

#include <limits>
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

void order_roofs(std::vector<prefab_reference>& rows) {
    const auto id_order = [](const auto& left, const auto& right) {
        const auto id = ordinal_compare(left.id, right.id);
        return id == 0 ? compare_reference(left, right) < 0 : id < 0;
    };
    std::ranges::sort(rows, [&](const auto& left, const auto& right) {
        const auto kind = ordinal_compare(left.kind, right.kind);
        return kind == 0 ? id_order(left, right) : kind < 0;
    });
    const auto duplicates =
        std::ranges::unique(rows, {}, [](const auto& roof) { return std::pair(roof.kind, roof.id); });
    rows.erase(duplicates.begin(), duplicates.end());
    std::ranges::sort(rows, id_order);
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

std::set<std::string_view> gone_placements(effective_authored_instances instances,
                                           std::span<const prefab_binding_transfer> transfers) {
    ids gone;
    for (const auto& instance : instances)
        for (const auto& binding : instance.bindings.entries)
            if (binding.child.kind == "Placement" && (instance.removed || binding.removed))
                gone.insert(binding.world_id);
    for (const auto& transfer : transfers)
        if (transfer.retired && transfer.binding.child.kind == "Placement")
            gone.insert(transfer.binding.world_id);
    return gone;
}

void select_roof_inventory(std::vector<prefab_reference>& rows, effective_authored_instances instances,
                           std::span<const prefab_binding_transfer> transfers,
                           std::span<const std::string_view> live_placements) {
    if (rows.empty())
        return;
    const auto gone = gone_placements(instances, transfers);
    const ids live(live_placements.begin(), live_placements.end());
    std::erase_if(rows, [&](const auto& roof) {
        return roof.scope == "World" && gone.contains(roof.id) && !live.contains(roof.id);
    });
    order_roofs(rows);
}

void select_scene_roofs(std::vector<prefab_reference>& rows, const scene_roofs& roofs,
                        std::span<const std::string_view> live_placements) {
    // A row in the wrong scope sorts first and stays, so it is still refused.
    std::erase_if(rows, [&](const auto& roof) { return roof.scope == "World" && !roofs.is_missing(roof.id); });
    for (const auto id : live_placements)
        if (roofs.is_roof(id))
            rows.push_back({"World", "Placement", id});
    order_roofs(rows);
}

std::uint64_t effective_roof_intent::reference_count() const noexcept {
    std::uint64_t count = 0;
    for (const auto& group : groups)
        count += group.rooms.size();
    for (const auto& link : links)
        count += link.rooms.size() + link.groups.size();
    return count;
}

std::uint64_t effective_roof_intent::publication_bytes() const noexcept {
    return 16U * (roof_ids.size() + roofs.size() + reference_ids.size() + reference_count()) +
           104U * (compact_links.size() + links.size()) + 40U * (compact_groups.size() + groups.size());
}

std::uint64_t roof_draft_bytes(const effective_roof_input& input) noexcept {
    const auto link_bytes = [](const prefab_roof_link& row) {
        return 144U + 48U * (row.rooms.size() + row.groups.size());
    };
    const auto group_bytes = [](const prefab_roof_group& row) { return 64U + 48U * row.rooms.size(); };
    std::uint64_t bytes = 0;
    for (const auto& link : input.links)
        bytes += link_bytes(link);
    for (const auto& group : input.groups)
        bytes += group_bytes(group);
    for (const auto& child : input.children)
        if (child.payload) {
            if (const auto* link = std::get_if<prefab_roof_link>(&child.payload->value))
                bytes += link_bytes(*link);
            else if (const auto* group = std::get_if<prefab_roof_group>(&child.payload->value))
                bytes += group_bytes(*group);
        }
    return bytes;
}

void effective_roof_intent::seal_roofs(std::span<const std::string_view> live_placements) {
    roof_ids.reserve(roofs.size());
    for (const auto& roof : roofs) {
        const auto position = std::ranges::lower_bound(live_placements, roof.id, ordinal_less{});
        if (position == live_placements.end() || *position != roof.id)
            reject(refusal(reason::prefab_state_unreadable).placement_id(roof.id));
        roof_ids.push_back(*position);
    }
    std::vector<prefab_reference>().swap(roofs);
    const auto count = reference_count();
    if (count > std::numeric_limits<std::uint32_t>::max())
        reject(refusal(reason::out_of_memory));
    reference_ids.reserve(static_cast<std::size_t>(count));
    compact_groups.reserve(groups.size());
    compact_links.reserve(links.size());
    const auto retain = [&](std::span<const prefab_reference> rows) {
        const auto first = static_cast<std::uint32_t>(reference_ids.size());
        for (const auto& row : rows)
            reference_ids.push_back(row.id);
        return roof_id_range{first, static_cast<std::uint32_t>(rows.size())};
    };
    for (const auto& group : groups)
        compact_groups.push_back({group.id, retain(group.rooms)});
    for (const auto& link : links)
        compact_links.push_back({link.id, link.roof.id, retain(link.rooms), retain(link.groups), link.above_y});
    std::vector<prefab_roof_group>().swap(groups);
    std::vector<prefab_roof_link>().swap(links);
}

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
        output.roofs.assign(input.roofs.begin(), input.roofs.end());
        select_roof_inventory(output.roofs, input.instances, input.transfers, input.live_placements);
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
