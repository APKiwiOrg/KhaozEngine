#pragma once

#include "worlddata/map/membership_prepared_view.hpp"

#include <array>
#include <optional>
#include <string>
#include <vector>

namespace map_space_tests {

namespace map = khaoz::worlddata::map;

/// The reason and every identifier of a refusal as one line.
[[nodiscard]] std::string refusal_row(const map::space_refusal& error);

/// The surfaces of a view, one of them in a frame whose height datum is unknown.
[[nodiscard]] std::vector<map::effective_surface> with_datum(const map::map_effective_view& view,
                                                             std::string_view surface);

class prepared_fixture {
  public:
    explicit prepared_fixture(int index, std::string_view fault = {},
                              std::optional<map::space_query_limits> limits = {}, bool posed = false,
                              bool over_room_limit = false);
    prepared_fixture(const prepared_fixture&) = delete;

    map::map_effective_view view;
    static constexpr std::size_t far_footprints = 2000;

    std::array<map::exact_xz, 5> portal_points{};
    std::array<map::exact_xz, 2> centres{};

  private:
    std::array<map::effective_surface, 3> surfaces_;
    std::array<std::optional<map::surface_patch>, 6> patches_;
    std::array<map::space_patch_read, 6> reads_;
    std::array<std::string, 6> digests_;
    std::vector<map::space_record_read> records_;
    std::array<map::space_storey, 1> storeys_{{{"storey", {}, 1}}};
    std::array<std::int32_t, 2> footprint_slots_{};
    std::array<std::int32_t, 1> opening_slots_{};
    std::array<std::int32_t, 1> wide_slots_{};
    std::array<map::record_ref, 1> link_openings_{};
    std::array<map::record_ref, 1> link_portals_{};
    std::array<map::lattice_vertex, 3> interval_{};
    std::array<map::chain_vertex, 5> bottom_{};
    std::vector<std::string> far_names_;
    std::array<std::int32_t, 1> far_slots_{};
    std::array<map::chain_vertex, 2> top_{};
    std::array<map::water_rect, 1> room_rect_{};
    std::array<map::vertex_pair, 2> seam_vertices_{};
    std::vector<map::lattice_address> long_ring_;
    std::array<map::water_ring, 4> rings_{};
    std::array<std::vector<map::lattice_address>, 4> ring_vertices_;
    std::array<std::string_view, 1> cave_tags_{"cave-tag"}, outside_tags_{"outside-tag"}, span_tags_{"span-tag"};
};

/// A record of the view to change, which the scene behind the view owns.
template <typename Record> [[nodiscard]] Record& edit_record(const map::map_effective_view& view, std::string_view id) {
    // NOLINTNEXTLINE(cppcoreguidelines-pro-type-const-cast): the reads of a view are constant, their scene is not.
    auto& record = const_cast<map::topology_record&>(*view.record(view.record_witness(id)->reference).record);
    return std::get<Record>(record.value);
}

} // namespace map_space_tests
