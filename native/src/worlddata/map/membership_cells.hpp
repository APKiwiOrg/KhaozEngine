#pragma once

#include "filled.hpp"
#include "membership_cell_index.hpp"
#include "membership_coordinates.hpp"
#include "membership_geometry_counts.hpp"
#include "membership_preflight.hpp"
#include "membership_triangle.hpp"
#include "posed_surface.hpp"

#include <limits>
#include <memory>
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
    std::optional<validated_ground> validated;
    std::optional<ground_shape> physical;
    std::optional<posed_patch> placed;

    [[nodiscard]] const ground_shape_view& world() const noexcept {
        return placed ? placed->data() : filled(physical).data();
    }

    std::size_t first = 0;
    std::size_t count = 0;
    std::size_t rank = no_membership_cell;
};

struct membership_cell_product {
    membership_cell_demand demand;
    const effective_surface* surface;
    exact_xz centre;
    cell_polygon polygon;
    std::uint32_t physical_faces;
    bool indoor;
    std::array<membership_prepared_triangles, 2> spans;

    [[nodiscard]] bool contains(const fp::FpScope& scope, exact_xz point) const noexcept;
};

class membership_cells {
  public:
    [[nodiscard]] static std::variant<membership_cells, membership_prepare_failure>
    build(const fp::FpScope& scope, const map_effective_view& view, const membership_inventory& inventory,
          membership_demands& demands, membership_prepare_limits limits, membership_face_allowance* faces = nullptr,
          membership_geometry_counts* counts = nullptr);

    [[nodiscard]] std::size_t find(membership_cell_demand demand) const noexcept;
    [[nodiscard]] std::size_t find(const fp::FpScope& scope, const map_effective_view& view,
                                   const effective_surface& surface, exact_xz point) const noexcept;
    [[nodiscard]] std::span<const membership_cell_product> rows() const noexcept { return cells_; }
    [[nodiscard]] bool has_patch(std::size_t read) const noexcept {
        return read < patches_.size() && patches_[read] != nullptr;
    }
    [[nodiscard]] const membership_patch_product& patch(std::size_t read) const noexcept { return *patches_[read]; }
    [[nodiscard]] const membership_prepared_triangles* charts(std::size_t cell) const noexcept;
    [[nodiscard]] std::size_t patch_count() const noexcept { return patch_count_; }
    [[nodiscard]] membership_prepare_limits remaining() const noexcept { return remaining_; }

  private:
    struct legacy_chart {
        std::size_t cell;
        membership_prepared_triangles triangles;
    };
    std::vector<legacy_chart> legacy_charts_;
    std::vector<std::unique_ptr<membership_patch_product>> patches_;
    std::vector<membership_cell_product> cells_;
    membership_cell_index placed_index_;
    std::size_t patch_count_ = 0;
    membership_prepare_limits remaining_;
};

/// Writes a face for each triangle and keeps exactly the coefficient bytes that no face holds itself.
[[nodiscard]] membership_prepare_status prepare_faces(const fp::FpScope& scope,
                                                      std::span<const std::array<exact_point, 3>> triangles,
                                                      std::span<membership_triangle> faces,
                                                      std::vector<std::byte>& coefficients, std::size_t& bytes,
                                                      membership_byte_refusal* byte_refusal = nullptr);
[[nodiscard]] membership_prepare_status prepare_triangles(const fp::FpScope& scope,
                                                          std::span<const std::array<exact_point, 3>> triangles,
                                                          std::size_t& bytes, membership_prepared_triangles& result,
                                                          membership_byte_refusal* byte_refusal = nullptr);

} // namespace khaoz::worlddata::map
