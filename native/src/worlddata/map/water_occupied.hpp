#pragma once

#include "water_bound_source.hpp"
#include "water_occupied_geometry.hpp"

#include <map>
#include <memory>
#include <span>
#include <utility>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

struct water_occupied_input {
    membership_rect area;
    std::optional<std::span<const space_footprint* const>> declared;
};

struct water_occupied_storage {
    explicit water_occupied_storage(std::pmr::memory_resource& upstream) : exact(upstream) {}

    water_exact_storage exact;
    std::map<std::pair<std::string_view, std::string_view>, std::string> digests;
    std::vector<water_occupied_part> parts;
};

using water_occupied_result = std::variant<std::unique_ptr<const water_occupied_storage>, water_bound_gap>;

[[nodiscard]] water_occupied_result prepare_water_occupied(const fp::FpScope& scope, const map_effective_view& view,
                                                           const water_occupied_input& input,
                                                           const space_refinement_limits& limits,
                                                           water_work_meter& meter);

} // namespace khaoz::worlddata::map
