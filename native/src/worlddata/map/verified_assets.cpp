#include "verified_assets.hpp"

#include "prefab_asset_admission.hpp"
#include "prefab_asset_rules.hpp"
#include "prefab_materialization.hpp"
#include "refusal_error.hpp"

#include <stdexcept>

namespace khaoz::worlddata::map {
namespace {

template <typename Index> auto find(const Index& index, std::string_view id) noexcept {
    const auto at = index.find(id);
    return at == index.end() || !at->second ? nullptr : &at->second->data();
}

payload_source source_of(const verified_asset_resource& resource) noexcept {
    const auto bytes = resource.bytes();
    // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast): A char view can alias the owned byte snapshot.
    return {std::string_view(reinterpret_cast<const char*>(bytes.data()), bytes.size()),
            resource.declaration().reference.id};
}

template <typename Index, typename Read>
void admit_leaf(Index& index, const asset_graph& graph, std::string_view id, Read read) {
    const auto [at, added] = index.try_emplace(id);
    if (!added)
        return;
    const auto* resource = graph.find_resource(id);
    if (!resource)
        reject(refusal(refusal_reason::reference_missing).resource_id(id).subject_kind("resource"));
    auto payload = read(source_of(*resource));
    if (const auto* error = std::get_if<refusal>(&payload))
        reject(*error);
    if (auto* file = std::get_if<typename Index::mapped_type>(&payload))
        at->second = std::move(*file);
}

verified_assets_result refused(prefab_child_refusal error, std::optional<std::string_view> resource = {}) {
    auto attach = [&](refusal& first) {
        if (resource && !first.has(refusal_field::resource_id) && first.reason != refusal_reason::out_of_memory)
            first.resource_id(*resource);
    };
    if (auto* first = std::get_if<refusal>(&error)) {
        attach(*first);
        return std::move(*first);
    }
    auto findings = std::get<findings_refusal>(std::move(error));
    attach(findings.first);
    return findings;
}

} // namespace

const prefab_asset* verified_assets::find_prefab(std::string_view id) const noexcept { return find(prefabs_, id); }

const support_payload* verified_assets::find_support(std::string_view id) const noexcept { return find(supports_, id); }

const prefab_light* verified_assets::find_light(std::string_view id) const noexcept { return find(lights_, id); }

bool verified_assets::owns(const prefab_asset& asset) const noexcept {
    return find_prefab(asset.id) == &asset || find_prefab(asset.versioned_id) == &asset;
}

const refusal* verified_assets::materialization_failure(const prefab_asset& asset) const noexcept {
    const auto at = materialization_failures_.find(&asset);
    return at == materialization_failures_.end() ? nullptr : &at->second;
}

refusal typed_attachment_refusal(const asset_graph& graph, std::string_view id, asset_resource_kind kind) noexcept {
    if (!graph.find_resource(id))
        return refusal(refusal_reason::asset_payload_not_captured)
            .resource_id(id)
            .expected_resource_kind(static_cast<std::uint8_t>(kind));
    const bool support = kind == asset_resource_kind::surface;
    return refusal(refusal_reason::asset_typed_payload_opaque)
        .resource_id(id)
        .expected_schema(support ? support_schema : light_schema)
        .subject_kind(support ? "support" : "light");
}

verified_assets_result verify_assets(std::shared_ptr<const asset_graph> graph) noexcept {
    using reason = refusal_reason;
    try {
        if (!graph)
            return refusal(reason::schema_value_required).subject_kind("asset graph");
        auto output = std::shared_ptr<verified_assets>(new verified_assets(std::move(graph)));
        const auto& registered = output->graph();
        for (const auto* asset : registered.assets()) {
            for (const auto& id : asset->support_resource_ids)
                admit_leaf(output->supports_, registered, id, [](payload_source source) {
                    return read_support_payload(source, payload_claim::detect, {}, payload_form::omit);
                });
            for (const auto& id : asset->light_resource_ids)
                admit_leaf(output->lights_, registered, id, [](payload_source source) {
                    return read_light_payload(source, payload_claim::detect, {}, payload_form::omit);
                });
        }
        for (std::size_t i = 0; i < registered.resource_count(); ++i) {
            const auto& resource = registered.resource_at(i);
            const auto& declaration = resource.declaration();
            if (declaration.kind != asset_resource_kind::prefab)
                continue;
            auto payload = read_prefab_asset_for_validation(source_of(resource));
            if (auto* error = std::get_if<refusal>(&payload))
                return std::move(*error);
            auto file = std::get<std::unique_ptr<const payload_file<prefab_asset>>>(std::move(payload));
            const auto& asset = file->data();
            if (auto error = validate_prefab_asset(asset))
                return refused(std::move(*error), declaration.reference.id);
            if (auto error = prefab_admission::validate_bound_asset(asset, *output))
                return refused(std::move(*error));
            if (auto error = validate_leaf_resources(asset.children, *output, declaration.dependencies))
                return std::move(*error);
            if (auto error = prefab_admission::validate_materialization_pins(asset, *output)) {
                if (error->reason == reason::out_of_memory)
                    return std::move(*error);
                output->materialization_failures_.try_emplace(&asset, std::move(*error));
            }
            output->prefabs_.try_emplace(declaration.reference.id, std::move(file));
        }
        return std::shared_ptr<const verified_assets>(std::move(output));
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

} // namespace khaoz::worlddata::map
