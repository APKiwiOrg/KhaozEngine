#pragma once

#include "water_aperture.hpp"
#include "water_domain.hpp"
#include "water_footprints.hpp"

#include <functional>
#include <optional>
#include <span>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

struct water_occupied_outline {
    std::span<const wide_xz> ring;
};

struct water_containment_geometry {
    std::function<const water_footprint_result&(std::string_view)> footprints;
    std::function<std::span<const water_occupied_outline>(std::string_view)> occupied;
};

struct water_containment_request {
    std::string_view body;
    std::span<const record_ref> covers;
    exact_value level;
};

struct water_containment_report {
    bool complete = true;
    std::vector<water_relation_failure> findings;
    std::vector<patch_key_view> read;
    std::vector<record_ref> relations;
};

[[nodiscard]] water_containment_report check_water_containment(const fp::FpScope& scope, const map_effective_view& view,
                                                               const water_containment_request& request,
                                                               water_domain_shape& shape, water_footprints& declaration,
                                                               const water_containment_geometry& geometry,
                                                               std::optional<water_connectivity>& graph,
                                                               water_pair_budget& pairs);

} // namespace khaoz::worlddata::map
