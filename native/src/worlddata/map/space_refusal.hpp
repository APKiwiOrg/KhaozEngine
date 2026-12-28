#pragma once

#include "space_effective_view.hpp"

#include <cstdint>
#include <optional>
#include <string_view>

namespace khaoz::worlddata::map {

enum class membership_status : std::uint8_t {
    resolved,
    outside,
    missing_geometry,
    ambiguous,
    capacity_exceeded,
    not_representable,
    invalid,
    context_unprepared,
};

enum class space_refinement_status : std::uint8_t {
    complete,
    capacity_exceeded,
    not_representable,
    invalid,
    missing_geometry,
};

struct space_refusal {
    explicit space_refusal(refusal_reason reason) noexcept : detail(reason) {}

    refusal detail;
    std::optional<surface_patch_status> patch_status;
    std::optional<std::string_view> space_id;
    std::optional<std::string_view> related_record_id;
    std::optional<std::string_view> expected_record_type;
    std::optional<space_refinement_status> refinement_status;
    bool arithmetic_cause = false;
};

[[nodiscard]] inline bool allocation_failed(const std::optional<space_refusal>& failure) noexcept {
    return failure && failure->detail.reason == refusal_reason::out_of_memory;
}

[[nodiscard]] bool geometry_invalid(const space_refusal& error) noexcept;
[[nodiscard]] bool geometry_missing(const space_refusal& error) noexcept;
[[nodiscard]] membership_status project_membership_refusal(const space_refusal& error) noexcept;

} // namespace khaoz::worlddata::map
