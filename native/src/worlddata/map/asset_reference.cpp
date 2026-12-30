#include "asset_reference.hpp"

#include "map_json.hpp"
#include "map_text.hpp"

#include <algorithm>
#include <array>
#include <new>
#include <stdexcept>

namespace khaoz::worlddata::map {
namespace {

constexpr std::array<std::string_view, 9> asset_kind_names{
    "Manifest", "Mesh", "Material", "Collider", "Selection", "Surface", "Light", "Lod", "Prefab",
};

refusal field_failure(refusal_reason reason, std::optional<std::string_view> id, std::string_view path,
                      std::string_view field) {
    auto detail = refusal(reason).field_path(std::string_view(member_path(path, field)));
    if (id)
        detail.resource_id(*id);
    return detail;
}

} // namespace

std::string_view asset_kind_name(asset_resource_kind kind) noexcept {
    const auto index = static_cast<std::size_t>(kind);
    return index < asset_kind_names.size() ? asset_kind_names[index] : std::string_view{};
}

std::optional<asset_resource_kind> parse_asset_kind(std::string_view name) noexcept {
    const auto found = std::ranges::find(asset_kind_names, name);
    if (found == asset_kind_names.end())
        return std::nullopt;
    return static_cast<asset_resource_kind>(found - asset_kind_names.begin());
}

std::optional<refusal> check_asset_reference(const std::optional<asset_reference_input>& reference,
                                             std::string_view field_path) noexcept {
    using enum refusal_reason;
    try {
        if (!reference)
            return refusal(schema_value_required).field_path(field_path);
        const auto& [id, path, hash, version] = *reference;
        if (!id || blank(*id))
            return field_failure(schema_value_required, id, field_path, "id");
        if (!path || blank(*path))
            return field_failure(schema_value_required, id, field_path, "path");
        if (version != 1)
            return field_failure(schema_payload_version_unsupported, id, field_path, "payloadVersion")
                .actual_version(version)
                .supported_versions(1);
        if (!hash || hash->size() != 64 || !std::ranges::all_of(*hash, [](char digit) {
                return (digit >= '0' && digit <= '9') || (digit >= 'a' && digit <= 'f');
            }))
            return field_failure(digest_malformed, id, field_path, "sha256");
        return std::nullopt;
    } catch (const std::bad_alloc&) {
        return refusal(out_of_memory);
    } catch (const std::length_error&) {
        return refusal(out_of_memory);
    }
}

} // namespace khaoz::worlddata::map
