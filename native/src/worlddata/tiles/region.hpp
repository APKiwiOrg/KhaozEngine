#pragma once

#include "../store/block.hpp"
#include "manifest.hpp"

#include <bit>
#include <cstddef>
#include <cstdint>
#include <optional>
#include <span>
#include <vector>

namespace khaoz::worlddata::tiles {

struct region_coord {
    std::int32_t rx = 0;
    std::int32_t rz = 0;
    bool operator==(const region_coord&) const = default;
};

struct region_plane {
    static constexpr std::uint8_t full = 0x3f;
    std::uint8_t coverage = full;
    std::optional<std::vector<std::int16_t>> heights;
    std::optional<std::vector<std::uint16_t>> underlay, overlay;
    std::optional<std::vector<std::uint8_t>> overlay_shape, overlay_rotation, settings;
};

struct region_object {
    std::int64_t id = 0;
    nullable_manifest_text archetype_id = std::string{};
    std::int32_t x = 0, z = 0, plane = 0, rotation = 0;
    std::optional<manifest_text_rows> tags;
};

struct region_block final : block {
    region_coord coord;
    std::vector<region_plane> planes;
    bool objects_covered = true;
    bool markers_covered = true;
    std::vector<std::optional<region_object>> objects;
    std::vector<std::optional<manifest_marker>> markers;
};

template <typename T> std::vector<T> layer_values(std::span<const std::byte> bytes) {
    static_assert(sizeof(T) == 1 || sizeof(T) == 2);
    if (bytes.size() % sizeof(T) != 0)
        throw invalid_manifest_row{};
    std::vector<T> values(bytes.size() / sizeof(T));
    for (std::size_t i = 0; i < values.size(); ++i) {
        if constexpr (sizeof(T) == 1) {
            values[i] = std::to_integer<T>(bytes[i]);
        } else {
            const auto low = std::to_integer<unsigned>(bytes[2 * i]);
            const auto high = std::to_integer<unsigned>(bytes[2 * i + 1]);
            values[i] = std::bit_cast<T>(static_cast<std::uint16_t>(low | (high << 8U)));
        }
    }
    return values;
}

} // namespace khaoz::worlddata::tiles
