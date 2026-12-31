#pragma once

#include "foliage.hpp"
#include "plant_pose_geometry.hpp"
#include "scene_foliage_index.hpp"
#include "scene_owners.hpp"

#include <cstddef>
#include <cstdint>
#include <map>
#include <optional>
#include <span>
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

struct foliage_owner_support {
    std::vector<scene_dependency_key> dependencies;
    bool has_seat{};
};

struct foliage_owner_bounds {
    scene_dependency_key owner;
    foliage_bounds bounds;
};

struct foliage_owner_queries {
    foliage_query_progress placements;
    foliage_query_progress layer_owners;
};

class scene_foliage_capture;

class scene_foliage_metadata {
  public:
    [[nodiscard]] foliage_floor_window floors_for(const fp::FpScope& scope, const foliage::layer& layer,
                                                  foliage::coord chunk) const;
    [[nodiscard]] std::vector<scene_dependency_key> owners_for(const fp::FpScope& scope, const foliage::layer& layer,
                                                               membership_rect rectangle,
                                                               const foliage_owner_queries* queries = nullptr) const;
    /// The rectangle that finds each placement in every layer, and each owner in one layer.
    [[nodiscard]] std::vector<foliage_owner_bounds> placement_bounds() const;
    [[nodiscard]] std::vector<foliage_owner_bounds> owner_bounds(std::string_view layer) const;
    [[nodiscard]] std::uint64_t rule_checks() const noexcept { return rule_checks_; }
    [[nodiscard]] std::size_t placement_rows() const noexcept { return placements_.size(); }
    [[nodiscard]] std::size_t max_layer_owner_rows() const noexcept;
    [[nodiscard]] std::optional<space_scope> seat_for(const fp::FpScope& scope, const foliage::layer& layer,
                                                      scene_dependency_key owner, space_query_limits limits) const;
    [[nodiscard]] std::size_t mask_candidates(std::string_view layer, foliage_bounds rectangle) const;
    [[nodiscard]] std::size_t placement_candidates(foliage_bounds rectangle) const;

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

[[nodiscard]] foliage_bounds foliage_proxy(const fp::FpScope& scope, const effective_transform& pose,
                                           foliage::rect footprint, std::optional<float> door);
[[nodiscard]] foliage_bounds foliage_chunk_bounds(const fp::FpScope& scope, const foliage::layer& layer,
                                                  foliage::coord chunk);
[[nodiscard]] membership_frame foliage_frame(float x, float z) noexcept;
[[nodiscard]] float foliage_outward(double value, bool lower);
[[nodiscard]] space_scope foliage_scope(foliage_bounds bounds, space_query_limits limits);

} // namespace khaoz::worlddata::map
