#include "prefab_materialization.hpp"
#include "prefab_pose.hpp"
#include "prefab_reuse.hpp"

#include "prefab_asset_admission.hpp"
#include "prefab_asset_index.hpp"
#include "prefab_digest.hpp"

#include <algorithm>
#include <cmath>
#include <set>
#include <stdexcept>
#include <tuple>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;
using edge_key = std::tuple<std::string_view, std::string_view, std::string_view>;

std::uint8_t attachment_kind(const prefab_local_materialization& row) noexcept { return row.kind == "Light" ? 1 : 0; }

struct row_context {
    std::string_view asset_id;
    const prefab_local_materialization& row;

    refusal fail(reason code, std::string_view path = {}) const noexcept {
        refusal result(code);
        result.asset_id(asset_id).placement_id(row.placement.id);
        if (!path.empty())
            result.field_path(path);
        return result;
    }

    refusal child_failure(reason code, std::string_view path, const prefab_reference& subject) const noexcept {
        auto error = fail(code, path);
        describe_child(error, {subject.kind, subject.id});
        return error;
    }

    void local(std::string_view kind, const prefab_reference& target, std::string_view path) const {
        const auto translated = target.scope != "Local" ? reason::authored_value_mismatch
                                : target.kind != kind   ? reason::authored_reference_kind_invalid
                                : blank(target.id)      ? reason::schema_value_required
                                                        : reason{};
        if (translated != reason{}) {
            auto error = fail(translated, path);
            error.child_kind(target.kind)
                .expected_child_kind(kind)
                .reference_scope(target.scope == "World" ? 1 : 0)
                .expected_reference_scope(0);
            if (target.id.data())
                error.entity_id(target.id);
            reject(error);
        }
    }

    void pose(const effective_transform& value, const prefab_reference& subject, const std::string& path) const {
        const std::array components{value.x, value.y, value.z, value.yaw_radians, value.scale};
        constexpr std::array<std::string_view, 5> fields{".x", ".y", ".z", ".yawRadians", ".scale"};
        const auto nonfinite = std::ranges::find_if(components, [](double number) { return !std::isfinite(number); });
        if (nonfinite == components.end() && value.scale > 0)
            return;
        const bool range = nonfinite == components.end();
        const auto at = range ? fields.size() - 1 : static_cast<std::size_t>(nonfinite - components.begin());
        auto error =
            fail(range ? reason::value_outside_range : reason::value_nonfinite, std::string(path).append(fields[at]));
        error.entity_id(subject.id).child_kind(subject.kind);
        if (range)
            error.actual_number(value.scale).minimum_number(0);
        reject(error);
    }
};

refusal_pose diagnostic_pose(const effective_transform& value) noexcept {
    return {value.x, value.y, value.z, value.yaw_radians, value.scale};
}

bool lowercase_digest(std::string_view value) noexcept {
    return value.size() == 64 &&
           std::ranges::all_of(value, [](char ch) { return (ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f'); });
}

struct materialization_structure {
    prefab_definition_index definitions;
    std::set<edge_key> edges;
    std::set<prefab_key_index> owned;
    std::map<std::string_view, effective_transform, std::less<>> frames;
    const prefab_reuse* reuse;

    void capture(const row_context& context, const prefab_local_materialized_child& captured, const std::string& path,
                 const std::set<std::string_view>& surfaces) {
        const auto& target = captured.child;
        const auto target_path = path + ".child";
        const bool allowed = context.row.kind == "Support" ? target.kind == "Surface" || target.kind == "Record"
                                                           : target.kind == "Light";
        if (!allowed)
            reject(context.fail(reason::authored_reference_kind_invalid, target_path)
                       .entity_id(target.id)
                       .child_kind(target.kind)
                       .attachment_kind(attachment_kind(context.row)));
        context.local(target.kind, target, target_path);
        const auto key = prefab_key_index{target.kind, target.id};
        const auto at = definitions.find(key);
        if (at == definitions.end())
            reject(context.child_failure(reason::reference_missing, target_path, target));
        if (!owned.insert(key).second)
            reject(context.child_failure(reason::identity_duplicate, target_path, target));
        context.pose(captured.owner_local_pose, target, path + ".ownerLocalPose");
        const auto* fact = reuse ? reuse->find(at->second->key) : nullptr;
        const auto written = fact ? prefab_digest_result(std::string{}) : prefab_child_digest(*at->second);
        const auto* hash = fact ? &fact->digest : std::get_if<std::string>(&written);
        if (!hash) {
            if (const auto* error = std::get_if<refusal>(&written))
                reject(*error);
            reject(refusal(reason::operation_kind_unsupported));
        }
        const auto& actual = *hash;
        if (captured.source_digest != actual)
            reject(context.child_failure(reason::digest_mismatch, path + ".sourceDigest", target)
                       .digest_kind("captured definition")
                       .expected_hash(captured.source_digest)
                       .actual_hash(std::string_view(actual)));
        const auto* record = std::get_if<prefab_record_child>(&at->second->value);
        if (record && !surfaces.contains(record->anchor.surface_id))
            reject(context.child_failure(reason::prefab_materialized_anchor_mismatch, target_path, target)
                       .patch(record->anchor));
    }

    void admit(const row_context& context, const std::string& path) {
        const auto& row = context.row;
        context.local("Placement", row.placement, path + ".placement");
        if (!definitions.contains({"Placement", row.placement.id}))
            reject(context.fail(reason::reference_missing, path + ".placement")
                       .entity_id(row.placement.id)
                       .child_kind("Placement"));
        if (blank(row.resource_id))
            reject(context.fail(reason::schema_value_required, path + ".resourceId").resource_id(row.resource_id));
        if (row.kind != "Light" && row.kind != "Support")
            reject(context.fail(reason::schema_enum_unsupported, path + ".kind")
                       .resource_id(row.resource_id)
                       .enum_type("MapPrefabAttachmentKind"));
        if (!lowercase_digest(row.resource_sha256))
            reject(context.fail(reason::digest_malformed, path + ".resourceSha256")
                       .resource_id(row.resource_id)
                       .actual_hash(row.resource_sha256));
        context.pose(row.placement_frame, row.placement, path + ".placementFrame");
        if (!edges.emplace(row.placement.id, row.kind, row.resource_id).second)
            reject(context.fail(reason::identity_duplicate, path)
                       .resource_id(row.resource_id)
                       .attachment_kind(attachment_kind(row)));
        const auto [frame, added] = frames.try_emplace(row.placement.id, row.placement_frame);
        if (!added && !same_prefab_pose(frame->second, row.placement_frame))
            reject(context.fail(reason::prefab_materialized_frame_mismatch, path + ".placementFrame")
                       .actual_transform(diagnostic_pose(row.placement_frame))
                       .expected_transform(diagnostic_pose(frame->second)));
        frame->second = row.placement_frame;
        std::set<std::string_view> surfaces;
        for (const auto& captured : row.children)
            if (captured.child.kind == "Surface")
                surfaces.insert(captured.child.id);
        for (std::size_t i = 0; i < row.children.size(); ++i)
            capture(context, row.children[i], path + ".children[" + std::to_string(i) + "]", surfaces);
    }
};

using advertised_edges = std::set<std::pair<std::string_view, std::string_view>>;

const advertised_edges& leaf_edges(std::map<const asset_descriptor*, advertised_edges>& cache,
                                   const asset_descriptor& descriptor) {
    auto [at, added] = cache.try_emplace(&descriptor);
    if (added) {
        for (const auto& id : descriptor.support_resource_ids)
            at->second.emplace("Support", id);
        for (const auto& id : descriptor.light_resource_ids)
            at->second.emplace("Light", id);
    }
    return at->second;
}

} // namespace

std::optional<refusal> validate_materialization_structure(const prefab_asset& asset) noexcept {
    return validate_materialization_structure(asset, nullptr);
}

std::optional<refusal> validate_materialization_structure(const prefab_asset& asset,
                                                          const prefab_reuse* reuse) noexcept {
    try {
        if (asset.materialized_attachments.empty())
            return {};
        materialization_structure structure{index_prefab_definitions(asset.children), {}, {}, {}, reuse};
        for (std::size_t i = 0; i < asset.materialized_attachments.size(); ++i) {
            auto path = std::string("$.materializedAttachments[");
            path.append(std::to_string(i)).append("]");
            structure.admit({asset.id, asset.materialized_attachments[i]}, path);
        }
        return {};
    } catch (refusal_error& error) {
        return std::move(error.detail);
    } catch (const std::bad_alloc&) {
        return refusal(reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(reason::out_of_memory);
    } catch (const std::out_of_range&) {
        return refusal(reason::operation_kind_unsupported);
    }
}

std::optional<refusal> prefab_admission::validate_materialization_pins(const prefab_asset& asset,
                                                                       const verified_assets& assets) noexcept {
    try {
        if (asset.materialized_attachments.empty())
            return {};
        const auto definitions = index_prefab_definitions(asset.children);
        std::map<const asset_descriptor*, advertised_edges> edges;
        for (const auto& row : asset.materialized_attachments) {
            const auto owner = definitions.find({"Placement", row.placement.id});
            if (owner == definitions.end())
                return refusal(reason::reference_missing).placement_id(row.placement.id);
            const auto& placement = std::get<prefab_placement>(owner->second->value);
            const auto id = placement.asset_id.value_or(std::string_view{});
            const auto* leaf = assets.graph().find_asset(id);
            if (!leaf)
                return refusal(reason::reference_missing).asset_id(id).subject_kind("asset");
            const row_context context{asset.id, row};
            if (!leaf_edges(edges, *leaf).contains({row.kind, row.resource_id}))
                return context.fail(reason::authored_ownership_mismatch)
                    .resource_id(row.resource_id)
                    .attachment_kind(attachment_kind(row));
            const auto* resource = assets.graph().find_resource(row.resource_id);
            if (!resource)
                return refusal(reason::reference_missing).resource_id(row.resource_id).subject_kind("resource");
            const auto& actual = resource->declaration().reference.sha256;
            if (row.resource_sha256 != actual)
                return context.fail(reason::digest_mismatch)
                    .resource_id(row.resource_id)
                    .attachment_kind(attachment_kind(row))
                    .digest_kind("resource bytes")
                    .expected_hash(row.resource_sha256)
                    .actual_hash(std::string_view(actual));
        }
        return {};
    } catch (refusal_error& error) {
        return std::move(error.detail);
    } catch (const std::bad_alloc&) {
        return refusal(reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(reason::out_of_memory);
    } catch (const std::bad_variant_access&) {
        return refusal(reason::operation_kind_unsupported);
    }
}

std::optional<refusal> validate_prefab_materializations(const prefab_asset& asset,
                                                        const verified_assets& assets) noexcept {
    return validate_prefab_materializations(asset, assets, nullptr);
}

std::optional<refusal> validate_prefab_materializations(const prefab_asset& asset, const verified_assets& assets,
                                                        const prefab_reuse* reuse) noexcept {
    if (assets.owns(asset)) {
        if (const auto* error = assets.materialization_failure(asset))
            return *error;
        return {};
    }
    if (auto error = validate_materialization_structure(asset, reuse))
        return error;
    return prefab_admission::validate_materialization_pins(asset, assets);
}

} // namespace khaoz::worlddata::map
