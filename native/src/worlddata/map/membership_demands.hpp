#pragma once

#include "ground_shape.hpp"
#include "space_effective_view.hpp"
#include "space_refusal.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <span>
#include <vector>

namespace khaoz::worlddata::map {

enum class membership_prepare_status : std::uint8_t {
    complete,
    invalid,
    capacity_exceeded,
    not_representable,
    pose_not_built
};

struct membership_prepare_failure {
    membership_prepare_status status;
    std::optional<space_refusal> reason;
};

struct membership_cell_demand {
    std::size_t read;
    std::int32_t slot;

    auto operator<=>(const membership_cell_demand&) const noexcept = default;

    [[nodiscard]] bool valid_for(const map_effective_view& view) const noexcept {
        return read < view.reads.size() && slot >= 0 && slot < 4096;
    }
};

struct membership_bound_demand {
    const topology_record* footprint;
    std::array<std::vector<membership_cell_demand>, 2> cells;
};

struct membership_patch_demand {
    cell_mask cells;
    bool used = false;
};

struct membership_demands {
    std::vector<membership_patch_demand> patches;
    std::vector<membership_bound_demand> bounds;
    std::size_t cells = 0;
    std::size_t associations = 0;
};

using membership_demand_result = std::variant<membership_demands, membership_prepare_failure>;

[[nodiscard]] membership_demand_result plan_membership_demands(const map_effective_view& view,
                                                               std::span<const topology_record* const> records,
                                                               std::size_t byte_limit);

} // namespace khaoz::worlddata::map
