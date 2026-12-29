#pragma once

#include "ground_vertices.hpp"
#include "membership_patch_geometry.hpp"
#include "terrain_canonical.hpp"
#include "terrain_preparation.hpp"

#include <cstddef>
#include <map>
#include <memory_resource>
#include <optional>
#include <set>

namespace khaoz::worlddata::map {

struct terrain_address_less {
    [[nodiscard]] bool operator()(lattice_address first, lattice_address second) const noexcept;
};

struct terrain_boundary_row_less {
    [[nodiscard]] bool operator()(const lattice_address& first, const lattice_address& last) const noexcept;
};

class terrain_boundary_frontier {
  public:
    terrain_boundary_frontier(scene_acquisition_admission::workspace& scratch, std::pmr::memory_resource& memory);

    void advance(std::int64_t z) noexcept;
    void observe(const ground_vertex& vertex, patch_key_view patch);

  private:
    static std::pmr::memory_resource* reserve_header(scene_acquisition_admission::workspace& scratch,
                                                     std::pmr::memory_resource& memory);

    scene_acquisition_admission::workspace& scratch_;
    std::pmr::map<lattice_address, exact_point, terrain_boundary_row_less> vertices_;
};

[[nodiscard]] std::size_t terrain_boundary_walks() noexcept;

using terrain_boundary_vertices = std::pmr::map<lattice_address, exact_point, terrain_address_less>;
using terrain_boundary_addresses = std::pmr::set<lattice_address, terrain_address_less>;

[[nodiscard]] terrain_boundary_addresses terrain_edge_addresses(const membership_patch_geometry& geometry,
                                                                lattice_address first, lattice_address last,
                                                                std::pmr::memory_resource& memory);

[[nodiscard]] std::optional<exact_point> terrain_boundary_point(const membership_patch_geometry& geometry,
                                                                lattice_address address);

/// Bounds the native rows used to resolve a patch's stored boundary vertices.
[[nodiscard]] std::uint64_t terrain_boundary_bytes(const surface_patch_view& patch) noexcept;

/// Checks all shared vertices without keeping the checked boundary.
void check_terrain_boundary(const membership_patch_geometry& geometry, std::pmr::memory_resource& memory);

/// Resolves the vertices along an axis-aligned segment of a checked source.
[[nodiscard]] terrain_boundary_vertices terrain_boundary_range(const membership_patch_geometry& geometry,
                                                               lattice_address first, lattice_address last,
                                                               exact_xz from, exact_xz to,
                                                               std::pmr::memory_resource& memory);

class terrain_wall_sources {
  public:
    terrain_wall_sources(scene_acquisition_admission::workspace& admission, std::pmr::memory_resource& memory,
                         std::size_t strip_count);

    void add(const boundary_chain* chain);
    void index();
    [[nodiscard]] std::optional<exact_point> point(const ground_surface& surface, const surface_patch_view& patch,
                                                   lattice_address address) const;
    void prepare(const fp::FpScope& scope, const ground_surface& surface, const surface_patch& patch);
    void consume(patch_key_view patch);
    [[nodiscard]] std::size_t walks() const noexcept { return walks_; }

  private:
    using requested_points = std::pmr::map<lattice_address, std::optional<exact_point>, terrain_address_less>;

    struct prepared_source {
        prepared_source(scene_acquisition_admission::workspace& admission, std::pmr::memory_resource& memory);
        scene_acquisition_admission::workspace ledger;
        requested_points points;
    };

    struct source {
        patch_key_view key;
        std::span<const boundary_chain* const> chains;
        std::size_t remaining;
        std::optional<prepared_source> prepared;
    };

    [[nodiscard]] std::span<source>::iterator find(patch_key_view patch);
    [[nodiscard]] std::span<const source>::iterator find(patch_key_view patch) const;

    scene_acquisition_admission::workspace& admission_;
    std::pmr::memory_resource& memory_;
    std::pmr::vector<const boundary_chain*> chains_;
    std::pmr::vector<source> sources_;
    std::size_t walks_ = 0;
};

void capture_terrain_wall(const fp::FpScope& scope, const map_effective_view& view, std::string_view id,
                          const wall_strip& strip, const boundary_chain& lower, const boundary_chain& upper,
                          terrain_wall_sources& sources, scene_acquisition_admission::workspace& admission,
                          std::pmr::vector<terrain_canonical_face>& rows, std::pmr::memory_resource& memory);

} // namespace khaoz::worlddata::map
