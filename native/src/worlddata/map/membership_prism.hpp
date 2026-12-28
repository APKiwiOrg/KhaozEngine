#pragma once

#include "membership_demands.hpp"
#include "membership_polygon.hpp"
#include "resource_pose.hpp"

#include <cstddef>
#include <limits>
#include <optional>
#include <span>
#include <vector>

namespace khaoz::worlddata::map {

inline constexpr std::size_t max_prism_pieces = 65'536;
inline constexpr std::size_t max_prism_vertices = 262'144;

[[nodiscard]] std::size_t prism_vertex_count(const water_domain& domain) noexcept;
/// The released preflight of a prism's domain. It takes no memory, so no byte allowance can come before its answer.
[[nodiscard]] std::optional<membership_prepare_failure>
check_prism_domain(const fp::FpScope& scope, const water_domain& domain, const resource_pose* pose = nullptr);
/// The storeys of a building by id, the first of equal ids in front.
[[nodiscard]] std::vector<const space_storey*> order_storeys(const map_effective_view& view);
[[nodiscard]] bool prism_has_storey(const map_effective_view& view, std::span<const space_storey* const> by_id,
                                    const prism_domain& prism) noexcept;

struct membership_ring_storage {
    std::vector<exact_xz> vertices;
    std::vector<membership_polygon_edge> edges;
    std::vector<std::byte> coefficients;
    membership_polygon polygon;
};

using prism_polygon_result = std::variant<std::vector<membership_ring_storage>, membership_prepare_failure>;

[[nodiscard]] prism_polygon_result prepare_prism_rings(const fp::FpScope& scope, const water_domain& domain,
                                                       std::size_t byte_limit, bool cold_checks = false,
                                                       const resource_pose* pose = nullptr,
                                                       membership_byte_refusal* byte_refusal = nullptr);

using prism_height_pair = std::pair<exact_value, exact_value>;
[[nodiscard]] lattice_result<prism_height_pair>
placed_prism_heights(const fp::FpScope& scope, const prism_domain& prism, const resource_pose* pose) noexcept;

} // namespace khaoz::worlddata::map
