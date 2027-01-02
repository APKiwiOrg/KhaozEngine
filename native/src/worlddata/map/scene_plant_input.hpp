#pragma once

#include "scene_foliage_kernel.hpp"
#include "scene_plant_chunk.hpp"

#include <array>

namespace khaoz::worlddata::map {

struct plant_chunk_request {
    foliage::coord key;
    plant_limits limits;
    std::optional<plant_rect> clip{};
    scene_acquisition_admission* admission = nullptr;
};

[[nodiscard]] bool valid_scene_plant_limits(const scene_plant_limits& limits) noexcept;
[[nodiscard]] scene_plant_batch scan_scene_plant_chunk(const fp::FpScope& scope, const scene_foliage_kernel& kernel,
                                                       const foliage::layer& layer, plant_chunk_request request,
                                                       plant_retention& retention, plant_work& work,
                                                       plant_clearance_work& clearance_work);

class scene_plant_input {
  public:
    explicit scene_plant_input(const scene_foliage_kernel& kernel, const map_effective_view* source = nullptr) noexcept
        : kernel_(kernel), source_(source) {}

    [[nodiscard]] plant_failure prepare(const fp::FpScope& scope, plant_chunk_view& chunk, plant_work& work);
    [[nodiscard]] const asset_graph& assets() const noexcept;

  private:
    const scene_foliage_kernel& kernel_;
    const map_effective_view* source_;
    std::shared_ptr<const scoped_acquisition> acquired_;
    map_effective_view view_{};
    std::vector<foliage_paint_target> paint_;
    std::vector<plant_paint_region> regions_;
    std::array<std::string_view, 1> declared_{};
};

} // namespace khaoz::worlddata::map
