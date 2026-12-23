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

/// The copy needs neither the plan nor the result. Its places are exact only while no list is longer than 2^32 - 1.
[[nodiscard]] owned_clearance_result materialize_clearance_result(const clearance_plan& plan,
                                                                  const clearance_result& result);

} // namespace khaoz::worlddata::tiles
