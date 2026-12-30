#pragma once

#include "water_bound_read.hpp"

#include <array>
#include <map>
#include <optional>
#include <span>
#include <vector>

namespace khaoz::worlddata::map {

using water_polygon = std::vector<wide_xz>;

struct water_region_face {
    surface_triangle triangle;
    std::array<wide_xz, 3> ring;
    wide_rational area;
    wide_rational minimum_y;
};

struct water_region_cell {
    std::vector<water_region_face> faces;
    std::optional<wide_rational> legacy;
};

class water_region_cells {
  public:
    water_region_cells(const map_effective_view& view, const water_bound_read& read, water_exact_storage& storage);

    [[nodiscard]] const std::optional<ground_frame>& frame() const noexcept { return frame_; }
    [[nodiscard]] lattice_rect range(const water_geometry::bounds& box) const;
    [[nodiscard]] water_geometry::interval row_edges(water_exact_storage& storage, std::int64_t row) const;
    [[nodiscard]] wide_rational edge(water_exact_storage& storage, std::int64_t coordinate) const;
    [[nodiscard]] const water_region_cell* find(lattice_cell cell) const noexcept;

  private:
    std::optional<ground_frame> frame_;
    wide_rational exact_unit_;
    std::map<std::pair<std::int64_t, std::int64_t>, water_region_cell> cells_;
};

} // namespace khaoz::worlddata::map
