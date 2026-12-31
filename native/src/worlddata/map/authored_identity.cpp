#include "authored_identity.hpp"

#include "content_digest.hpp"
#include "map_text.hpp"
#include "map_write.hpp"
#include "normal_form.hpp"
#include "root_surfaces.hpp"
#include "typed_value.hpp"

#include "common/fp_scope.hpp"

#include <new>
#include <stdexcept>
#include <string>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

constexpr std::int32_t payload_version = 1;
constexpr std::int32_t resolver_version = 2;
constexpr std::int32_t authored_bindings = 2;

void optional_text(form_writer& out, std::optional<std::string_view> text) {
    if (text)
        out.text(*text);
    else
        out.null();
}

struct projected_digests {
    std::string_view root;
    std::string_view content;
};

/// The members that follow the content of the map in every form of the identity.
void add_resolver_members(form_writer& out, std::vector<form_writer::member>& members, const std::string_view& closure,
                          const authored_options& options) {
    if (options.resolver_version == 2) {
        members.push_back({"effectiveResourcePolicy", [&out] { out.text("kemap/effective-resources/1"); }});
        members.push_back({"queryPolicyVersion", [&out] { out.integer(2); }});
    }
    members.push_back({"closure", [&out, &closure] { out.text(closure); }});
    members.push_back({"builderId", [&out, &options] { optional_text(out, options.builder_id); }});
    members.push_back({"builderVersion", [&out, &options] { out.integer(options.builder_version); }});
    members.push_back({"optionsHash", [&out, &options] { optional_text(out, options.options_hash); }});
    members.push_back({"resolverVersion", [&out, &options] { out.integer(options.resolver_version); }});
}

std::string project(projected_digests digests, std::span<const authored_patch_fact> patches, std::string_view closure,
                    const authored_options& options) {
    auto ordered = stable_row_order(patches, [](const auto& a, const auto& b) { return key_compare(a.key, b.key); });
    const fp::FpScope scope;
    std::string buffer;
    sha256_stream hash;
    form_writer out(scope, buffer, member_order::written, hash);
    std::vector<form_writer::member> members{
        {"domain", [&] { out.text("kemap/native-authored/2"); }},
        {"rootDigest", [&] { out.text(digests.root); }},
        {"contentDigest", [&] { out.text(digests.content); }},
        {"patches",
         [&] {
             out.array([&] {
                 for (const auto* patch : ordered) {
                     out.array([&] {
                         out.text(patch->key.surface_id);
                         out.integer(patch->key.slot_x);
                         out.integer(patch->key.slot_z);
                         out.text(patch->digest);
                     });
                 }
             });
         }},
    };
    add_resolver_members(out, members, closure, options);
    out.object(std::move(members));
    out.flush();
    return hex_text(hash.digest());
}

struct world_inputs {
    std::string_view world;
    std::string_view closure;
};

std::string project_world(world_inputs digests, const authored_options& options) {
    const fp::FpScope scope;
    std::string buffer;
    sha256_stream hash;
    form_writer out(scope, buffer, member_order::written, hash);
    std::vector<form_writer::member> members{
        {"domain", [&] { out.text("kemap/native-authored/3"); }},
        {"worldDigest", [&] { out.text(digests.world); }},
    };
    add_resolver_members(out, members, digests.closure, options);
    out.object(std::move(members));
    out.flush();
    return hex_text(hash.digest());
}

std::int32_t version_member(const json_value& from, std::string_view name) {
    const auto found = member_named(from, name);
    if (!found)
        return 0;
    return static_cast<std::int32_t>(whole_of(*found).value_or(0));
}

std::optional<refusal> validate_options(const authored_options& options) noexcept {
    const auto field = [&](reason code, std::string_view name) {
        return refusal(code)
            .field_path(name)
            .options_resolver_version(options.resolver_version)
            .expected_resolver_version(resolver_version);
    };
    const auto text_field = [&](std::optional<std::string_view> value, std::string_view name) {
        auto error = field(reason::schema_value_required, name);
        if (value)
            error.actual_text(*value);
        return error;
    };

    if (options.resolver_version != resolver_version)
        return field(reason::resolver_contract_mismatch, "ResolverVersion");
    if (!options.builder_id || blank(*options.builder_id))
        return text_field(options.builder_id, "BuilderId");
    if (options.builder_version <= 0)
        return field(reason::value_outside_range, "BuilderVersion")
            .actual_integer(options.builder_version)
            .minimum_integer(1);
    if (!options.options_hash || blank(*options.options_hash))
        return text_field(options.options_hash, "OptionsHash");
    return std::nullopt;
}

std::optional<refusal> validate(const map_root& root, const authored_options& options) {
    const auto resolver = root.member("resolverIdentity");
    const bool present = resolver && resolver->kind() == json_kind::object;
    const auto payload = present ? version_member(*resolver, "payloadVersion") : 0;
    const auto version = present ? version_member(*resolver, "resolverVersion") : 0;
    const auto recipe = static_cast<std::int32_t>(root.support_recipe().value_or(1));
    const bool resolver_ok = present && payload == payload_version && version == resolver_version;
    if (!resolver_ok || recipe != authored_bindings) {
        auto error = refusal(reason::resolver_contract_mismatch)
                         .field_path(resolver_ok ? "supportRecipe" : "resolverIdentity")
                         .support_recipe(recipe)
                         .expected_support_recipe(authored_bindings)
                         .expected_resolver_version(resolver_version);
        if (present)
            error.payload_version(payload).resolver_version(version);
        return error;
    }
    return validate_options(options);
}

template <typename Result, typename Failure = refusal, typename Work> Result guarded(Work work) noexcept {
    try {
        return work();
    } catch (const refusal_error& error) {
        return Failure(error.detail);
    } catch (const std::bad_alloc&) {
        return Failure(refusal(reason::out_of_memory));
    } catch (const std::length_error&) {
        return Failure(refusal(reason::out_of_memory));
    }
}

} // namespace

map_hash_result project_authored_identity(std::string_view root, std::string_view content,
                                          std::span<const authored_patch_fact> patches, std::string_view closure,
                                          const authored_options& options) noexcept {
    return guarded<map_hash_result>([&] { return project({root, content}, patches, closure, options); });
}

map_hash_result project_world_identity(std::string_view world_digest, std::string_view closure,
                                       const authored_options& options) noexcept {
    return guarded<map_hash_result>([&] { return project_world({world_digest, closure}, options); });
}

std::optional<refusal> validate_authored_identity(const map_root& root, const authored_options& options) noexcept {
    return guarded<std::optional<refusal>>([&] { return validate(root, options); });
}

authored_identity_result hash_map_document_identity(const map_root& root, std::string_view closure,
                                                    const authored_options& options) noexcept {
    return guarded<authored_identity_result>([&]() -> authored_identity_result {
        if (!root.tiles().empty()) {
            refusal error(reason::complete_document_required);
            if (root.id())
                error.document_id(std::string_view(*root.id()));
            return error.operation("ComputeWholeAuthoredIdentity");
        }
        if (auto invalid = validate(root, options))
            return *invalid;
        const auto& digest = root.native_digest();
        const auto* rooted = std::get_if<std::string>(&digest);
        if (rooted == nullptr) {
            if (const auto* missing = std::get_if<no_digest>(&digest))
                return *missing;
            return *std::get_if<digest_refusal>(&digest)->detail;
        }
        const auto content = hash_map_document_content(root);
        const auto* authored = std::get_if<std::string>(&content);
        if (authored == nullptr)
            return *std::get_if<refusal>(&content);

        std::vector<std::string> digests;
        std::vector<authored_patch_fact> patches;
        digests.reserve(root.patches().size());
        patches.reserve(root.patches().size());
        for (std::size_t at = 0; at < root.patches().size(); ++at) {
            const auto& calculated = root.patch_digests()[at];
            const auto* bytes = std::get_if<digest256>(&calculated);
            if (bytes == nullptr)
                return *std::get_if<refusal>(&calculated);
            const auto& hex = digests.emplace_back(hex_text(*bytes));
            patches.push_back({root.patches()[at].data().key, hex});
        }
        return project({*rooted, *authored}, patches, closure, options);
    });
}

pinned_authored_identity_result hash_pinned_map_identity(const map_root& root, std::string_view directory,
                                                         std::span<const authored_patch_fact> patches,
                                                         std::string_view closure,
                                                         const authored_options& options) noexcept {
    return guarded<pinned_authored_identity_result, map_tile_failure>([&]() -> pinned_authored_identity_result {
        if (auto invalid = validate(root, options))
            return map_tile_failure{std::move(*invalid)};
        const auto& digest = root.native_digest();
        const auto* rooted = std::get_if<std::string>(&digest);
        if (rooted == nullptr) {
            if (const auto* missing = std::get_if<no_digest>(&digest))
                return *missing;
            return map_tile_failure{*std::get_if<digest_refusal>(&digest)->detail};
        }
        auto content = hash_pinned_map_content(root, directory);
        const auto* authored = std::get_if<std::string>(&content);
        if (authored == nullptr)
            return std::move(*std::get_if<map_tile_failure>(&content));
        return project({*rooted, *authored}, patches, closure, options);
    });
}

} // namespace khaoz::worlddata::map
