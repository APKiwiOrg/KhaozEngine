#pragma once

#include "membership_coordinates.hpp"
#include "membership_geometry_counts.hpp"
#include "membership_preflight.hpp"
#include "membership_triangle.hpp"

#include <limits>
#include <optional>
#include <span>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

inline constexpr auto no_membership_cell = std::numeric_limits<std::size_t>::max();

struct membership_prepared_triangles {
    std::vector<membership_triangle> faces;
    std::vector<std::byte> coefficients;
};

struct membership_patch_product {
    std::optional<ground_shape> physical;
    std::size_t first = 0;
    std::size_t count = 0;
    std::size_t rank = no_membership_cell;
};

struct membership_cell_product {
    membership_cell_demand demand;
    const effective_surface* surface;
    exact_xz centre;
    membership_rect bounds;
    std::uint32_t physical_faces;
    bool indoor;
    std::array<membership_prepared_triangles, 2> spans;

    [[nodiscard]] bool contains(exact_xz point) const noexcept;
};

class membership_cells {
  public:
    [[nodiscard]] static std::variant<membership_cells, membership_prepare_failure>
    build(const fp::FpScope& scope, const map_effective_view& view, const membership_inventory& inventory,
          const membership_demands& demands, membership_prepare_limits limits,
          membership_face_allowance* faces = nullptr, membership_geometry_counts* counts = nullptr);

    [[nodiscard]] std::size_t find(membership_cell_demand demand) const noexcept;
    [[nodiscard]] std::size_t find(const map_effective_view& view, const effective_surface& surface,
                                   exact_xz point) const noexcept;
    [[nodiscard]] std::span<const membership_cell_product> rows() const noexcept { return cells_; }
    [[nodiscard]] const membership_patch_product& patch(std::size_t read) const noexcept { return patches_[read]; }
    [[nodiscard]] std::size_t patch_count() const noexcept { return patch_count_; }
    [[nodiscard]] membership_prepare_limits remaining() const noexcept { return remaining_; }

  private:
    std::vector<membership_patch_product> patches_;
    std::vector<membership_cell_product> cells_;
    std::size_t patch_count_ = 0;
    membership_prepare_limits remaining_;
};

[[nodiscard]] membership_prepare_status prepare_triangles(const fp::FpScope& scope,
                                                          std::span<const std::array<exact_point, 3>> triangles,
                                                          std::size_t& bytes, membership_prepared_triangles& result,
                                                          membership_byte_refusal* byte_refusal = nullptr);

} // namespace khaoz::worlddata::map
