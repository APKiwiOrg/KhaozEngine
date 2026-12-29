#pragma once

#include "map_plant_clearance_case.hpp"

#include <iosfwd>

namespace map_plant_tests {

/// A clearance chunk with drawn models, limits and place, as the managed driver dresses it from the same seed.
class instance_case {
  public:
    instance_case(int theme, int index);
    instance_case(const instance_case&) = delete;

    /// Gives the layer two models whose weights split exactly on the model channel of one address.
    void tie(std::int32_t x, std::int32_t z);

    clearance_case cleared;
    /// Whether the case asks for that tie.
    bool tied = false;

  private:
    int first_model_ = 0;
};

void check_instance_boundaries(std::istream& fixture, const khaoz::fp::FpScope& scope,
                               const khaoz::worlddata::map::space_scope& plain,
                               const khaoz::worlddata::map::space_scope& posed);

} // namespace map_plant_tests
