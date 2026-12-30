#pragma once

#include "membership_demands.hpp"
#include "membership_polygon.hpp"
#include "resource_pose.hpp"

#include <cstddef>
#include <limits>
#include <optional>
#include <span>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

inline constexpr std::size_t max_prism_pieces = 65'536;
inline constexpr std::size_t max_prism_vertices = 262'144;

[[nodiscard]] std::optional<refusal> prism_payload_refusal(std::string_view id, const prism_domain& prism) noexcept;
[[nodiscard]] std::size_t prism_vertex_count(const water_domain& domain) noexcept;
/// The released preflight of a prism's domain. It takes no memory, so no byte allowance can come before its answer.
[[nodiscard]] std::optional<membership_prepare_failure>
check_prism_domain(const fp::FpScope& scope, const water_domain& domain, const resource_pose* pose = nullptr);

/// For each storey id that a prism names, the first storey of the building with it. A building can hold far more
/// storeys than the window has prisms.
class membership_prism_storeys {
  public:
    membership_prism_storeys(const map_effective_view& view, std::span<const topology_record* const> records,
                             std::size_t prisms);
    [[nodiscard]] const space_storey* find(std::string_view id) const noexcept;
    [[nodiscard]] bool fits(const map_effective_view& view, const prism_domain& prism) const noexcept;

  private:
    struct named_storey {
        std::string_view id;
        const space_storey* first = nullptr;
    };
    std::vector<named_storey> rows_;
};

/// The rings of one prism. The polygons borrow the corners beside them.
struct membership_prism_rings {
    membership_prism_rings() = default;
    membership_prism_rings(membership_prism_rings&&) noexcept = default;
    membership_prism_rings& operator=(membership_prism_rings&&) noexcept = default;
    membership_prism_rings(const membership_prism_rings&) = delete;
    membership_prism_rings& operator=(const membership_prism_rings&) = delete;
    ~membership_prism_rings() = default;

    [[nodiscard]] bool contains(const fp::FpScope& scope, exact_xz point) const noexcept;
    [[nodiscard]] std::size_t bytes() const noexcept {
        return polygons.size() * membership_byte_sizes::polygon +
               vertices.size() * (membership_byte_sizes::exact_xz + membership_byte_sizes::polygon_edge);
    }

    std::vector<exact_xz> vertices;
    std::vector<membership_polygon_edge> edges;
    std::vector<membership_polygon> polygons;
};

using prism_polygon_result = std::variant<membership_prism_rings, membership_prepare_failure>;

[[nodiscard]] prism_polygon_result prepare_prism_rings(const fp::FpScope& scope, const water_domain& domain,
                                                       std::size_t byte_limit, bool cold_checks = false,
                                                       const resource_pose* pose = nullptr,
                                                       membership_byte_refusal* byte_refusal = nullptr);

using prism_height_pair = std::pair<exact_value, exact_value>;
[[nodiscard]] lattice_result<prism_height_pair>
placed_prism_heights(const fp::FpScope& scope, const prism_domain& prism, const resource_pose* pose) noexcept;

} // namespace khaoz::worlddata::map
