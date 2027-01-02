#pragma once

#include "worlddata/map/scene_demand.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <memory>
#include <span>
#include <string>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {
class effective_product;
struct effective_enumeration;
class open_map;
struct scene_acquisition_limits;
struct scene_acquisition_result;
class scene_generation;
class scoped_scene;
} // namespace khaoz::worlddata::map

namespace map_window_oracle {

using namespace khaoz::worlddata::map;

struct window_case {
    std::string_view map;
    unsigned seed;
    scene_scope scope;
    bool needs_plant_at_origin{};
    bool report_plant_partitions{};
    std::span<const std::string_view> expected_records{};
    bool allow_unread_wall{};
};

using acquisition = scene_acquisition_result (*)(const open_map&, const std::shared_ptr<const scene_generation>&,
                                                 const scene_scope&);

[[nodiscard]] scene_acquisition_result
narrow_scene(const open_map& map, const std::shared_ptr<const scene_generation>& source, const scene_scope& scope);
[[nodiscard]] scene_acquisition_result
whole_scene(const open_map& map, const std::shared_ptr<const scene_generation>& source, const scene_scope& scope);

[[nodiscard]] std::shared_ptr<const effective_enumeration>
whole_layout(const std::shared_ptr<const scene_generation>& source);
[[nodiscard]] space_query_limits whole_query();
[[nodiscard]] scene_acquisition_limits whole_limits();
[[nodiscard]] std::shared_ptr<const effective_product>
whole_product(const std::shared_ptr<const scene_generation>& source, const space_query_limits& limits, bool composed);

[[nodiscard]] scene_acquisition_result whole_view(const std::shared_ptr<const scene_generation>& source,
                                                  std::shared_ptr<const effective_product> product, space_scope query);

[[nodiscard]] scene_box window_with_rim(const map_effective_view& view);

enum class outcome : std::uint8_t { equal, narrow_limit, difference, rim_only, paint_outside, whole_refusal };

inline constexpr double maximum_position_roundoff = 0.0001;
inline constexpr double maximum_height_roundoff = 0.001;

struct paint_roundoff {
    double position{};
    double height{};
};

struct outside_paint_pieces {
    std::size_t cut{};
    std::size_t touch{};
    std::size_t held_without_triangles{};
    std::size_t unpacked{};
    std::size_t separated{};
    std::size_t rounded_plain{};
    paint_roundoff used{};
};

struct terrain_cut_count {
    bool measured{};
    std::size_t narrow_triangles{};
    std::size_t whole_triangles{};
    std::size_t narrow_soft_patches{};
    std::size_t whole_soft_patches{};
    double area_roundoff{};
};

enum class compared_kind : std::uint8_t {
    rooms,
    roofs,
    walls,
    links,
    plants,
    seats,
    lights,
    markers,
    water_bodies,
    still_paint,
    moved_paint,
    hidden_roofs,
    roofs_hidden_from_beside,
    drawn_roof_cells,
    triangles,
    count
};

struct compared_content {
    std::array<std::size_t, static_cast<std::size_t>(compared_kind::count)> rows{};

    std::size_t& operator[](compared_kind kind) { return rows[static_cast<std::size_t>(kind)]; }
    std::size_t operator[](compared_kind kind) const { return rows[static_cast<std::size_t>(kind)]; }
};

struct comparison {
    outcome result;
    std::string description;
    outside_paint_pieces paint{};
    std::string whole_problem{};
    terrain_cut_count cut{};
    compared_content compared{};
    std::string unread_wall{};
    bool unread_wall_at_other_floor{};
    bool narrow_reference_corrupt{};
    std::string visible_roofs{};
    std::string undrawn_roof_cells{};
};

struct acquisition_methods {
    acquisition narrow;
    acquisition whole;
};

[[nodiscard]] comparison compare_window(const open_map& map, const std::shared_ptr<const scene_generation>& source,
                                        const window_case& window, acquisition_methods methods);

} // namespace map_window_oracle
