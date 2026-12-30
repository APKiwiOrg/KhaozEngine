#pragma once

#include "resident_records.hpp"

#include <cstddef>
#include <cstdint>
#include <vector>

namespace khaoz::worlddata::map {

/// What a file may cost here. C# has no limit, so a file above it is refused by native code only.
struct incidence_limits {
    /// One for a node of the tree, more for the exact tests that take longer. All of it is about a second.
    std::int64_t work = 67'108'864;
    std::int64_t rows = 1'048'576;
};

/// For each patch the places of the records on other patches whose shape touches it, as MapSurfaceIncidence lists
/// them: by the key of the anchor, then by name. Throws a refusal or not_exact.
[[nodiscard]] std::vector<std::vector<std::uint32_t>> incident_rows(const resident_records& records,
                                                                    const incidence_limits& limits = {});

} // namespace khaoz::worlddata::map
