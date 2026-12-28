#pragma once

#include "scene_foliage_kernel.hpp"

namespace khaoz::worlddata::map {

class scene_plant_input {
  public:
    explicit scene_plant_input(const scene_foliage_kernel& kernel) noexcept : kernel_(kernel) {}

    [[nodiscard]] plant_failure prepare(const fp::FpScope& scope, plant_chunk_view& chunk, plant_work& work);
    [[nodiscard]] const asset_graph& assets() const noexcept;

  private:
    const scene_foliage_kernel& kernel_;
    std::shared_ptr<const scoped_acquisition> acquired_;
    map_effective_view view_{};
    std::vector<foliage_paint_target> paint_;
    std::vector<plant_paint_region> regions_;
    std::vector<std::string_view> declared_;
};

} // namespace khaoz::worlddata::map
