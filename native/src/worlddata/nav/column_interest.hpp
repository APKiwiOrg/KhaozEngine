#pragma once

#include "map.hpp"

namespace khaoz::worlddata::nav {

struct axis_span {
    std::size_t first{}, end{};
    bool outside{};
};

struct column_bounds {
    axis_span x, z;
};

class column_interest {
  public:
    column_interest(const capture& columns, uint32_t areas);

    [[nodiscard]] axis_span along_x(double lower, double upper) const noexcept;
    [[nodiscard]] axis_span along_z(double lower, double upper) const noexcept;
    [[nodiscard]] bool may_refuse(column_bounds bounds) const noexcept;
    [[nodiscard]] bool may_refuse(khaoz_nav_segment segment, double radius) const noexcept;

  private:
    const capture* columns_;
    bool intrinsic_;
    std::size_t stride_;
    std::vector<uint32_t> prefix_;
};

class layer_interest {
  public:
    layer_interest(const column_interest& interest, const layer& layer, const capture& columns, double radius);

    [[nodiscard]] bool may_refuse(direction cell) const noexcept;

  private:
    const column_interest* interest_;
    std::vector<axis_span> x_, z_;
};

} // namespace khaoz::worlddata::nav
