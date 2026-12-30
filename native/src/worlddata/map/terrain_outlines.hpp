#pragma once

#include "terrain_canonical.hpp"
#include "terrain_preparation.hpp"

#include <compare>
#include <cstddef>
#include <cstdint>
#include <memory_resource>
#include <optional>
#include <span>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

struct terrain_sheet {
    std::string_view owner;
    std::optional<patch_key_view> patch;

    [[nodiscard]] std::strong_ordering operator<=>(const terrain_sheet& other) const noexcept;
    bool operator==(const terrain_sheet&) const noexcept = default;
};

struct terrain_coverage_view {
    terrain_face_key face;
    paint_coverage paint;
    std::span<const exact_point> polygon;

    [[nodiscard]] terrain_sheet sheet() const noexcept { return {face.owner, face.patch}; }
};

struct terrain_outline_key {
    terrain_sheet sheet;
    std::uint16_t material;

    auto operator<=>(const terrain_outline_key&) const noexcept = default;
};

struct terrain_outline_edge {
    exact_xz a;
    exact_xz b;
};

using terrain_outline = std::pmr::vector<terrain_outline_edge>;

struct terrain_outline_binding {
    terrain_outline_key key;
    std::size_t outline;
};

struct terrain_outlines {
    std::pmr::vector<terrain_outline> edges;
    std::pmr::vector<terrain_outline_binding> bindings;

    [[nodiscard]] std::optional<std::size_t> find(terrain_outline_key key) const noexcept;
};

[[nodiscard]] bool terrain_needs_feather(paint_coverage paint) noexcept;
[[nodiscard]] terrain_outline_key terrain_feather_key(const terrain_coverage_view& partition) noexcept;

[[nodiscard]] terrain_outlines build_terrain_outlines(const fp::FpScope& scope, const map_effective_view& view,
                                                      std::span<const terrain_coverage_view> partitions,
                                                      scene_acquisition_admission::workspace& admission,
                                                      std::pmr::memory_resource& memory);

} // namespace khaoz::worlddata::map
