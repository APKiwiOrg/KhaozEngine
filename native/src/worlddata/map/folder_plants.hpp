#pragma once

#include "scene_plants.hpp"

namespace khaoz::worlddata::map {

class folder_scene_loads;

/// What plants make room for in a map folder, for one window. It reads the squares that a question needs.
class folder_plants final : public scene_plants {
  public:
    /// Outlives this.
    explicit folder_plants(folder_scene_loads& loads) noexcept : loads_(loads) {}

    [[nodiscard]] foliage_floor_window floors_for(const fp::FpScope& scope, const foliage::layer& layer,
                                                  foliage::coord chunk) const override;
    [[nodiscard]] std::vector<scene_dependency_key>
    owners_for(const fp::FpScope& scope, const foliage::layer& layer, membership_rect rectangle,
               const foliage_owner_queries* queries = nullptr) const override;
    [[nodiscard]] std::optional<space_scope> seat_for(const fp::FpScope& scope, const foliage::layer& layer,
                                                      scene_dependency_key owner,
                                                      space_query_limits limits) const override;
    [[nodiscard]] const foliage::layer* described(const foliage::layer& layer,
                                                  const foliage_owner_queries& queries) const override;
    [[nodiscard]] std::size_t placement_rows() const noexcept override { return 0; }
    [[nodiscard]] std::size_t max_layer_owner_rows() const noexcept override { return 0; }
    [[nodiscard]] std::optional<std::size_t> mask_candidates(std::string_view, foliage_bounds) const override {
        return std::nullopt;
    }
    [[nodiscard]] std::optional<std::size_t> placement_candidates(foliage_bounds) const override {
        return std::nullopt;
    }

  private:
    folder_scene_loads& loads_;
};

} // namespace khaoz::worlddata::map
