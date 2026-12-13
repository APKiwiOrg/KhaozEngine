#pragma once

#include "manifest_clearance.hpp"
#include "manifest_foliage.hpp"
#include "manifest_input.hpp"

#include <cstdint>
#include <map>
#include <optional>
#include <stdexcept>
#include <string>
#include <unordered_map>
#include <utility>
#include <vector>

namespace khaoz::fp {
class FpScope;
}

namespace khaoz::worlddata::tiles {

struct invalid_manifest_row final : std::invalid_argument {
    invalid_manifest_row() : std::invalid_argument("Invalid manifest row") {}
};

template <typename T> const T& required_row(const std::optional<T>& value) {
    if (!value)
        throw invalid_manifest_row{};
    return *value;
}

struct manifest_region {
    std::int32_t rx = 0;
    std::int32_t rz = 0;
    std::optional<std::string> hash = std::string{};
};

using manifest_entry = manifest_region;

enum class block_action : std::uint8_t { keep, clear, replace };

struct manifest_marker {
    std::optional<std::string> name = std::string{};
    std::int32_t x = 0;
    std::int32_t z = 0;
    std::int32_t plane = 0;
    std::optional<manifest_text_rows> tags;
};

struct manifest {
    std::string source_name;
    std::optional<std::string> schema;
    std::int32_t format_version = 0;
    std::optional<std::string> id = std::string{};
    std::optional<std::string> display_name = std::string{};
    float tile_size = 1.0F;
    std::int32_t plane_count = 4;
    float plane_height = 3.0F;
    std::int64_t next_object_id = 1;
    std::optional<manifest_text_rows> catalog_paths = manifest_text_rows{};
    std::optional<std::vector<std::optional<manifest_region>>> regions = std::vector<std::optional<manifest_region>>{};
    std::optional<std::vector<std::optional<manifest_marker>>> markers = std::vector<std::optional<manifest_marker>>{};
    std::optional<foliage_rows> foliage_layers;
    std::optional<manifest_clearance> clearance;
    block_action foliage_action = block_action::clear;
    block_action clearance_action = block_action::clear;
    std::map<std::pair<std::int32_t, std::int32_t>, std::size_t> known;
    std::unordered_map<std::string, std::size_t> marker_index;

    [[nodiscard]] const manifest_entry* find_region(std::int32_t rx, std::int32_t rz) const;
    [[nodiscard]] std::optional<manifest_marker> find_marker(const std::string& name) const;
};

[[nodiscard]] bool manifest_blank(std::string_view text);
[[nodiscard]] bool index_manifest(manifest& value, manifest_input input, refusal_detail& refusal);
[[nodiscard]] khaoz_status parse_manifest(const fp::FpScope& scope, manifest_input input, manifest& result,
                                          refusal_detail& refusal);

[[nodiscard]] khaoz_status parse_manifest_header(const fp::FpScope& scope, manifest_input input, manifest& result,
                                                 refusal_detail& refusal);

} // namespace khaoz::worlddata::tiles
