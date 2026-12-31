#pragma once

#include "product_read.hpp"

#include <array>
#include <map>
#include <memory>
#include <mutex>

namespace khaoz::worlddata::tiles {

class map_surface {
  public:
    map_surface(std::shared_ptr<const version> snapshot, std::int32_t plane);

    [[nodiscard]] std::vector<khaoz_tiles_map_cell> sample(const fp::FpScope&, khaoz_tiles_map_grid, product_outcome&);

  private:
    using region_water_cells = std::array<float, std::size_t{region_edge} * region_edge>;
    using water_regions = std::map<std::pair<std::int32_t, std::int32_t>, region_water_cells>;
    struct water_lookup {
        region_coord region{};
        const region_water_cells* values = nullptr;
    };

    [[nodiscard]] const region_water_cells* water_at(const fp::FpScope&, const product_view&, region_coord,
                                                     product_outcome&);
    [[nodiscard]] float water_cell(const fp::FpScope&, const product_view&, tile_coord, water_lookup&,
                                   product_outcome&);
    [[nodiscard]] std::vector<khaoz_tiles_map_cell> sample_rows(const fp::FpScope&, const product_view&,
                                                                khaoz_tiles_map_grid, product_outcome&);

    const std::shared_ptr<const version> snapshot_;
    const std::int32_t plane_;
    std::mutex water_mutex_;
    water_regions water_;
};

[[nodiscard]] bool valid_map_grid(khaoz_tiles_map_grid, std::uint32_t count) noexcept;

} // namespace khaoz::worlddata::tiles
