#pragma once

#include "manifest_input.hpp"
#include "manifest_text.hpp"

#include <cstddef>
#include <vector>

namespace khaoz::fp {
class FpScope;
}

namespace khaoz::worlddata::tiles {
struct manifest;

struct foliage_archetype {
    nullable_manifest_text id = std::string{};
    float weight = 0;
};

struct manifest_foliage {
    nullable_manifest_text id = std::string{};
    std::int32_t plane = 0;
    float origin_x = 0, origin_z = 0, cell_size = 0;
    std::int32_t width = 0, height = 0;
    std::optional<std::vector<std::byte>> density = std::vector<std::byte>{};
    std::int32_t seed = 0;
    float spacing = 0, scale_min = 0, scale_max = 0, root_offset = 0;
    std::optional<std::vector<std::optional<foliage_archetype>>> archetypes =
        std::vector<std::optional<foliage_archetype>>{};
    std::vector<std::uint16_t> allowed_underlays;
    bool exclude_indoors = true, exclude_solid_objects = true;
    float door_clearance = 0, edge_fade = 0;
};

using foliage_rows = std::vector<std::optional<manifest_foliage>>;

[[nodiscard]] bool validate_foliage(const fp::FpScope&, manifest& value, manifest_input input, refusal_detail& refusal);

} // namespace khaoz::worlddata::tiles
