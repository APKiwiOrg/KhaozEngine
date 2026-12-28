#pragma once

#include "refusal.hpp"

#include <cstdint>
#include <optional>
#include <string>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

enum class asset_resource_kind : std::uint8_t {
    manifest,
    mesh,
    material,
    collider,
    selection,
    surface,
    light,
    lod,
    prefab
};

struct asset_reference {
    std::string id;
    std::string path;
    std::string sha256;
    std::int32_t payload_version = 1;
};

/// Borrowed only for the duration of admission. Null and empty text have distinct refusal identifiers.
struct asset_reference_input {
    std::optional<std::string_view> id;
    std::optional<std::string_view> path;
    std::optional<std::string_view> sha256;
    std::int32_t payload_version = 1;
};

struct asset_resource {
    asset_reference reference;
    asset_resource_kind kind = asset_resource_kind::manifest;
    std::vector<std::string> dependencies;
};

[[nodiscard]] std::string_view asset_kind_name(asset_resource_kind kind) noexcept;
[[nodiscard]] std::optional<asset_resource_kind> parse_asset_kind(std::string_view name) noexcept;
[[nodiscard]] std::optional<refusal> check_asset_reference(const std::optional<asset_reference_input>& reference,
                                                           std::string_view field_path) noexcept;

} // namespace khaoz::worlddata::map
