#pragma once

#include "map_window_oracle.hpp"
#include "map_window_oracle_maps.hpp"
#include "worlddata/map/membership_coordinates.hpp"
#include "worlddata/map/terrain_canonical.hpp"

#include <optional>
#include <span>
#include <string>
#include <string_view>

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

void add_compared(compared_content& total, const compared_content& next);
void report_compared(std::string_view name, const compared_content& counts, bool require_all = false);
void report_family(map_kind family, const compared_content& counts, bool require_present);

} // namespace map_window_oracle
