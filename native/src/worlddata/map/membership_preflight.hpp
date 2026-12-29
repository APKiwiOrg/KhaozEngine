#pragma once

#include "membership_demands.hpp"
#include "membership_space_index.hpp"
#include "membership_work_limit.hpp"

#include <cstddef>
#include <optional>
#include <span>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

struct membership_prepare_limits {
    std::size_t faces = 262144;
    std::size_t bytes = std::size_t{64} * 1024 * 1024;
    membership_byte_refusal* byte_refusal = nullptr;
};

struct membership_inventory {
    /// The acquired patches with physical ground, all of them checked. Zero when no record asks about a patch.
    std::size_t checked_patches = 0;
    std::size_t parts = 0;
    std::size_t footprints = 0;
    std::size_t portals = 0;
    std::size_t prism_vertices = 0;
    std::size_t prisms = 0;
    std::optional<membership_count_refusal> query_refusal;

    /// The checked ground of one read, made anew because a window can hold far more patches than its rooms touch.
    [[nodiscard]] std::optional<validated_ground> ground(const map_effective_view& view,
                                                         std::size_t read) const noexcept;
};

using membership_inventory_result = std::variant<membership_inventory, membership_prepare_failure>;

/// The counts that need no surface. A view above its room limit has nothing else.
[[nodiscard]] membership_inventory count_membership(const map_effective_view& view,
                                                    std::span<const topology_record* const> records) noexcept;
[[nodiscard]] membership_inventory_result measure_membership(const map_effective_view& view,
                                                             std::span<const topology_record* const> records,
                                                             const membership_space_index& spaces,
                                                             membership_inventory counted);

[[nodiscard]] std::optional<membership_prepare_failure>
preflight_membership(const fp::FpScope& scope, const map_effective_view& view,
                     std::span<const topology_record* const> records, const membership_space_index& spaces,
                     const membership_inventory& inventory, membership_prepare_limits workspace = {});

[[nodiscard]] std::optional<membership_prepare_failure>
preflight_membership_geometry(const fp::FpScope& scope, const map_effective_view& view,
                              std::span<const topology_record* const> records, const membership_space_index& spaces,
                              const membership_inventory& inventory, membership_prepare_limits workspace = {});

} // namespace khaoz::worlddata::map
