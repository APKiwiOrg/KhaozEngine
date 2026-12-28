#pragma once

#include "membership_demands.hpp"
#include "membership_polygon.hpp"

#include <cstddef>
#include <optional>
#include <span>
#include <vector>

namespace khaoz::worlddata::map {

[[nodiscard]] std::size_t prism_vertex_count(const water_domain& domain) noexcept;
[[nodiscard]] std::optional<membership_prepare_failure> check_prism_domain(const fp::FpScope& scope,
                                                                           const water_domain& domain);
[[nodiscard]] bool prism_has_storey(const map_effective_view& view, const prism_domain& prism) noexcept;

struct membership_ring_storage {
    std::vector<exact_xz> vertices;
    std::vector<membership_polygon_edge> edges;
    std::vector<std::byte> coefficients;
    membership_polygon polygon;
};

using prism_polygon_result = std::variant<std::vector<membership_ring_storage>, membership_prepare_failure>;

[[nodiscard]] prism_polygon_result prepare_prism_rings(const fp::FpScope& scope, const water_domain& domain,
                                                       std::size_t byte_limit, bool cold_checks = false,
                                                       membership_byte_refusal* byte_refusal = nullptr);

} // namespace khaoz::worlddata::map
