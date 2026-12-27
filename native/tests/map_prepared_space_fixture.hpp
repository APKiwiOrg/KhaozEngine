#pragma once

#include "worlddata/map/membership_prepared_view.hpp"

#include <array>
#include <optional>
#include <vector>

namespace map_space_tests {

namespace map = khaoz::worlddata::map;

class prepared_fixture {
  public:
    explicit prepared_fixture(int index, std::string_view fault = {},
                              std::optional<map::space_query_limits> limits = {});
    prepared_fixture(const prepared_fixture&) = delete;

    map::map_effective_view view;
    std::array<map::exact_xz, 5> portal_points{};
    std::array<map::exact_xz, 2> centres{};

  private:
    std::array<map::effective_surface, 2> surfaces_;
    std::array<std::optional<map::surface_patch>, 2> patches_;
    std::array<map::space_patch_read, 2> reads_;
    std::vector<map::space_record_read> records_;
    std::array<map::space_storey, 1> storeys_{{{"storey", {}, 1}}};
    std::array<std::int32_t, 2> footprint_slots_{};
    std::array<std::int32_t, 1> opening_slots_{};
    std::array<map::lattice_vertex, 3> interval_{};
    std::array<map::chain_vertex, 3> bottom_{};
    std::array<map::chain_vertex, 2> top_{};
    std::array<map::water_rect, 1> room_rect_{};
    std::vector<map::lattice_address> long_ring_;
    std::array<map::water_ring, 1> rings_{};
    std::array<std::string_view, 1> cave_tags_{"cave-tag"}, outside_tags_{"outside-tag"}, span_tags_{"span-tag"};
};

} // namespace map_space_tests
