#pragma once

#include "foliage.hpp"
#include "plant_pose_geometry.hpp"
#include "scene_foliage_index.hpp"
#include "scene_owners.hpp"
#include "scene_plants.hpp"

#include <cstddef>
#include <cstdint>
#include <map>
#include <optional>
#include <span>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

struct foliage_owner_support {
    std::vector<scene_dependency_key> dependencies;
    bool has_seat{};
};

/// The name that a scene gives to the owner of a mask.
[[nodiscard]] inline scene_dependency_key foliage_owner_key(const foliage::owner_ref& owner) noexcept {
    return {foliage::child_names[static_cast<std::size_t>(owner.kind)], owner.id};
}

struct foliage_owner_bounds {
    scene_dependency_key owner;
    foliage_bounds bounds;
};

/// Looks for the floors around a chunk. Each floor can widen the search, until none comes in any more.
class foliage_floor_search {
  public:
    foliage_floor_search(const fp::FpScope& scope, const foliage::layer& layer) : scope_(scope), layer_(layer) {}

    /// How far around the chunk a floor counts.
    [[nodiscard]] double padding() const noexcept { return padding_; }
    void add(const foliage_floor& floor, const effective_transform* pose);
    [[nodiscard]] std::size_t floors() const noexcept { return seen_.size(); }
    /// Whether the floors since the last call ask for a wider search.
    [[nodiscard]] bool widen();
    [[nodiscard]] foliage_floor_window finish();

  private:
    const fp::FpScope& scope_;
    const foliage::layer& layer_;
    std::map<std::string_view, foliage_floor, ordinal_less> seen_;
    std::size_t counted_ = 0;
    plant_read_reach reach_;
    double padding_ = 0.01;
    double cell_ = 0;
    double clearance_ = 0;
};

class scene_foliage_capture;

class scene_foliage_metadata final : public scene_plants {
  public:
    [[nodiscard]] foliage_floor_window floors_for(const fp::FpScope& scope, const foliage::layer& layer,
                                                  foliage::coord chunk) const override;
    [[nodiscard]] std::vector<scene_dependency_key>
    owners_for(const fp::FpScope& scope, const foliage::layer& layer, membership_rect rectangle,
               const foliage_owner_queries* queries = nullptr) const override;
    /// The rectangle that finds each placement in every layer, and each owner in one layer.
    [[nodiscard]] std::vector<foliage_owner_bounds> placement_bounds() const;
    [[nodiscard]] std::vector<foliage_owner_bounds> owner_bounds(std::string_view layer) const;
    [[nodiscard]] std::uint64_t rule_checks() const noexcept { return rule_checks_; }
    [[nodiscard]] std::size_t placement_rows() const noexcept override { return placements_.size(); }
    [[nodiscard]] std::size_t max_layer_owner_rows() const noexcept override;
    [[nodiscard]] std::optional<space_scope> seat_for(const fp::FpScope& scope, const foliage::layer& layer,
                                                      scene_dependency_key owner,
                                                      space_query_limits limits) const override;
    /// A layer of format 9 has all its masks and supports.
    [[nodiscard]] const foliage::layer* described(const foliage::layer& layer,
                                                  const foliage_owner_queries&) const override {
        return &layer;
    }
    [[nodiscard]] std::optional<std::size_t> mask_candidates(std::string_view layer,
                                                             foliage_bounds rectangle) const override;
    [[nodiscard]] std::optional<std::size_t> placement_candidates(foliage_bounds rectangle) const override;

    /// Visits what meets a rectangle one after the other, each with its place in its list.
    template <typename Visit> void visit_placements(foliage_bounds rectangle, const Visit& visit) const {
        for (std::size_t at = 0; at < placements_.size(); ++at)
            if (placement_index_.bounds()[at].meets(rectangle))
                visit(at, placements_[at]);
    }
    template <typename Visit>
    void visit_owners(std::string_view layer, foliage_bounds rectangle, const Visit& visit) const {
        const auto found = layers_.find(layer);
        if (found == layers_.end())
            return;
        const auto& [owners, index, masks, supports] = found->second;
        for (std::size_t at = 0; at < owners.size(); ++at)
            if (index.bounds()[at].meets(rectangle))
                visit(at, owners[at]);
    }
    template <typename Visit> void visit_floors(foliage_bounds rectangle, const Visit& visit) const {
        for (std::size_t at = 0; at < floors_.size(); ++at)
            if (floor_index_.bounds()[at].meets(rectangle))
                visit(floors_[at], floor_pose(floors_[at].id));
    }
    /// Visits every owner whose seat the capture knows.
    template <typename Visit> void visit_seated(const Visit& visit) const {
        for (const auto& [owner, pose] : exceptions_)
            visit(owner);
    }
    [[nodiscard]] std::span<const scene_dependency_key> owners_of(std::string_view layer) const noexcept;
    /// What the masks and the seat of an owner need, or null when nothing in the layer names it.
    [[nodiscard]] const foliage_owner_support* support_of(std::string_view layer,
                                                          scene_dependency_key owner) const noexcept;

    [[nodiscard]] const effective_transform* floor_pose(std::string_view id) const noexcept;

  private:
    friend class scene_foliage_capture;
    friend class scene_foliage_kernel;

    struct layer_index {
        std::vector<scene_dependency_key> owners;
        scene_foliage_index owner_index;
        scene_foliage_index mask_index;
        std::map<scene_dependency_key, foliage_owner_support, scene_key_less> supports;
    };

    std::uint64_t rule_checks_{};
    std::vector<foliage_floor> floors_;
    std::map<std::string_view, effective_transform, ordinal_less> poses_;
    scene_foliage_index floor_index_;
    std::vector<scene_dependency_key> placements_;
    scene_foliage_index placement_index_;
    std::map<std::string_view, layer_index, ordinal_less> layers_;
    std::map<scene_dependency_key, effective_transform, scene_key_less> exceptions_;
};

/// The box of the cells of a floor, where the floor really stands.
[[nodiscard]] foliage_bounds foliage_floor_box(const fp::FpScope& scope, const ground_frame& frame, lattice_rect cells,
                                               const effective_transform& pose);
/// The ground around the seat of an owner.
[[nodiscard]] space_scope foliage_seat(const fp::FpScope& scope, const effective_transform& pose,
                                       space_query_limits limits);
[[nodiscard]] foliage_bounds foliage_proxy(const fp::FpScope& scope, const effective_transform& pose,
                                           foliage::rect footprint, std::optional<float> door);
[[nodiscard]] foliage_bounds foliage_chunk_bounds(const fp::FpScope& scope, const foliage::layer& layer,
                                                  foliage::coord chunk);
[[nodiscard]] membership_frame foliage_frame(float x, float z) noexcept;
[[nodiscard]] float foliage_outward(double value, bool lower);
[[nodiscard]] space_scope foliage_scope(foliage_bounds bounds, space_query_limits limits);

} // namespace khaoz::worlddata::map
