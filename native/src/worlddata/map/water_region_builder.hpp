#pragma once

#include "map_text.hpp"
#include "scene_bounds.hpp"
#include "water_domain.hpp"
#include "water_footprints.hpp"
#include "water_occupied.hpp"
#include "water_region_cells.hpp"

#include <array>
#include <cstdint>
#include <map>
#include <optional>
#include <set>
#include <string>
#include <vector>

namespace khaoz::worlddata::map {

enum class water_region_kind : std::uint8_t { free_surface, closed, unresolved };

struct water_region_fragment {
    std::string id;
    std::string_view space;
    membership_boundary_identity lower;
    membership_boundary_identity upper;
};

struct water_region {
    std::string_view space;
    water_region_kind kind;
    std::optional<water_region_fragment> fragment;
    std::vector<surface_triangle> triangles;
    std::vector<water_polygon> semantic;
};

struct water_closed_contour {
    std::string_view space;
    std::optional<std::string> fragment;
    wide_xz from;
    wide_xz to;
};

struct water_fragment_extent {
    water_region_fragment fragment;
    scene_box bounds;
};

struct water_region_geometry {
    std::vector<water_region> regions;
    std::vector<water_closed_contour> closed_contours;
    std::vector<water_fragment_extent> fragment_bounds;
    std::optional<wide_rational> deepest;
    std::optional<water_bound_gap> unresolved;
    std::optional<std::string> unresolved_detail;
    std::vector<patch_key_view> patches;
    std::vector<std::string_view> surfaces;
};

class water_region_builder {
  public:
    water_region_builder(const fp::FpScope& scope, const map_effective_view& view, water_domain_shape& domain,
                         exact_value level, const space_refinement_limits& limits, water_work_meter& meter,
                         water_exact_storage& storage);

    [[nodiscard]] std::optional<water_bound_gap> add(std::string_view space, std::string_view footprint_id,
                                                     const water_footprint_rect& rect);
    void add(const water_occupied_part& part);
    [[nodiscard]] std::span<const patch_key_view> patch_reads() const noexcept { return geometry_.patches; }
    [[nodiscard]] std::span<const std::string_view> surface_reads() const noexcept { return geometry_.surfaces; }
    [[nodiscard]] water_region_geometry emit();
    [[nodiscard]] water_region_geometry take_evidence();

  private:
    using region_set = std::array<std::vector<water_polygon>, 3>;

    void compose(std::string_view space, std::span<const wide_xz> part, const water_bound_read& lower,
                 const water_bound_read* upper, const water_region_cells& bed, const water_region_cells* roof);
    void read_facts(const water_bound_read& read);

    const fp::FpScope& scope_;
    const map_effective_view& view_;
    water_domain_shape& domain_;
    exact_value level_;
    space_refinement_limits limits_;
    water_work_meter& meter_;
    water_exact_storage& storage_;
    std::map<std::string_view, region_set, ordinal_less> regions_;
    std::map<std::string, water_fragment_extent, ordinal_less> fragments_;
    water_region_geometry geometry_;
};

} // namespace khaoz::worlddata::map
