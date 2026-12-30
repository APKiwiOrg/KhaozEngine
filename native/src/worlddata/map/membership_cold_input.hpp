#pragma once

#include "membership_bound_context.hpp"
#include "membership_point_kernel.hpp"
#include "membership_prepared_view.hpp"
#include "membership_view_cache.hpp"
#include "space_geometry.hpp"

#include <algorithm>
#include <optional>
#include <ranges>
#include <span>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

class membership_cold_view {
  public:
    explicit membership_cold_view(const map_effective_view& view);
    explicit membership_cold_view(const map_effective_view&&) = delete;
    membership_cold_view(const membership_cold_view&) = delete;
    membership_cold_view& operator=(const membership_cold_view&) = delete;

    [[nodiscard]] const map_effective_view& source() const& noexcept { return source_; }
    const map_effective_view& source() const&& = delete;
    [[nodiscard]] const map_effective_view& indexed() const& noexcept { return indexed_; }
    const map_effective_view& indexed() const&& = delete;
    [[nodiscard]] const membership_space_index& spaces() const& noexcept { return spaces_; }
    const membership_space_index& spaces() const&& = delete;
    [[nodiscard]] std::span<const topology_record* const> ordered() const& noexcept { return ordered_; }
    std::span<const topology_record* const> ordered() const&& = delete;
    [[nodiscard]] std::span<const topology_record* const> footprints() const& noexcept { return footprints_; }
    std::span<const topology_record* const> footprints() const&& = delete;
    [[nodiscard]] std::span<const topology_record* const> portals() const& noexcept { return portals_; }
    std::span<const topology_record* const> portals() const&& = delete;
    [[nodiscard]] std::span<const topology_record* const> prisms() const& noexcept { return prisms_; }
    std::span<const topology_record* const> prisms() const&& = delete;
    /// The surfaces with an indoor span, by id.
    [[nodiscard]] std::span<const effective_surface* const> indoor_surfaces() const& noexcept { return indoor_; }
    std::span<const effective_surface* const> indoor_surfaces() const&& = delete;
    /// The ranks of those surfaces whose span belongs to one space.
    [[nodiscard]] auto indoor_ranks(std::size_t space) const noexcept {
        return std::ranges::equal_range(indoor_spaces_, space, {}, &indoor_space::space) |
               std::views::transform(&indoor_space::rank);
    }
    [[nodiscard]] bool portal_uses_prism(const cave_portal& portal) const noexcept {
        return portal_prisms_.contains_endpoint(portal);
    }
    [[nodiscard]] std::size_t prism_vertices() const noexcept { return prism_vertices_; }
    [[nodiscard]] membership_room_failure room_failure() const noexcept { return room_failure_; }
    [[nodiscard]] membership_boundary_result boundary(std::string_view owner, std::string_view role) const& {
        return cache_.boundary(owner, role);
    }
    membership_boundary_result boundary(std::string_view, std::string_view) const&& = delete;
    [[nodiscard]] const resource_pose* prism_pose(std::string_view id) const noexcept { return cache_.prism_pose(id); }
    [[nodiscard]] const prism_polygon_result& prism_rings(const fp::FpScope& scope,
                                                          const topology_record& record) const& {
        return cache_.prism_rings(scope, record);
    }
    const prism_polygon_result& prism_rings(const fp::FpScope&, const topology_record&) const&& = delete;

  private:
    struct indoor_space {
        std::size_t space;
        std::size_t rank;
    };

    const map_effective_view& source_;
    membership_record_index records_;
    map_effective_view indexed_;
    membership_space_index spaces_;
    std::vector<const topology_record*> ordered_;
    std::vector<const topology_record*> footprints_;
    std::vector<const topology_record*> portals_;
    std::vector<const topology_record*> prisms_;
    std::vector<const effective_surface*> indoor_;
    std::vector<indoor_space> indoor_spaces_;
    portal_prism_spaces portal_prisms_;
    std::size_t prism_vertices_ = 0;
    membership_room_failure room_failure_ = membership_room_failure::none;
    membership_view_cache cache_;
};

struct membership_cold_candidate {
    const topology_record* footprint;
    std::size_t space;
    std::array<membership_context_bound, 2> bounds;
};

struct membership_cold_chain {
    record_ref reference;
    const topology_record* source;
    std::span<const chain_vertex> ends;
    std::size_t first_cell = 0;
    std::size_t cell_count = 0;
    mutable std::optional<exact_value> height = {};
};

struct membership_cold_portal {
    const topology_record* record;
    std::size_t lower;
    std::optional<std::size_t> upper;
};

/// One point's plan. A worker keeps one and plans into it again and again.
struct membership_cold_plan {
    membership_patch_validation validated;
    arrival_groups bands;
    std::vector<record_ref> band_references;
    std::vector<std::size_t> band_chains;
    std::vector<membership_cold_candidate> candidates;
    std::vector<membership_cold_portal> portals;
    std::vector<membership_cold_chain> chains;
    std::vector<membership_cell_demand> chain_cells;
    std::vector<membership_bound_request> demands;
    std::vector<const topology_record*> incident;
    /// The first source patch past the allowance. It refuses once the planning has found nothing else.
    std::optional<membership_cold_failure> pending;
};

/// The patches that one point's own context may hold.
[[nodiscard]] std::size_t point_context_patches(const space_query_limits& limits) noexcept;

using membership_vertex_result = std::variant<exact_xz, membership_cold_failure>;
using membership_incidence = std::variant<bool, membership_cold_failure>;

[[nodiscard]] membership_vertex_result cold_vertex(const fp::FpScope& scope, const map_effective_view& view,
                                                   const lattice_vertex& vertex) noexcept;
/// Whether a point lies on a portal, counting the segments it looks at.
[[nodiscard]] membership_incidence cold_portal_incident(const fp::FpScope& fp, const map_effective_view& view,
                                                        const cave_portal& portal, exact_xz point,
                                                        std::size_t* segments = nullptr) noexcept;
[[nodiscard]] std::optional<membership_cold_failure>
plan_cold_membership(const fp::FpScope& fp, const membership_cold_view& view, exact_xz point,
                     std::span<const membership_bound_request> extra, const membership_bound_context* shared,
                     membership_cold_plan& into);

template <typename T> std::variant<T, membership_cold_failure> cold_geometry(lattice_result<T> value) noexcept {
    if (auto* result = std::get_if<T>(&value))
        return std::move(*result);
    if (auto* error = std::get_if<refusal>(&value)) {
        space_refusal cause{error->reason};
        cause.detail = std::move(*error);
        return membership_cold_failure{project_membership_refusal(cause), std::move(cause)};
    }
    return membership_cold_failure{membership_status::not_representable, {}};
}
[[nodiscard]] std::variant<const topology_record*, membership_cold_failure>
cold_record(const map_effective_view& view, record_ref reference, std::string_view type) noexcept;

} // namespace khaoz::worlddata::map
