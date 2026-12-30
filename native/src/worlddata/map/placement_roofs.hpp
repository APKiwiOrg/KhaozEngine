#pragma once

#include "scene_acquisition.hpp"

#include <memory>
#include <optional>
#include <span>
#include <string_view>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

struct placement_roof_product {
    std::shared_ptr<const scene_acquisition_admission::retention> ownership;
    std::shared_ptr<const scoped_scene> scene;
    std::unique_ptr<const map_effective_view> view;
    roof_evaluation_buffer evaluation;
    std::vector<std::string_view> ids;
    std::vector<std::size_t> ordered_ids;
    roof_preparation_counts counts;

    [[nodiscard]] std::optional<std::size_t> index(std::string_view placement) const noexcept;
};

[[nodiscard]] std::variant<placement_roof_product, roof_prepare_result>
prepare_placement_roofs(const scene_acquisition_result& scene, roof_scene_limits limits, bool complete_policy,
                        scene_acquisition_admission* shared = nullptr) noexcept;

} // namespace khaoz::worlddata::map
