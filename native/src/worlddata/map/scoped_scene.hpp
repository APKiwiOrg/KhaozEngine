#pragma once

#include "effective_product.hpp"
#include "scene_demand.hpp"
#include "space_effective_view.hpp"

#include <memory>
#include <vector>

namespace khaoz::worlddata::map {

class scene_generation;
struct scene_foliage_result;

struct scene_acquisition_limits {
    scene_demand_limits demand;
    std::int32_t patch_scopes = 256;
    std::int32_t prepared_faces = 262'144;
    std::optional<std::int32_t> paint_targets{};
};

/// Retains the product and the main view, and indexes their combined geometry without moving payloads.
class scoped_scene {
  public:
    scoped_scene(std::shared_ptr<const scene_generation> generation, std::shared_ptr<const effective_product> product,
                 std::shared_ptr<const scoped_acquisition> view, std::shared_ptr<const scene_foliage_result> foliage,
                 const scene_acquisition_limits& limits);

    [[nodiscard]] const scene_generation& generation() const noexcept { return *generation_; }
    [[nodiscard]] std::shared_ptr<const scene_generation> generation_owner() const noexcept { return generation_; }
    [[nodiscard]] const effective_product& product() const noexcept { return *product_; }
    [[nodiscard]] std::shared_ptr<const effective_product> product_owner() const noexcept { return product_; }
    [[nodiscard]] std::shared_ptr<const scene_foliage_result> foliage_owner() const noexcept { return foliage_; }
    [[nodiscard]] const scoped_acquisition& acquisition() const noexcept { return *acquisition_; }
    [[nodiscard]] map_effective_view surface_view() const noexcept {
        return product_->bind_building_intent(acquisition_->view());
    }
    [[nodiscard]] const scene_foliage_result* foliage() const noexcept { return foliage_.get(); }
    [[nodiscard]] std::span<const effective_surface* const> surfaces() const noexcept { return surfaces_; }
    [[nodiscard]] std::span<const effective_patch_input> patches() const noexcept { return patches_; }
    [[nodiscard]] const scene_acquisition_limits& limits() const noexcept { return limits_; }

  private:
    std::shared_ptr<const scene_generation> generation_;
    std::shared_ptr<const effective_product> product_;
    std::shared_ptr<const scoped_acquisition> acquisition_;
    std::shared_ptr<const scene_foliage_result> foliage_;
    scene_acquisition_limits limits_;
    std::vector<const effective_surface*> surfaces_;
    std::vector<effective_patch_input> patches_;
};

} // namespace khaoz::worlddata::map
