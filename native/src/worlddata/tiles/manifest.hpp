#pragma once

#include "manifest_input.hpp"

#include <cstdint>
#include <optional>
#include <string>
#include <vector>

namespace khaoz::fp {
class FpScope;
}

namespace khaoz::worlddata::tiles {

struct manifest_region {
    std::int32_t rx = 0;
    std::int32_t rz = 0;
    std::optional<std::string> hash = std::string{};
};

using manifest_text_rows = std::vector<std::optional<std::string>>;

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
};

[[nodiscard]] khaoz_status parse_manifest_header(const fp::FpScope& scope, manifest_input input, manifest& result,
                                                 refusal_detail& refusal);

} // namespace khaoz::worlddata::tiles
