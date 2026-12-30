#pragma once

#include "space_effective_view.hpp"
#include "water_footprint_rows.hpp"
#include "water_work.hpp"

#include <map>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

struct water_footprint_result {
    std::vector<water_footprint_rect> rectangles;
    std::vector<patch_key_view> patches;
    bool complete;
};

class water_footprints {
  public:
    explicit water_footprints(map_effective_view view);
    [[nodiscard]] lattice_result<water_footprint_result> of(std::string_view space, const membership_rect& window,
                                                            water_work_meter& meter) const;
    [[nodiscard]] lattice_result<bool> proves_absent(patch_key_view patch) const;

  private:
    struct row {
        std::string_view id;
        const space_footprint* footprint;
        const effective_surface* lattice;
        std::size_t rank;
    };

    map_effective_view view_;
    std::vector<row> rows_;
    std::map<const space_footprint*, std::string_view> ids_;
};

} // namespace khaoz::worlddata::map
