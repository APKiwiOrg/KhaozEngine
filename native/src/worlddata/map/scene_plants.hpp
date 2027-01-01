#pragma once

#include "foliage.hpp"
#include "membership_coordinates.hpp"
#include "scene_foliage_index.hpp"
#include "scene_owners.hpp"
#include "space_effective_view.hpp"

#include <cstddef>
#include <optional>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

struct foliage_floor {
    std::string_view id;
    ground_frame frame;
};

struct foliage_floor_window {
    std::vector<foliage_floor> floors;
    double cell{};
    double clearance{};
};

/// The work of one layer in a plan, by the place of each row in the lists of the source.
struct foliage_owner_queries {
    foliage_query_progress placements;
    foliage_query_progress layer_owners;
};

/// What a scene asks about the things for which plants make room. Every name points into the source.
class scene_plants {
  public:
    scene_plants() = default;
    virtual ~scene_plants() = default;

    /// The floors on which the plants of a chunk can stand, and how far around it they are read.
    [[nodiscard]] virtual foliage_floor_window floors_for(const fp::FpScope& scope, const foliage::layer& layer,
                                                          foliage::coord chunk) const = 0;
    /// Whoever can keep plants of a layer out of a rectangle, each followed by what its masks and its seat need.
    [[nodiscard]] virtual std::vector<scene_dependency_key>
    owners_for(const fp::FpScope& scope, const foliage::layer& layer, membership_rect rectangle,
               const foliage_owner_queries* queries = nullptr) const = 0;
    /// The ground that an owner needs for its seat, when the layer says on what it stands.
    [[nodiscard]] virtual std::optional<space_scope> seat_for(const fp::FpScope& scope, const foliage::layer& layer,
                                                              scene_dependency_key owner,
                                                              space_query_limits limits) const = 0;
    /// The layer with the masks and the supports of every owner that these queries have found. Never null.
    [[nodiscard]] virtual const foliage::layer* described(const foliage::layer& layer,
                                                          const foliage_owner_queries& queries) const = 0;

    /// How many rows a query can mark. A source that finds more of them later makes the lists longer itself.
    [[nodiscard]] virtual std::size_t placement_rows() const noexcept = 0;
    [[nodiscard]] virtual std::size_t max_layer_owner_rows() const noexcept = 0;

    /// How many rows the whole map had to look at. Nothing from a source that does not know its whole map.
    [[nodiscard]] virtual std::optional<std::size_t> mask_candidates(std::string_view layer,
                                                                     foliage_bounds rectangle) const = 0;
    [[nodiscard]] virtual std::optional<std::size_t> placement_candidates(foliage_bounds rectangle) const = 0;

  protected:
    scene_plants(const scene_plants&) = default;
    scene_plants(scene_plants&&) = default;
    scene_plants& operator=(const scene_plants&) = default;
    scene_plants& operator=(scene_plants&&) = default;
};

} // namespace khaoz::worlddata::map
