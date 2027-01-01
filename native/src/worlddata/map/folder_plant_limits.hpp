#pragma once

#include "folder_names.hpp"
#include "refusal.hpp"

#include <cstdint>
#include <exception>

namespace khaoz::worlddata::map {

enum class thing_kind : std::uint8_t;
inline constexpr std::uint64_t max_plant_fanout = 256;

/// The largest rectangle, or the rectangle that exceeded the save limit.
struct plant_fanout {
    thing_kind kind;
    refusal_text owner;
    std::int32_t layer;
    std::uint64_t count;
    std::uint64_t limit = max_plant_fanout;
    /// The mask of a floor of `map.json`, which has a rectangle of its own.
    refusal_text mask{};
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
