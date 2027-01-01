#include "effective_attachments.hpp"

#include "patch_storage.hpp"
#include "prefab_digest.hpp"
#include "prefab_document_values.hpp"
#include "prefab_reference_edit.hpp"
#include "space_effective_view.hpp"

#include <map>
#include <tuple>

namespace khaoz::worlddata::map {

namespace {

using reason = refusal_reason;
constexpr prefab_transform identity_pose{{0, 0, 0}, 0, 1};

struct patch_before {
    bool operator()(patch_key_view a, patch_key_view b) const noexcept { return key_compare(a, b) < 0; }
};

using descriptor_patches = std::map<patch_key_view, const surface_patch*, patch_before>;

refusal attachment_failure(const prefab_attachment_transfer& attachment, const prefab_attachment_child& child,
                           std::optional<std::string_view> actual = {}) {
    refusal error(actual ? reason::digest_mismatch : reason::reference_missing);
    error.placement_id(attachment.placement_id)
        .resource_id(attachment.resource_id)
        .attachment_kind(prefab_document::attachment_kind(attachment.kind))
        .entity_id(child.world_id)
        .world_id(child.world_id)
        .child_key_kind(child.local_child.kind)
        .child_key(child.local_child.key)
        .child_kind(child.local_child.kind)
        .expected_hash(child.source_digest);
    if (child.anchor)
        error.patch(*child.anchor);
    if (actual)
        error.actual_hash(*actual).digest_kind("captured descriptor");
    return error;
}

} // namespace

std::string take_prefab_digest(std::variant<std::string, refusal> result) {
    if (const auto* error = std::get_if<refusal>(&result))
        reject(*error);
    return std::get<std::string>(std::move(result));
}

std::string captured_descriptor_digest(prefab_child descriptor, const effective_transform& pose) {
    prefab_remap_storage memory;
    descriptor.references = remapped_prefab_slots(descriptor, memory, true);
    const auto body = take_prefab_digest(prefab_child_digest(descriptor));
    return take_prefab_digest(effective_world_frame_digest(body, pose));
}

std::string captured_record_digest(const topology_record& record, patch_key_view anchor,
                                   const effective_transform& pose) {
    prefab_child child{{"Record", record.id},
                       prefab_record_child{retain_remapped_record(record), anchor},
                       identity_pose,
                       {},
                       "Record"};
    return captured_descriptor_digest(std::move(child), pose);
}

prefab_surface effective_prefab_surface(const root_surface& row, bool copy_tags) {
    if (!row.id || !row.frame)
        reject(refusal(reason::prefab_state_unreadable));
    constexpr std::array<std::string_view, 3> roles{"SupportFloor", "Ceiling", "PaintOverride"};
    constexpr std::array<std::string_view, 2> policies{"Native", "LegacyTileWorld"};
    if (row.role < 0 || static_cast<std::uint64_t>(row.role) >= roles.size() || row.presence_policy < 0 ||
        static_cast<std::uint64_t>(row.presence_policy) >= policies.size())
        reject(refusal(reason::prefab_state_unreadable));
    const auto& frame = *row.frame;
    prefab_surface surface{*row.id,
                           {{frame.cell_unit.numerator, frame.cell_unit.denominator},
                            {frame.height_unit.numerator, frame.height_unit.denominator},
                            frame.row_direction == 0 ? "PositiveZ" : "NegativeZ",
                            "WorldY0"},
                           roles[static_cast<std::size_t>(row.role)],
                           policies[static_cast<std::size_t>(row.presence_policy)],
                           {},
                           {},
                           {},
                           row.paint_priority};
    if (row.paint_target_surface_id)
        surface.paint_target_surface_id = *row.paint_target_surface_id;
    if (row.indoor_span) {
        const auto& span = *row.indoor_span;
        if (!span.id || !span.parent_space || !span.parent_space->id || !span.parent_space->anchor)
            reject(refusal(reason::prefab_state_unreadable));
        const auto& anchor = *span.parent_space->anchor;
        prefab_indoor_span interior{
            *span.id, {*span.parent_space->id, anchor.view()}, span.lower_offset_units, span.upper_offset_units, {}};
        if (copy_tags) {
            interior.domain_tags.reserve(span.domain_tags.size());
            for (const auto& tag : span.domain_tags)
                interior.domain_tags.push_back(tag ? std::string_view(*tag) : std::string_view{});
        }
        surface.indoor_span = std::move(interior);
    }
    return surface;
}

void check_effective_attachments(const map_root& root, const effective_authored_rows& authored) {
    const auto attachments = authored.attachments.value_or(std::span<const prefab_attachment_transfer>{});
    if (std::ranges::none_of(attachments, [](const auto& row) { return !row.retired && !row.children.empty(); }))
        return;
    std::map<std::pair<std::string_view, std::string_view>, const standalone_transform*> frames;
    for (const auto& pose : authored.transforms.value_or(std::span<const standalone_transform>{}))
        frames.try_emplace({pose.kind, pose.owner_id}, &pose);
    std::map<std::string_view, const root_surface*> surfaces;
    authored.geometry.each_surface([&](const root_surface& surface) {
        if (surface.id)
            surfaces.try_emplace(*surface.id, &surface);
    });
    descriptor_patches patches;
    if (authored.geometry.patches) {
        for (const auto& row : *authored.geometry.patches) {
            if (!row.patch)
                reject(refusal(reason::prefab_state_unreadable));
            patches.try_emplace(row.patch->data().key, row.patch);
        }
    } else {
        for (const auto& patch : root.patches())
            patches.try_emplace(patch.data().key, &patch);
    }
    std::map<patch_key_view, std::map<std::string_view, const topology_record*>, patch_before> record_index;
    std::map<std::string_view, const prefab_light*> lights;
    for (const auto& light : authored.lights.value_or(std::span<const prefab_light>{}))
        lights.try_emplace(light.id, &light);

    for (const auto& attachment : attachments) {
        if (attachment.retired)
            continue;
        for (const auto& child : attachment.children) {
            const prefab_child_key key{child.local_child.kind, child.world_id};
            const auto pin = frames.find(prefab_document::child_pair(key));
            if (pin == frames.end() || pin->second->source_digest != child.source_digest)
                reject(attachment_failure(attachment, child));
            prefab_child descriptor{key, std::string_view{}, identity_pose, {}, key.kind};
            if (key.kind == "Surface") {
                const auto surface = surfaces.find(key.key);
                if (surface == surfaces.end())
                    reject(attachment_failure(attachment, child));
                prefab_surface_child value{effective_prefab_surface(*surface->second), {}};
                const auto first = patches.lower_bound({key.key, INT64_MIN, INT64_MIN});
                for (auto item = first; item != patches.end() && item->first.surface_id == key.key; ++item) {
                    auto view = item->second->data();
                    view.records = {};
                    value.patches.push_back(patch_storage::retain_view(view));
                }
                descriptor.value = std::move(value);
            } else if (key.kind == "Record") {
                const auto selected = child.anchor;
                if (!selected)
                    reject(attachment_failure(attachment, child));
                const auto anchor = *selected;
                const auto patch = patches.find(anchor);
                if (patch == patches.end())
                    reject(attachment_failure(attachment, child));
                const auto [entry, inserted] = record_index.try_emplace(anchor);
                auto& records = entry->second;
                if (inserted)
                    for (const auto& record : patch->second->data().records)
                        records.try_emplace(record.id, &record);
                const auto record = records.find(key.key);
                if (record == records.end())
                    reject(attachment_failure(attachment, child));
                descriptor.value = prefab_record_child{retain_remapped_record(*record->second), anchor};
            } else if (key.kind == "Light") {
                const auto light = lights.find(key.key);
                if (light == lights.end())
                    reject(attachment_failure(attachment, child));
                descriptor.value = *light->second;
            } else {
                reject(refusal(reason::prefab_state_unreadable));
            }
            const auto actual = captured_descriptor_digest(std::move(descriptor), pin->second->pose);
            if (actual != child.source_digest)
                reject(attachment_failure(attachment, child, actual));
        }
    }
}

} // namespace khaoz::worlddata::map
