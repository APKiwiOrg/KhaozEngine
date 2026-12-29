#pragma once

#include "membership_occupied.hpp"
#include "water_refinement.hpp"

#include <deque>
#include <map>
#include <optional>
#include <span>
#include <string_view>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

using water_part_height = std::variant<exact_value, surface_triangle>;

struct water_part_boundary {
    membership_boundary_identity identity;
    std::optional<water_part_height> height;
};

struct water_occupied_part {
    std::string_view space;
    water_part_boundary lower;
    water_part_boundary upper;
    std::vector<wide_xz> polygon;
    std::vector<std::string_view> path;
    std::optional<record_ref> parent;
};

struct water_room_volume {
    std::string_view space;
    record_ref parent;
    water_part_boundary lower;
    water_part_boundary upper;
    std::span<const wide_xz> polygon;
};

class water_occupied_collector {
  public:
    water_occupied_collector(water_exact_storage& storage, const space_refinement_limits& limits)
        : storage_(storage), limits_(limits) {}

    void append(water_occupied_part description, std::span<const wide_xz> normalized);
    [[nodiscard]] const std::deque<water_occupied_part>& parts() const noexcept { return parts_; }
    [[nodiscard]] std::span<const std::size_t> for_space(std::string_view space) const noexcept;
    [[nodiscard]] std::vector<water_occupied_part> take() &&;

  private:
    water_exact_storage& storage_;
    const space_refinement_limits& limits_;
    std::deque<water_occupied_part> parts_;
    std::map<std::string_view, std::vector<std::size_t>, std::less<>> by_space_;
    std::int64_t vertices_ = 0;
};

void carve_water_part(water_occupied_collector& target, const water_occupied_part& parent,
                      const water_occupied_part& child, water_pair_budget& budget);
void intersect_water_room(water_occupied_collector& target, const water_occupied_part& parent,
                          const water_room_volume& room, water_pair_budget& budget);

} // namespace khaoz::worlddata::map
