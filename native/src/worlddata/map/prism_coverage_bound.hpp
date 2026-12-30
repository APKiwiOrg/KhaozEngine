#pragma once

#include "membership_bound_context.hpp"
#include "prism_coverage_geometry.hpp"
#include "prism_coverage_workspace.hpp"

#include <map>

namespace khaoz::worlddata::map::prism_coverage {

struct footprint_cell {
    const topology_record& record;
    std::int32_t slot;
};

struct footprint_bound {
    const topology_record& record;
    const space_footprint& footprint;
    const bound_ref& bound;
    membership_rect extent;
    bool lower;
};

struct bound_plan {
    std::vector<membership_bound_request> requests;
    std::optional<space_refusal> refusal;
    std::size_t face_count = 0;
};

[[nodiscard]] cell_polygon corners(const fp::FpScope& fp, const map_effective_view& view, footprint_cell cell);
[[nodiscard]] membership_rect extent_of(std::span<const exact_xz> points);
[[nodiscard]] bool overlaps_open(membership_rect first, membership_rect second);
[[nodiscard]] space_refusal footprint_missing(const topology_record& record, const space_footprint& footprint,
                                              const bound_ref& bound);

class footprint_context {
  public:
    footprint_context(const fp::FpScope& fp, const map_effective_view& view, const space_refinement_limits& limits,
                      workspace& bytes, membership_face_allowance& faces);

    [[nodiscard]] bound_plan plan(const footprint_bound& source, workspace::charge& temporary);
    void validate_cell(const topology_record& record, std::int32_t slot, workspace::charge& temporary) const;
    void admit(std::span<const membership_bound_request> requests);
    void compile();
    [[nodiscard]] std::vector<surface_triangle> faces(const bound_plan& plan, workspace::charge& temporary) const;

  private:
    struct counted_patch {
        const validated_ground* validated;
        std::size_t faces = 0;
        cell_mask physical;
        std::optional<ground_shape> local;
        std::optional<posed_patch> placed;
    };

    struct counted_opening {
        std::size_t read;
        cell_mask cells;
        std::map<std::int32_t, opening_surface_faces> geometry;
    };

    [[nodiscard]] bound_plan opening(const footprint_bound& source, workspace::charge& temporary);
    [[nodiscard]] const validated_ground* validated(const space_patch_read& patch, const effective_surface& surface);

    const fp::FpScope& fp_;
    const map_effective_view& view_;
    const space_refinement_limits& limits_;
    membership_face_allowance& face_allowance_;
    workspace::charge retained_;
    std::map<std::size_t, validated_ground> validated_;
    std::map<std::size_t, counted_patch> counted_;
    std::map<record_ref, counted_opening, record_reference_less> openings_;
    std::size_t faces_ = 0;
    std::optional<refusal> refusal_;
};

} // namespace khaoz::worlddata::map::prism_coverage
