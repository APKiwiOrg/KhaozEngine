#pragma once

#include "space_refusal.hpp"

#include <cstddef>
#include <cstdint>
#include <exception>
#include <optional>
#include <string_view>

namespace khaoz::worlddata::map {

inline constexpr std::size_t max_membership_parts = 4096;
inline constexpr std::int64_t max_membership_rooms = 256;
inline constexpr std::string_view membership_rooms_budget = "MaxMembershipRooms";
inline constexpr std::string_view membership_parts_budget = "MaxMembershipParts";
inline constexpr std::int64_t max_membership_cell_tests = 8'388'608;
inline constexpr std::string_view membership_cell_tests_budget = "MaxMembershipCellTests";

struct membership_count_refusal {
    std::string_view budget;
    std::int64_t actual;
    std::int64_t limit;

    [[nodiscard]] space_refusal finding() const noexcept {
        space_refusal result{refusal_reason::work_capacity_exceeded};
        result.detail.budget(budget).actual_count(actual).limit(limit);
        return result;
    }
};

struct membership_work_stopped final : std::exception {
    explicit membership_work_stopped(membership_count_refusal refusal) noexcept : count(refusal) {}
    [[nodiscard]] const char* what() const noexcept override { return "membership work capacity exceeded"; }
    membership_count_refusal count;
};

inline void check_membership_part(std::size_t existing) {
    if (existing >= max_membership_parts)
        throw membership_work_stopped{
            {membership_parts_budget, static_cast<std::int64_t>(existing) + 1, max_membership_parts}};
}

[[nodiscard]] inline std::optional<membership_count_refusal>
charge_membership_cell_test(std::int64_t& tested) noexcept {
    if (++tested > max_membership_cell_tests)
        return membership_count_refusal{membership_cell_tests_budget, tested, max_membership_cell_tests};
    return std::nullopt;
}

struct membership_prism_counts {
    std::size_t records;
    std::size_t corners;
};

[[nodiscard]] inline std::optional<membership_count_refusal>
membership_prism_refusal(membership_prism_counts work, const space_query_limits& limits) noexcept {
    const auto count = static_cast<std::int64_t>(work.records);
    const auto vertices = static_cast<std::int64_t>(work.corners);
    if (count > max_membership_rooms)
        return membership_count_refusal{membership_rooms_budget, count, max_membership_rooms};
    if (vertices > limits.inspected_faces)
        return membership_count_refusal{"MaxInspectedFaces", vertices, limits.inspected_faces};
    return std::nullopt;
}

} // namespace khaoz::worlddata::map
