#pragma once

#include "khaoz/khaoz_tiles.h"

#include <cstdint>
#include <vector>

namespace khaoz::worlddata::tiles {

struct clearance_plan;
struct clearance_result;

/// A finished check in the records of the C interface, with its own copy of every text. A failure leaves all lists
/// empty.
struct owned_clearance_result {
    std::vector<khaoz_tiles_clearance_issue> issues;
    std::vector<khaoz_tiles_text_range> tags;
    std::vector<std::uint8_t> text_utf16le;
    khaoz_tiles_clearance_failure failure{};
};

/// The lengths of the three lists.
struct clearance_sizes {
    std::uint64_t issues = 0, tags = 0, text_bytes = 0;
    bool operator==(const clearance_sizes&) const = default;

    /// Whether the 32-bit counts and places of the records can describe them.
    [[nodiscard]] bool fit_records() const noexcept;
};

/// What materialize_clearance_result would store, measured by the same pass and without storing any of it.
[[nodiscard]] clearance_sizes measure_clearance_result(const clearance_plan& plan, const clearance_result& result);

/// The copy needs neither the plan nor the result. Its places are exact only for sizes that fit the records.
[[nodiscard]] owned_clearance_result materialize_clearance_result(const clearance_plan& plan,
                                                                  const clearance_result& result);

} // namespace khaoz::worlddata::tiles
