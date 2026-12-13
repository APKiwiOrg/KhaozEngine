#pragma once

#include "khaoz/khaoz_tiles.h"

#include <cstdint>
#include <optional>
#include <string>
#include <string_view>

namespace khaoz::worlddata::json {
class node;
}

namespace khaoz::worlddata::tiles {

enum class manifest_input_tag : std::uint8_t { original = 0, migrated_original = 1, trusted_live = 2 };

struct manifest_input {
    manifest_input_tag tag;
    std::string_view utf8;
    std::string_view source_name;
};

struct refusal_detail {
    enum class untyped_failure : std::uint8_t { none, duplicate_root_key };

    std::optional<khaoz_tiles_refusal_reason> reason;
    std::optional<std::string> source_name;
    std::optional<std::string> field;
    std::optional<std::int32_t> format_version;
    std::optional<std::int32_t> supported_format_version;
    std::optional<std::int32_t> plane_count;
    std::optional<float> tile_size;
    untyped_failure untyped = untyped_failure::none;

    void set(manifest_input input, khaoz_tiles_refusal_reason code,
             std::optional<std::string_view> path = std::nullopt);
};

[[nodiscard]] std::string folded_member_name(std::string_view key);
[[nodiscard]] bool is_manifest_file_input(manifest_input_tag tag) noexcept;
[[nodiscard]] bool admit_manifest_root(manifest_input input, json::node root, refusal_detail& refusal);

} // namespace khaoz::worlddata::tiles
