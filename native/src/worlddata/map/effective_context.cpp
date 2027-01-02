#include "effective_context.hpp"

#include "effective_attachments.hpp"
#include "effective_patches.hpp"
#include "prefab_document_values.hpp"
#include "water_block.hpp"

#include "common/fp_scope.hpp"

#include <tuple>

namespace khaoz::worlddata::map {

namespace {

using reason = refusal_reason;
using key_pair = std::pair<std::string_view, std::string_view>;
constexpr std::array<std::string_view, 10> kind_order{"Placement", "Surface", "Record", "Storey",   "WaterMedium",
                                                      "WaterBody", "Light",   "Marker", "RoofLink", "RoofGroup"};

space_pose surface_pose(const effective_transform& pose) noexcept {
    return {pose.x, pose.y, pose.z, pose.yaw_radians, pose.scale};
}

ground_surface ground(const prefab_surface& value) {
    const auto row = value.frame.row_direction == "NegativeZ" ? row_direction::negative_z : row_direction::positive_z;
    const auto role = value.role == "SupportFloor" ? surface_role::support_floor
                      : value.role == "Ceiling"    ? surface_role::ceiling
                                                   : surface_role::paint_override;
    const auto policy =
        value.presence_policy == "Native" ? presence_policy::native : presence_policy::legacy_tile_world;
    return {value.id,
            {{value.frame.cell_unit, value.frame.height_unit, row}, 0},
            static_cast<std::uint8_t>(role),
            static_cast<std::uint8_t>(policy),
            value.paint_priority};
}

root_surface digest_row(const prefab_surface& value) {
    const auto converted = ground(value);
    const auto& frame = converted.frame.lattice;
    root_surface result{};
    result.id = value.id;
    result.frame = {{frame.cell_unit_metres.numerator, frame.cell_unit_metres.denominator},
                    {frame.height_unit_metres.numerator, frame.height_unit_metres.denominator},
                    static_cast<std::int64_t>(frame.rows),
                    converted.frame.datum};
    result.role = converted.role;
    result.presence_policy = converted.policy;
    result.paint_priority = converted.paint_priority;
    if (value.paint_target_surface_id)
        result.paint_target_surface_id = *value.paint_target_surface_id;
    if (value.indoor_span) {
        const auto& span = *value.indoor_span;
        root_indoor_span indoor{};
        indoor.id = span.id;
        indoor.parent_space = {std::string(span.parent_space.id),
                               surface_page_key{std::string(span.parent_space.anchor.surface_id),
                                                span.parent_space.anchor.slot_x, span.parent_space.anchor.slot_z}};
        indoor.lower_offset_units = span.lower_offset_units;
        indoor.upper_offset_units = span.upper_offset_units;
        indoor.domain_tags.reserve(span.domain_tags.size());
        for (const auto& tag : span.domain_tags)
            indoor.domain_tags.emplace_back(std::string(tag));
        result.indoor_span = std::move(indoor);
    }
    return result;
}

void append_hash_text(sha256_stream& hash, std::string_view text) { hash.append(std::as_bytes(std::span(text))); }

std::string context_digest(const fp::FpScope& scope, sha256_stream hash,
                           std::span<const standalone_transform> transforms,
                           std::span<const effective_patch_input> patches) {
    std::string buffer;
    form_writer out(scope, buffer, member_order::written, hash);
    const auto order = stable_row_order(transforms, [](const auto& a, const auto& b) {
        const auto kind = ordinal_compare(a.kind, b.kind);
        return kind == 0 ? ordinal_compare(a.owner_id, b.owner_id) : kind;
    });
    append_hash_text(hash, R"(,"transforms":)");
    out.array([&] {
        for (const auto* row : order)
            out.object({{"key", [&] { out.text(std::string(row->kind).append(":").append(row->owner_id)); }},
                        {"value", [&] { prefab_wire::write_effective_transform(out, row->pose); }}});
    });
    out.flush();
    append_hash_text(hash, R"(,"patches":)");
    out.array([&] {
        for (const auto& row : patches)
            out.object({{"key", [&] { prefab_wire::converter<patch_key_view>::write(out, row.patch->data().key); }},
                        {"digest", [&] { out.text(row.digest); }}});
    });
    out.flush();
    append_hash_text(hash, "}");
    return hex_text(hash.digest());
}

} // namespace

struct sealed_effective_context::backing {
    std::shared_ptr<const effective_geometry_payloads> payloads;
    effective_patch_payload patches;
    std::vector<std::string> surface_hashes;
    std::vector<space_storey> storeys;
    std::vector<const water_body*> water;
    std::vector<std::vector<std::string_view>> domain_tags;
    std::span<const effective_authored_patch> authored_patches;
    sha256_stream digest_prefix;
    bool of_scene = false;
};

effective_source_input sealed_effective_context::source() const noexcept {
    return {surfaces_, geometry_->patches.rows, record_poses_, digest_, geometry_->storeys, geometry_->of_scene};
}

std::span<const water_body* const> sealed_effective_context::water_sources() const noexcept { return geometry_->water; }

std::span<const effective_authored_patch> sealed_effective_context::authored_patches() const noexcept {
    return geometry_->authored_patches;
}

std::uint64_t sealed_effective_context::geometry_bytes() const noexcept {
    return retained_geometry_bytes(*geometry_->payloads) + geometry_->patches.row_bytes() +
           sizeof(std::vector<std::string_view>) * geometry_->domain_tags.capacity();
}

struct effective_context_draft {
    const fp::FpScope& scope;
    sealed_effective_context& output;
    sealed_effective_context::backing& kept;
    effective_patch_storage patches;
    std::map<key_pair, effective_transform> poses;
    std::set<std::string_view> surface_ids;

    void surface(const prefab_surface& row, std::string_view digest) {
        effective_surface result{ground(row), {}, {}, row.paint_target_surface_id, digest};
        if (const auto pose = poses.find({"Surface", row.id}); pose != poses.end())
            result.pose = surface_pose(pose->second);
        if (row.indoor_span) {
            const auto& span = *row.indoor_span;
            result.indoor =
                space_indoor_span{span.id, span.parent_space, span.lower_offset_units, span.upper_offset_units, {}};
            if (!span.domain_tags.empty())
                result.indoor->domain_tags = kept.domain_tags.emplace_back(span.domain_tags);
        }
        output.surfaces_.push_back(result);
    }

    void build(const effective_enumeration& enumeration) {
        for (const auto& pose : enumeration.transforms)
            poses.try_emplace({pose.kind, pose.owner_id}, pose.pose);
        const auto children = stable_row_order(std::span(enumeration.children), [](const auto& a, const auto& b) {
            const auto first = std::ranges::find(kind_order, a.key.kind);
            const auto second = std::ranges::find(kind_order, b.key.kind);
            return first == second ? ordinal_compare(a.key.key, b.key.key) : first < second ? -1 : 1;
        });
        const auto& root = *enumeration.root;
        const auto& authored = enumeration.authored;
        const auto storeys = effective_rows_or_empty(authored.storeys);
        const auto generated_storeys = static_cast<std::size_t>(
            std::ranges::count(enumeration.children, "Storey", [](const auto& row) { return row.key.kind; }));
        kept.storeys.reserve(storeys.size() + generated_storeys);
        for (const auto& row : storeys)
            kept.storeys.push_back({row.id, row.instance_id, row.payload_version});
        for (const auto* child : children) {
            if (child->payload == nullptr)
                reject(refusal(reason::prefab_state_unreadable));
            if (const auto* value = std::get_if<prefab_surface_child>(&child->payload->value)) {
                if (!surface_ids.insert(value->surface.id).second) {
                    auto error = refusal(reason::identity_duplicate).surface_id(value->surface.id);
                    reject(prefab_document::child_entity(error, child->key));
                }
                patches.add_surface(*value);
            }
        }
        for (const auto* child : children)
            if (child->key.kind == "Record")
                patches.add_record(*child);
        patches.seal_generated();
        kept.of_scene = authored.geometry.selected_surfaces.has_value();
        const auto native_surfaces = authored.geometry.selected_surfaces
                                         ? authored.geometry.selected_surfaces->size()
                                         : authored.geometry.surfaces.value_or(std::span<const root_surface>{}).size();
        kept.surface_hashes.reserve(surface_ids.size());
        output.surfaces_.reserve(surface_ids.size() + native_surfaces);
        for (const auto* child : children) {
            const auto& payload = child->payload->value;
            if (const auto* value = std::get_if<prefab_surface_child>(&payload)) {
                const auto id = value->surface.id;
                auto digest =
                    surface_digest(digest_row(value->surface), patch_list_text(patches.surface(id), scope), scope);
                if (!digest)
                    reject(refusal(reason::prefab_state_unreadable).surface_id(id));
                surface(value->surface, kept.surface_hashes.emplace_back(std::move(*digest)));
            } else if (std::holds_alternative<std::string_view>(payload)) {
                kept.storeys.push_back({child->key.key, child->instance, 1});
            } else if (const auto* water = std::get_if<prefab_water_child>(&payload)) {
                const auto& body = static_cast<const water_block&>(*water->water);
                for (const auto& row : body.bodies())
                    kept.water.push_back(&row);
            }
        }
        authored.geometry.each_surface([&](const root_surface& row) {
            const auto value = effective_prefab_surface(row, false);
            if (!surface_ids.insert(value.id).second)
                reject(refusal(reason::prefab_state_unreadable).surface_id(value.id));
            surface(value, row.semantic_sha256 ? std::string_view(*row.semantic_sha256) : std::string_view{});
            if (auto& indoor = output.surfaces_.back().indoor; indoor && row.indoor_span)
                indoor->domain_tags = space_domain_tags(std::span(row.indoor_span->domain_tags));
        });
        if (authored.geometry.patches) {
            kept.authored_patches = *authored.geometry.patches;
            patches.add_authored(*authored.geometry.patches);
        } else
            patches.add_authored(root);
        kept.patches = std::move(patches).finish();
        for (const auto& [key, pose] : poses)
            if (key.first == "Record")
                output.record_poses_.push_back({key.second, surface_pose(pose)});
        std::ranges::sort(output.record_poses_, ordinal_less{}, &effective_record_pose::id);
        kept.digest_prefix = enumeration.digest_prefix;
        output.digest_ = context_digest(scope, kept.digest_prefix, enumeration.transforms, kept.patches.rows);
    }
};

effective_context_result build_effective_context(std::shared_ptr<const effective_enumeration> enumeration) noexcept {
    try {
        if (!enumeration || enumeration->metadata_only)
            return refusal(reason::prefab_state_unreadable);
        const fp::FpScope scope;
        auto output = std::make_shared<effective_context>();
        auto sealed = std::make_shared<sealed_effective_context>();
        auto geometry = std::make_shared<sealed_effective_context::backing>();
        output->enumeration_ = std::move(enumeration);
        geometry->payloads = output->enumeration_->payloads;
        effective_context_draft draft{scope, *sealed, *geometry, {}, {}, {}};
        draft.build(*output->enumeration_);
        sealed->geometry_ = std::move(geometry);
        output->sealed_ = std::move(sealed);
        return std::shared_ptr<const effective_context>(std::move(output));
    } catch (refusal_error& error) {
        return std::move(error.detail);
    } catch (const std::bad_alloc&) {
        return refusal(reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(reason::out_of_memory);
    } catch (const std::bad_variant_access&) {
        return refusal(reason::prefab_state_unreadable);
    }
}

effective_context_result rebuild_effective_context(const std::shared_ptr<const effective_context>& initial,
                                                   std::span<const standalone_transform> transforms) noexcept {
    try {
        if (!initial)
            return refusal(reason::prefab_state_unreadable);
        const fp::FpScope scope;
        auto output = std::make_shared<effective_context>();
        auto sealed = std::make_shared<sealed_effective_context>();
        const auto& before = *initial->sealed_;
        sealed->geometry_ = before.geometry_;
        output->enumeration_ = initial->enumeration_;
        std::map<std::string_view, space_pose> surface_poses;
        for (const auto& row : transforms) {
            if (row.kind == "Surface")
                surface_poses.emplace(row.owner_id, surface_pose(row.pose));
            if (row.kind == "Record")
                sealed->record_poses_.push_back({row.owner_id, surface_pose(row.pose)});
        }
        std::ranges::sort(sealed->record_poses_, ordinal_less{}, &effective_record_pose::id);
        sealed->surfaces_ = before.surfaces_;
        for (auto& row : sealed->surfaces_) {
            const auto pose = surface_poses.find(row.ground.id);
            row.pose = pose == surface_poses.end() ? std::nullopt : std::optional(pose->second);
        }
        sealed->digest_ = context_digest(scope, sealed->geometry_->digest_prefix, transforms, sealed->source().patches);
        output->sealed_ = std::move(sealed);
        return std::shared_ptr<const effective_context>(std::move(output));
    } catch (refusal_error& error) {
        return std::move(error.detail);
    } catch (const std::bad_alloc&) {
        return refusal(reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(reason::out_of_memory);
    }
}

} // namespace khaoz::worlddata::map
