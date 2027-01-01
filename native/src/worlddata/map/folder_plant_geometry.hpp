#pragma once

#include "folder_names.hpp"
#include "folder_plant_limits.hpp"
#include "scene_foliage_index.hpp"

#include <cstdint>
#include <optional>
#include <string_view>

namespace khaoz::worlddata::map {

enum class thing_kind : std::uint8_t;

/// A closed rectangle of addressable squares. An empty range has a last square before its first.
struct plant_square_range {
    square_place first;
    square_place last;

    [[nodiscard]] bool contains(square_place square) const noexcept;
    [[nodiscard]] std::uint64_t count() const noexcept;
};

[[nodiscard]] bool valid_plant_rectangle(foliage_bounds bounds) noexcept;
[[nodiscard]] plant_square_range plant_squares(foliage_bounds bounds) noexcept;

/// One foreign square reached by an owner union or a settings surface mask. Ids are quoted.
struct plant_entry {
    square_place square;
    square_place home;
    std::int32_t layer;
    thing_kind kind;
    std::string_view id;
    foliage_bounds bounds;
    std::optional<std::string_view> mask_id;
};

[[nodiscard]] bool page_before(const plant_entry& a, const plant_entry& b);
[[nodiscard]] bool is_plant_owner(thing_kind kind) noexcept;

} // namespace khaoz::worlddata::map
