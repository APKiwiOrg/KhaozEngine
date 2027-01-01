#pragma once

#include "map_window_oracle.hpp"
#include "map_window_oracle_maps.hpp"
#include "worlddata/map/membership_coordinates.hpp"
#include "worlddata/map/terrain_canonical.hpp"

#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <vector>

namespace map_window_oracle {

[[nodiscard]] bool window_contains(const membership_rect& window, float x, float z);
[[nodiscard]] std::size_t compared_walls(std::span<const terrain_canonical_face* const> faces,
                                         const space_scope& scope);
struct link_view {
    const map_effective_view& surfaces;
    std::span<const terrain_canonical_face* const> faces{};
};

struct paired_link_views {
    link_view narrow;
    link_view whole;
};

[[nodiscard]] std::optional<std::string> compare_visible_links(const paired_link_views& views, const space_scope& scope,
                                                               compared_content& compared);

struct ground_cell_faces {
    patch_key_view patch;
    std::int32_t cell;
    std::int64_t faces;
};

struct solid_topology_check {
    std::string missing;
    std::vector<record_ref> walls;
    std::vector<ground_cell_faces> ground;
    std::vector<std::string> format9_undiscovered;
};

[[nodiscard]] solid_topology_check compare_authored_topology(const scoped_scene& narrow, const scoped_scene& whole,
                                                             const scene_scope& scope);

void add_compared(compared_content& total, const compared_content& next);
void report_compared(std::string_view name, const compared_content& counts, bool require_all = false);
void report_family(map_kind family, const compared_content& counts, bool require_present);

} // namespace map_window_oracle
