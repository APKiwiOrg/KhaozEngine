#pragma once

#include "ground_legacy.hpp"
#include "ground_shape.hpp"
#include "scene_bounds.hpp"

#include <cstdint>
#include <optional>
#include <string_view>
#include <variant>

namespace khaoz::worlddata::map {

struct placement_cell_key {
    std::string_view layer;
    std::int32_t x;
    std::int32_t z;
    std::int32_t plane;
    std::int32_t cohort;

    bool operator==(const placement_cell_key&) const noexcept = default;
};

struct placement_xz {
    double x;
    double z;
};

struct placement_domain {
    submission_anchor anchor;
    float_xz minimum;
    float_xz maximum;
};

[[nodiscard]] std::optional<std::int64_t> placement_anchor_metres(double position) noexcept;

[[nodiscard]] std::variant<placement_cell_key, refusal>
placement_cell_for(std::string_view layer, placement_xz position, float tile_size, bool roof) noexcept;

[[nodiscard]] std::variant<placement_domain, refusal>
placement_cell_domain(float tile_size, const placement_cell_key& key, std::int64_t anchor_y) noexcept;

[[nodiscard]] std::variant<scene_box, refusal> placement_cell_coverage(const placement_cell_key& key,
                                                                       float tile_size) noexcept;

} // namespace khaoz::worlddata::map
