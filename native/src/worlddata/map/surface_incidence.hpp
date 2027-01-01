#pragma once

#include "floor_places.hpp"
#include "resident_records.hpp"

#include <cstddef>
#include <cstdint>
#include <functional>
#include <vector>

namespace khaoz::worlddata::map {

struct space_scope;

/// What a file may cost here. C# has no limit, so a file above it is refused by native code only.
struct incidence_limits {
    /// One for a node of the tree, more for the exact tests that take longer. All of it is about a second.
    std::int64_t work = 67'108'864;
    std::int64_t rows = 1'048'576;
    /// Hears how many bytes more a list will take, before it takes them. It may throw.
    std::function<void(std::uint64_t)> before_growth{};
};

/// For each patch the places of the records on other patches whose shape touches it, as MapSurfaceIncidence lists
/// them: by the key of the anchor, then by name. Without the places of the floors each one stands as its lattice says,
/// which is what the files of format 9 hold. Throws a refusal or not_exact.
[[nodiscard]] std::vector<std::vector<std::uint32_t>>
incident_rows(const resident_records& records, const incidence_limits& limits = {}, const floor_places& places = {});

/// Whether a window over the floors of one place lies over a patch. It is a cell wider, as the search for patches is.
/// Throws a refusal or not_exact.
[[nodiscard]] bool window_meets(const space_scope& scope, std::uint32_t place, const surface_patch& patch,
                                const ground_frame& frame, const floor_places& places);

} // namespace khaoz::worlddata::map
