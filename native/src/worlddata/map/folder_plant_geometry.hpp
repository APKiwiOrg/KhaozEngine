#pragma once

#include "folder_names.hpp"
#include "refusal.hpp"
#include "scene_foliage_index.hpp"

#include <cstdint>
#include <exception>
#include <optional>
#include <string_view>

namespace khaoz::worlddata::map {

enum class thing_kind : std::uint8_t;

inline constexpr std::uint64_t max_plant_fanout = 256;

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

/// The largest rectangle, or the rectangle that exceeded the save limit.
struct plant_fanout {
    thing_kind kind;
    refusal_text owner;
    std::int32_t layer;
    std::uint64_t count;
    std::uint64_t limit = max_plant_fanout;
};

struct plant_rule_work {
    square_place square;
    std::uint64_t count;
    std::uint64_t limit;
};

struct plant_rule_work_exceeded final : std::exception {
    explicit plant_rule_work_exceeded(plant_rule_work detail) noexcept : work(detail) {}

    plant_rule_work work;
};

struct plant_fanout_exceeded final : std::exception {
    explicit plant_fanout_exceeded(plant_fanout detail) noexcept : fanout(detail) {}

    plant_fanout fanout;
};

} // namespace khaoz::worlddata::map
