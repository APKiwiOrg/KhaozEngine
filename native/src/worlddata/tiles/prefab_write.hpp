#pragma once

#include "file_write.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <optional>
#include <span>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::tiles {

struct prefab_plane {
    /// By the bits of a coverage, where the heights are those of the corners. They belong to the rows.
    std::array<std::optional<std::span<const std::byte>>, layer_names.size()> layers;
};

struct prefab_object {
    nullable_manifest_text archetype_id;
    std::int32_t x = 0, z = 0, plane = 0, rotation = 0, size_x = 1, size_z = 1;
    std::optional<manifest_text_rows> tags;
};

/// A prefab as somebody hands it over. No version holds one, and any list or entry can be null.
struct prefab {
    nullable_manifest_text name;
    std::int32_t width = 0, height = 0, plane_count = 0;
    std::optional<std::vector<std::optional<prefab_plane>>> planes;
    std::optional<std::vector<std::optional<prefab_object>>> objects;
    std::optional<std::vector<std::optional<manifest_marker>>> markers;
};

/// False when the rows are malformed. The layers stay in the given bytes.
[[nodiscard]] bool decode_prefab_rows(std::string_view bytes, prefab& value);

/// The bytes of a prefab file. It throws write_refused.
[[nodiscard]] std::string write_prefab_file(const prefab& value, refusal_detail& error);

} // namespace khaoz::worlddata::tiles
