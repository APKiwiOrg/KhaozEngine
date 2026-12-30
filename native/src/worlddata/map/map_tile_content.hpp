#pragma once

#include "map_text.hpp"
#include "refusal.hpp"

#include <compare>
#include <cstddef>
#include <cstdint>
#include <optional>
#include <string>
#include <string_view>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

struct map_tile_coord {
    std::int32_t x = 0;
    std::int32_t z = 0;

    bool operator==(const map_tile_coord&) const = default;

    auto operator<=>(const map_tile_coord& other) const noexcept {
        if (auto by_z = z <=> other.z; by_z != 0)
            return by_z;
        return x <=> other.x;
    }
};

struct map_tile_text {
    std::size_t start = 0;
    std::size_t size = 0;

    static constexpr map_tile_text null() noexcept { return {std::string_view::npos, 0}; }
    [[nodiscard]] bool has_value() const noexcept { return start != std::string_view::npos; }
};

using map_tile_tags = std::optional<std::vector<map_tile_text>>;

struct map_tile_entity {
    map_tile_text id;
    float x = 0;
    float z = 0;
    map_tile_tags tags{std::in_place};
};

struct map_tile_binding {
    std::int64_t kind = 0;
    map_tile_text surface_id = map_tile_text::null();
    map_tile_text space_id = map_tile_text::null();
    std::optional<float> reference_y;
    std::optional<float> search_below;
    std::optional<float> search_above;
};

struct map_tile_placement : map_tile_entity {
    map_tile_text kind;
    std::optional<float> y;
    float yaw = 0;
    float scale = 1;
    std::optional<map_tile_binding> support_binding;
    std::optional<std::int64_t> numeric_id;
    map_tile_text asset_id = map_tile_text::null();
    map_tile_text display_name = map_tile_text::null();
};

struct map_tile_spawn : map_tile_entity {
    map_tile_text archetype_id;
    bool enabled = true;
};

struct map_tile_player_spawn : map_tile_entity {
    float yaw = 0;
    bool enabled = true;
};

inline constexpr std::int32_t sculpt_tile_side = 32;
inline constexpr std::size_t sculpt_tile_cells = std::size_t{sculpt_tile_side} * sculpt_tile_side;

struct map_tile_sculpt {
    map_tile_coord coord;
    std::size_t delta_start = 0;
    std::size_t delta_wire_bytes = 0;
};

template <typename T> using map_tile_rows = std::optional<std::vector<std::optional<T>>>;

struct map_tile_lists {
    map_tile_rows<map_tile_placement> placements{std::in_place};
    map_tile_rows<map_tile_spawn> spawns{std::in_place};
    map_tile_rows<map_tile_player_spawn> player_spawns{std::in_place};
    std::vector<map_tile_sculpt> sculpt;
    std::vector<float> deltas;
    std::string text;

    [[nodiscard]] std::optional<std::string_view> view(map_tile_text value) const noexcept {
        if (!value.has_value())
            return std::nullopt;
        return clamped_substr(text, value.start, value.size);
    }
};

struct map_tile_content {
    map_tile_coord coord;
    map_tile_lists lists;
};

using map_tile_result = std::variant<map_tile_content, refusal>;

/// The largest tile file that is read, as MapDocumentLimits.MaxTileBytes.
inline constexpr std::size_t max_map_tile_bytes = std::size_t{128} * 1024 * 1024;
/// The placements, spawns, player spawns and sculpt tiles of one tile together.
inline constexpr std::int64_t max_map_tile_rows = 1'048'576;

/// Reads the four DTO lists from a tile file, with the context supplied by its caller.
[[nodiscard]] map_tile_result parse_map_tile(std::string_view bytes, map_tile_coord coord, std::string_view source,
                                             std::string_view path) noexcept;

class map_root;
using map_document_lists_result = std::variant<map_tile_lists, refusal>;

/// Reads lists from an already checked whole-map root.
[[nodiscard]] map_document_lists_result read_map_document_lists(const map_root& root) noexcept;

} // namespace khaoz::worlddata::map
