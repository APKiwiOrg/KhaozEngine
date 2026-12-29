#include "prefab_document_rules.hpp"

#include "annotation_rules.hpp"
#include "prefab_bindings.hpp"
#include "prefab_document_values.hpp"
#include "prefab_instance_rules.hpp"
#include "prefab_overrides.hpp"
#include "prefab_set.hpp"
#include "prism_storeys.hpp"
#include "root_digest.hpp"
#include "typed_value.hpp"

#include "common/fp_scope.hpp"

#include <stdexcept>

namespace khaoz::worlddata::map {
namespace {

using namespace prefab_document;

void check_resolver(const map_root& document) {
    const auto identity = document.member("resolverIdentity");
    const bool present = identity && identity->kind() == json_kind::object;
    const auto version_at = [](const json_value& value, std::string_view field) {
        const auto member = member_named(value, field);
        return member ? static_cast<std::int32_t>(whole_of(*member).value_or(0)) : 0;
    };
    const auto payload = present ? version_at(*identity, "payloadVersion") : 0;
    const auto resolver = present ? version_at(*identity, "resolverVersion") : 0;
    const auto recipe = static_cast<std::int32_t>(document.support_recipe().value_or(1));
    if (present && payload == 1 && resolver == 2 && recipe == 2)
        return;
    const bool bad_version = present && payload != 1;
    const auto cause = !present      ? reason::schema_value_required
                       : bad_version ? reason::schema_payload_version_unsupported
                                     : reason::resolver_contract_mismatch;
    auto error = refusal(cause)
                     .support_recipe(recipe)
                     .expected_support_recipe(2)
                     .expected_resolver_version(2)
                     .subject_kind("prefab")
                     .field_path(bad_version     ? "resolverIdentity.payloadVersion"
                                 : resolver != 2 ? "resolverIdentity"
                                                 : "supportRecipe");
    if (present)
        error.payload_version(payload).resolver_version(resolver);
    if (bad_version)
        error.actual_version(payload).supported_versions(1);
    reject(error);
}

void check_collection(std::size_t size, std::int64_t maximum, std::string_view field, const map_root& document) {
    if (size > static_cast<std::size_t>(maximum)) {
        auto error = refusal(reason::work_capacity_exceeded)
                         .field_path(std::string_view(std::string("$.prefabs.") + std::string(field)))
                         .operation("MapPrefabCapacity")
                         .budget(field)
                         .actual_count(static_cast<std::int64_t>(size))
                         .limit(maximum);
        if (document.id())
            error.document_id(std::string_view(*document.id()));
        reject(error);
    }
}

void check_set(const map_root& document, const prefab_set_block& block, instance_rules* closure) {
    const auto& set = block.data();
    const auto version = set.payload_version != 1 ? set.payload_version : set.expansion_version;
    if (version != 1)
        reject(refusal(reason::schema_payload_version_unsupported)
                   .field_path(set.payload_version != 1 ? "$.prefabs.payloadVersion" : "$.prefabs.expansionVersion")
                   .actual_version(version)
                   .supported_versions(1));
    constexpr prefab_wire::limits limits;
    check_collection(set.instances.size(), limits.instances, "instances", document);
    check_collection(set.transfers.size(), limits.transfers, "transfers", document);
    check_collection(set.attachments.size(), limits.transfers, "attachments", document);
    unique_id(set.instances, "prefab instance");
    const transfer_index transfers(set.transfers);
    for (const auto& instance : set.instances) {
        require_text(instance.resource_id);
        require_digest(instance.resource_sha256);
        require_pose(instance.transform);
        check_bindings(instance.bindings);
        check_overrides(instance.overrides);
        if (instance.unpacked && !instance.removed)
            reject(refusal(reason::authored_ownership_mismatch)
                       .instance_id(instance.id)
                       .field_path("$.removed")
                       .subject_kind("unpacked source"));
        if (instance.removed)
            transfers.check_removed(instance);
        else if (closure != nullptr)
            closure->check(instance);
    }
    for (const auto& transfer : set.transfers)
        check_transfer(transfer);
    check_attachments(set.attachments);
    block.check_copy_size(prefab_wire::max_prefab_payload_bytes);
}

void check_intent(const building_intent_records& intent, const prefab_set_records* set) {
    if (intent.payload_version != 1)
        reject(refusal(reason::schema_payload_version_unsupported)
                   .field_path("$.buildingIntent.payloadVersion")
                   .actual_version(intent.payload_version)
                   .supported_versions(1));
    unique_id(intent.lights, "light");
    for (const auto& light : intent.lights)
        if (const auto error = validate_light(light))
            reject(*error);
    unique_id(intent.markers, "marker");
    for (const auto& marker : intent.markers)
        if (auto error = validate_marker(marker))
            throw collected_refusal(std::move(*error));
    unique_id(intent.roof_links, "roof link");
    for (const auto& roof : intent.roof_links)
        if (const auto error = validate_roof_link(roof))
            reject(*error);
    unique_id(intent.roof_groups, "roof group");
    for (const auto& group : intent.roof_groups)
        if (const auto error = validate_roof_group(group))
            reject(*error);
    unique(
        intent.roofs, "roof inventory", [](const auto& row) { return std::tie(row.scope, row.kind, row.id); },
        [](refusal& error, const auto& row) {
            error.reference_scope(row.scope == "World" ? 1 : 0).child_kind(row.kind).entity_id(row.id);
        });
    for (const auto& roof : intent.roofs)
        if (const auto error = validate_roof_reference(roof))
            reject(*error);
    unique_id(intent.storeys, "storey");
    std::set<std::string_view> instances;
    if (set != nullptr)
        for (const auto& instance : set->instances)
            instances.insert(instance.id);
    for (const auto& storey : intent.storeys) {
        if (storey.payload_version != 1)
            reject(refusal(reason::schema_payload_version_unsupported)
                       .field_path("$.payloadVersion")
                       .actual_version(storey.payload_version)
                       .supported_versions(1)
                       .entity_id(storey.id));
        require_text(storey.name);
        if (storey.instance_id && !instances.contains(*storey.instance_id))
            reject(refusal(reason::reference_missing)
                       .instance_id(*storey.instance_id)
                       .entity_id(storey.id)
                       .subject_kind("storey owner"));
    }
}

void check_poses(std::span<const standalone_transform> poses) {
    unique(
        poses, "standalone resource transform", [](const auto& row) { return std::pair(row.kind, row.owner_id); },
        [](refusal& error, const auto& row) {
            error.child_kind(row.kind).entity_id(row.owner_id).world_id(row.owner_id);
        });
    for (const auto& row : poses) {
        if (!prefab_wire::is_prefab_child_kind(row.kind)) {
            auto error = refusal(reason::schema_enum_unsupported).enum_type("MapPrefabChildKind");
            with_enum_number(error, row.kind);
            reject(error);
        }
        require_text(row.owner_id);
        require_pose(row.pose, "$.transform");
        require_digest(row.source_digest);
    }
}

void written_capacity(const fp::FpScope& scope, const root_block& block) {
    std::string scratch;
    std::size_t bytes = 0;
    form_writer writer(scope, scratch, bytes);
    block.write(writer);
    writer.flush();
    prefab_wire::require_payload_bytes(static_cast<std::int64_t>(bytes), prefab_wire::max_prefab_payload_bytes);
}

/// C# names the document when a state fails outside of its own refusals.
refusal unreadable(const map_root& document) noexcept {
    refusal error(reason::prefab_state_unreadable);
    if (document.id())
        error.document_id(std::string_view(*document.id()));
    return error;
}

} // namespace

namespace {
std::optional<prefab_child_refusal> validate_document(const map_root& document, prefab_document_options options,
                                                      prefab_document::prefab_base_cache* cache) noexcept {
    try {
        const fp::FpScope scope;
        const auto* prefabs = document.prefabs();
        const auto* intent = document.building_intent();
        const auto* poses = document.resource_transforms();
        if (prefabs != nullptr || intent != nullptr || poses != nullptr)
            check_resolver(document);
        std::optional<instance_rules> closure;
        if (options.assets != nullptr)
            closure.emplace(*options.assets, options.maximum_placed_implicit_children);
        if (prefabs != nullptr)
            check_set(document, *prefabs, closure ? &*closure : nullptr);
        const auto* set = prefabs == nullptr ? nullptr : &prefabs->data();
        if (intent != nullptr) {
            check_intent(intent->data(), set);
            written_capacity(scope, *intent);
        }
        const auto* building = intent == nullptr ? nullptr : &intent->data();
        if (options.patches)
            check_prism_storeys(*options.patches, building, set);
        else
            check_prism_storeys(document.patches(), building, set);
        if (poses != nullptr) {
            check_poses(poses->rows());
            written_capacity(scope, *poses);
        }
        if (closure && !options.partial)
            closure->check_marker_names(intent == nullptr ? nullptr : &intent->data());
        if (closure && cache != nullptr)
            closure->retain_bases(*cache);
        return std::nullopt;
    } catch (collected_refusal& error) {
        return std::move(error.detail);
    } catch (const refusal_error& error) {
        return error.detail.reason == reason::prefab_state_unreadable ? unreadable(document) : error.detail;
    } catch (const digest_refusal_error& error) {
        return error.detail;
    } catch (const std::bad_alloc&) {
        return refusal(reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(reason::out_of_memory);
    } catch (const std::out_of_range&) {
        return unreadable(document);
    } catch (const std::bad_variant_access&) {
        return unreadable(document);
    }
}

} // namespace

std::optional<prefab_child_refusal> validate_prefab_document(const map_root& document,
                                                             prefab_document_options options) noexcept {
    return validate_document(document, options, nullptr);
}

prefab_base_result prepare_prefab_document(const map_root& document, std::shared_ptr<const verified_assets> assets,
                                           bool partial,
                                           std::optional<std::span<const effective_authored_patch>> patches,
                                           std::int64_t maximum_placed_implicit_children) noexcept {
    try {
        auto cache = std::make_shared<prefab_document::prefab_base_cache>();
        cache->assets = std::move(assets);
        if (auto error = validate_document(
                document, {cache->assets.get(), partial, patches, maximum_placed_implicit_children}, cache.get()))
            return std::move(*error);
        return std::shared_ptr<const prefab_document::prefab_base_cache>(std::move(cache));
    } catch (const std::bad_alloc&) {
        return prefab_child_refusal{refusal(reason::out_of_memory)};
    }
}

} // namespace khaoz::worlddata::map
