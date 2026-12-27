#pragma once

#include "../store/block.hpp"
#include "layer.hpp"
#include "manifest.hpp"
#include "read_types.hpp"

#include <bit>
#include <cstddef>
#include <cstdint>
#include <optional>
#include <span>
#include <vector>

namespace khaoz::worlddata::tiles {

struct region_plane {
    static constexpr std::uint8_t full = 0x3f;
    std::uint8_t coverage = full;
    std::optional<layer<std::int16_t>> heights;
    std::optional<layer<std::uint16_t>> underlay, overlay;
    std::optional<layer<std::uint8_t>> overlay_shape, overlay_rotation, settings;
};

struct region_object {
    std::int64_t id = 0;
    nullable_manifest_text archetype_id = std::string{};
    std::int32_t x = 0, z = 0, plane = 0, rotation = 0;
    std::optional<manifest_text_rows> tags;

    bool operator==(const region_object&) const = default;
};

struct region_block final : block {
    region_coord coord;
    std::vector<region_plane> planes;
    bool objects_covered = true;
    bool markers_covered = true;
    std::vector<std::optional<region_object>> objects;
    std::vector<std::optional<manifest_marker>> markers;
};

template <layer_element T> layer<T> decode_layer(std::span<const std::byte> bytes) {
    if (bytes.size() % sizeof(T) != 0)
        throw invalid_manifest_row{};
    native_block made(block_kind_of<T>, block_count(bytes.size() / sizeof(T)));
    const auto values = layer_values<T>(made);
    for (std::size_t i = 0; i < values.size(); ++i) {
        if constexpr (sizeof(T) == 1) {
            values[i] = std::to_integer<T>(bytes[i]);
        } else {
            const auto low = std::to_integer<unsigned>(bytes[2 * i]);
            const auto high = std::to_integer<unsigned>(bytes[2 * i + 1]);
            values[i] = std::bit_cast<T>(static_cast<std::uint16_t>(low | (high << 8U)));
        }
    }
    return layer<T>(made);
}

} // namespace khaoz::worlddata::tiles
