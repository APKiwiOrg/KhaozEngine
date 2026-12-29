#pragma once

#include "support_selection.hpp"

#include "map_text.hpp"

#include <cstddef>
#include <map>
#include <optional>
#include <span>

namespace khaoz::worlddata::map {

using reachable_support = std::map<std::string_view, std::optional<record_ref>, ordinal_less>;

/// What a reach looked at, by which a test tells kept answers from repeated ones.
struct support_reach_work {
    std::size_t segments = 0;
    std::size_t openings = 0;
};

[[nodiscard]] std::string_view support_owner(const membership_cold_view& view, record_ref target);
[[nodiscard]] reachable_support support_reachable(const fp::FpScope& fp, const membership_cold_view& view,
                                                  std::string_view owner,
                                                  std::span<const topology_record* const> footprints, exact_xz point,
                                                  support_reach_work* work = nullptr);
[[nodiscard]] bool one_support_seam_owner(const fp::FpScope& fp, const membership_cold_view& view,
                                          std::span<const support_candidate> highest, exact_xz point);

} // namespace khaoz::worlddata::map
