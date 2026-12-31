#pragma once

#include "effective_seats.hpp"
#include "scene_acquisition_admission.hpp"

#include <cstdint>
#include <map>
#include <set>
#include <span>
#include <string_view>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

class scoped_scene;

enum class placement_route : std::uint8_t { ordinary, cluster, animated };

struct placement_layer_routing {
    std::string_view id;
    std::span<const std::string_view> assets;
    std::size_t lods;
    bool clustered;
    /// Above zero the merged mesh of a cell is welded in world space, for which its members need a place in floats.
    float weld_cell = 0;
};

struct placement_routing_policy {
    std::span<const placement_layer_routing> layers;
    std::span<const std::string_view> animated;
    /// Stands in the stamps for all that the caller knows of the policy, such as its distances.
    std::string_view digest{};
};

struct checked_placement_policy {
    std::map<std::string_view, const placement_layer_routing*, std::less<>> layers;
    std::set<std::string_view, std::less<>> animated;
};

struct routed_placement {
    const effective_resolved_placement* placement;
    const placement_layer_routing* layer;
    placement_route route;
    bool roof;
};

inline constexpr std::size_t routed_placement_bytes = 24;
static_assert(sizeof(routed_placement) <= routed_placement_bytes);

[[nodiscard]] std::variant<checked_placement_policy, refusal>
check_placement_policy(const scoped_scene& scene, placement_routing_policy policy,
                       scene_acquisition_admission::workspace* memory);

[[nodiscard]] std::variant<std::vector<routed_placement>, refusal>
route_checked_placements(const scoped_scene& scene, const checked_placement_policy& policy,
                         scene_acquisition_admission::workspace* memory);

/// Rows borrow from the scene and policy and retain scene placement order.
[[nodiscard]] std::variant<std::vector<routed_placement>, refusal>
route_placements(const scoped_scene& scene, placement_routing_policy policy,
                 scene_acquisition_admission::workspace* memory = nullptr);

} // namespace khaoz::worlddata::map
