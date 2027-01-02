#pragma once

#include "refusal.hpp"

#include <cstddef>
#include <cstdint>
#include <limits>
#include <memory>

namespace khaoz::worlddata::map {

class folder_budget;
struct effective_source_input;

namespace check {

struct room_findings {
    /// The rooms with an outline of their own that are right.
    std::uint64_t right = 0;
    /// Those in groups for which the check reached a limit. Nobody knows whether they are right.
    std::uint64_t not_checked = 0;
    /// Why the first wrong room is refused, with its name and the one of its parent or of the room that it overlaps.
    std::shared_ptr<const refusal> wrong{};
    /// The things that the check looked at, so that a test can tell how its cost grows.
    std::uint64_t steps = 0;
};

/// The same check that the editor runs after a change: each room lies inside of its parent, and no two rooms share a
/// place. It takes the rooms in groups that touch, so the limits of the check hold for a group and not for a map. The
/// converter calls it, and whatever saves a map in format 10 has to call it too.
[[nodiscard]] room_findings check_rooms(const effective_source_input& map, folder_budget& budget,
                                        std::size_t most_bytes = std::size_t{1} << 30U);

} // namespace check
} // namespace khaoz::worlddata::map
