#pragma once

#include "khaoz/khaoz_nav.h"
#include "worlddata/nav/map.hpp"

#include <cstdint>
#include <span>
#include <string>
#include <utility>
#include <vector>

namespace nav_test {

/// The records of the drops down a slope of one map, as a caller gives them.
struct slope_records {
    std::vector<khaoz_nav_descent> drops;
    std::vector<khaoz_nav_descent_face> faces;
    std::vector<khaoz_nav_shape_point> points;
    std::vector<std::pair<std::string, std::string>> owners;
    std::vector<uint8_t> fringe;
    bool drifted{};

    [[nodiscard]] khaoz_nav_descents rows() const;
    /// The faces of a drop, and the points of a face with the authored ones.
    [[nodiscard]] std::span<const khaoz_nav_descent_face> faces_of(const khaoz_nav_descent& drop) const;
    [[nodiscard]] std::span<const khaoz_nav_shape_point> points_of(const khaoz_nav_descent_face& face) const;
    [[nodiscard]] std::span<const uint8_t> fringe_of(const khaoz_nav_descent& drop) const;

  private:
    mutable std::vector<khaoz_nav_shape_owner> owner_rows_;
    mutable std::vector<uint8_t> names_;
};

/// Made-up shapes under every drop down a slope of a map. Ground faces belong to tiles of four columns, so drops beside
/// each other share them. Some drops also pass a solid and a ball.
[[nodiscard]] slope_records make_up_records(const khaoz::worlddata::nav::map& owner, bool drifted);

} // namespace nav_test
