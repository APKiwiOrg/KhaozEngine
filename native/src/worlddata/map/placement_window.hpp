#pragma once

#include "map_text.hpp"
#include "placement_cell_scene.hpp"
#include "placement_render_rows.hpp"
#include "placement_roofs.hpp"

#include <memory>
#include <optional>
#include <set>
#include <string>
#include <vector>

namespace khaoz::worlddata::map {

struct placement_window_cell {
    std::shared_ptr<const scene_acquisition_admission::retention> ownership;
    placement_cell_key key;
    placement_domain domain;
    std::size_t first;
    std::size_t count;
    std::string stamp;
    std::shared_ptr<const scoped_scene> scene;
    std::optional<placement_roof_product> roofs;
};

struct placement_window {
    std::shared_ptr<const scene_acquisition_admission::retention> ownership;
    std::shared_ptr<const scoped_scene> scene;
    std::set<std::string, ordinal_less> layer_ids;
    std::optional<placement_roof_product> roofs;
    std::vector<placement_render_row> rows;
    std::vector<placement_window_cell> cells;
};

struct placement_window_result {
    scoped_scene_status status = scoped_scene_status::invalid;
    std::unique_ptr<const placement_window> product;
    std::optional<refusal> detail;
    std::optional<refusal> capacity;
};

[[nodiscard]] placement_window_result prepare_placement_window(const open_map& document,
                                                               const scene_acquisition_result& window,
                                                               placement_routing_policy policy,
                                                               scene_acquisition_admission* shared = nullptr) noexcept;

} // namespace khaoz::worlddata::map
