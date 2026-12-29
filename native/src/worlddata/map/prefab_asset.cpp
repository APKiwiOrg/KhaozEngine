#include "prefab_asset.hpp"
#include "prefab_reuse.hpp"

#include "payload_reading.hpp"
#include "prefab_child_codec.hpp"
#include "root_surfaces.hpp"

#include "common/fp_scope.hpp"

#include <array>
#include <set>

namespace khaoz::worlddata::map::prefab_wire {

constexpr auto asset_child_order = [](const auto& row) { return std::array{row.key.kind, row.key.key}; };
constexpr auto materialization_order = [](const auto& row) {
    return std::array{row.placement.id, row.kind, row.resource_id};
};
constexpr auto materialized_child_order = [](const auto& row) { return std::array{row.child.kind, row.child.id}; };

std::string_view materialization_kind(const json_value& value, std::string_view path) {
    constexpr std::array<std::string_view, 2> kinds{"Support", "Light"};
    return exact_enum(value, kinds, "MapPrefabAttachmentKind", path);
}

template <> struct dto<prefab_local_materialized_child> {
    static constexpr auto fields = std::tuple{
        dto_field{"child", &prefab_local_materialized_child::child},
        dto_field{"ownerLocalPose", &prefab_local_materialized_child::owner_local_pose},
        dto_field{"sourceDigest", &prefab_local_materialized_child::source_digest},
    };
};

template <> struct dto<prefab_local_materialization> {
    static constexpr auto fields = std::tuple{
        dto_field{"placement", &prefab_local_materialization::placement},
        dto_field{"resourceId", &prefab_local_materialization::resource_id},
        dto_field{"resourceSha256", &prefab_local_materialization::resource_sha256},
        dto_field{"kind", &prefab_local_materialization::kind, true, omit_member::never, &materialization_kind},
        dto_field{"placementFrame", &prefab_local_materialization::placement_frame},
        dto_field{"children", &prefab_local_materialization::children, true, omit_member::never, nullptr,
                  &write_dto_sorted<prefab_local_materialized_child, materialized_child_order>},
    };
};

template <> struct dto<prefab_asset> {
    static constexpr auto fields = std::tuple{
        dto_field{"payloadVersion", &prefab_asset::payload_version},
        dto_field{"id", &prefab_asset::id},
        dto_field{"children", &prefab_asset::children, true, omit_member::never, nullptr,
                  &write_dto_sorted<prefab_child, asset_child_order>},
        dto_field{"roofs", &prefab_asset::roofs, false, omit_member::empty, nullptr,
                  &write_dto_sorted<prefab_reference, reference_order>},
        dto_field{"materializedAttachments", &prefab_asset::materialized_attachments, false, omit_member::empty,
                  nullptr, &write_dto_sorted<prefab_local_materialization, materialization_order>},
    };
};

} // namespace khaoz::worlddata::map::prefab_wire

namespace khaoz::worlddata::map {
namespace {

std::string asset_address(std::string_view logical_id, const digest256& digest) {
    constexpr std::string_view digits = "0123456789ABCDEF";
    std::string address("prefab/");
    for (const auto ch : logical_id) {
        if ((ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9') || ch == '-' ||
            ch == '_') {
            address.push_back(ch);
        } else {
            const auto value = static_cast<unsigned char>(ch);
            address.push_back('%');
            address.push_back(digits[value >> 4U]);
            address.push_back(digits[value & 0x0fU]);
        }
    }
    address.push_back('/');
    address.append(hex_text(digest));
    return address;
}

void require_asset_header(const prefab_asset& asset) {
    using reason = refusal_reason;
    if (asset.payload_version != 1)
        reject(refusal(reason::schema_payload_version_unsupported)
                   .field_path("$.payloadVersion")
                   .actual_version(asset.payload_version)
                   .supported_versions(1)
                   .asset_id(asset.id));
    if (blank(asset.id))
        reject(refusal(reason::schema_value_required).field_path("$.id").entity_id(asset.id));
    std::set<std::pair<std::string_view, std::string_view>> keys;
    for (std::size_t i = 0; i < asset.children.size(); ++i) {
        const auto& key = asset.children[i].key;
        if (!keys.emplace(key.kind, key.key).second) {
            auto error = refusal(reason::identity_duplicate)
                             .subject_kind("prefab child")
                             .child_key_kind(key.kind)
                             .child_kind(key.kind)
                             .index(static_cast<std::int32_t>(i));
            if (key.key.data() != nullptr)
                error.child_key(key.key).entity_id(key.key);
            reject(error);
        }
    }
}

payload_result<prefab_asset> decode_prefab(payload_source source, const prefab_wire::limits& limits,
                                           bool retain_form) noexcept {
    return payload_reading::read<prefab_asset>(
        source, limits.payload_bytes, payload_budget::prefab,
        [&](prefab_wire::texts& strings, prefab_asset& asset, std::string& canonical) {
            const payload_reading input(source.bytes);
            prefab_wire::preflight_payload(input.root, limits);
            prefab_wire::require_dto<prefab_asset>(input.root, "$");
            const fp::FpScope scope;
            prefab_wire::dto_reading reading{scope, strings};
            asset = prefab_wire::read_dto<prefab_asset>(reading, input.root, "$");
            asset.versioned_id = asset_address(asset.id, sha256(std::as_bytes(std::span(source.bytes))));
            if (source.resource_id != asset.id && (asset.id.empty() || source.resource_id != asset.versioned_id))
                reject(refusal(refusal_reason::prefab_payload_id_mismatch).entity_id(asset.id).field_path("$.id"));
            if (retain_form) {
                require_asset_header(asset);
                write_payload_file(scope, canonical, source.bytes.size(), payload_budget::prefab,
                                   [&](form_writer& out) { prefab_wire::write_dto(out, asset); });
            }
        });
}

} // namespace

payload_result<prefab_asset> read_prefab_asset(payload_source source, const prefab_wire::limits& limits) noexcept {
    return decode_prefab(source, limits, true);
}

payload_result<prefab_asset> read_prefab_asset_for_validation(payload_source source) noexcept {
    return decode_prefab(source, {}, false);
}

namespace {

bool fits_cached_form(const prefab_asset& asset, const prefab_reuse& reuse, const prefab_wire::limits& limits) try {
    if (limits.payload_bytes < 0)
        return false;
    const fp::FpScope scope;
    const prefab_asset shell{asset.payload_version,          asset.id,          {}, asset.roofs,
                             asset.materialized_attachments, asset.versioned_id};
    std::string text;
    form_writer writer(scope, text, member_order::written);
    prefab_wire::write_dto(writer, shell);
    writer.flush();
    if (!writer.finite())
        return false;
    auto usage = prefab_wire::measure_collections(json_value::document(text));
    usage.add_children(static_cast<std::int64_t>(asset.children.size()));
    std::size_t bytes = text.size() + (asset.children.empty() ? 0U : asset.children.size() - 1U);
    const auto limit = static_cast<std::uint64_t>(limits.payload_bytes);
    for (const auto& child : asset.children) {
        const auto* fact = reuse.find(child.key);
        std::optional<prefab_child_fact> measured;
        if (fact == nullptr) {
            if (reuse.work)
                ++reuse.work->forms_written;
            measured.emplace(capture_prefab_child_fact(child));
            fact = &*measured;
        }
        const auto& value = *fact;
        if (bytes > limit || value.bytes > limit - bytes)
            return false;
        bytes += value.bytes;
        usage.add(value.collections);
    }
    return bytes <= limit && usage.fits(limits);
} catch (const refusal_error&) {
    // The complete validation preserves the first refusal and its indexed path when a bound is exceeded.
    return false;
}

} // namespace

void require_prefab_asset_form(const prefab_asset& asset, const prefab_reuse* reuse,
                               const prefab_wire::limits& limits) {
    if (reuse && fits_cached_form(asset, *reuse, limits))
        return;
    const fp::FpScope scope;
    std::size_t measured = 0;
    std::string text;
    form_writer counter(scope, text, measured);
    prefab_wire::write_dto(counter, asset);
    counter.flush();
    require_payload_file_size(measured, payload_budget::prefab, limits.payload_bytes);
    text.reserve(measured);
    form_writer writer(scope, text, member_order::written);
    prefab_wire::write_dto(writer, asset);
    require_payload_file_size(text.size(), payload_budget::prefab, limits.payload_bytes);
    const payload_reading input(text);
    prefab_wire::preflight_collections(input.root, limits);
}

} // namespace khaoz::worlddata::map
