#pragma once

#include "resource_transforms.hpp"
#include "water_query.hpp"

namespace khaoz::worlddata::map {

struct water_query_input {
    std::span<const water_body> bodies;
    std::span<const water_medium> media;
    std::span<const water_body* const> local{};
    std::span<const standalone_transform> transforms{};
};

[[nodiscard]] water_query prepare_water_query(const fp::FpScope& fp, const membership_cold_view& view,
                                              const water_query_input& input);

} // namespace khaoz::worlddata::map
