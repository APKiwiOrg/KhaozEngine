#pragma once

#include "map_random_rows.hpp"

#include <cstdint>
#include <string_view>

namespace map_random {

struct ground_rectangle {
    int min_x;
    int min_z;
    int max_x;
    int max_z;
};

void cover_exterior(row& document, ground_rectangle bounds);
/// Gives each square a patch of its own, and beside it a strip of a second floor. Every patch has an outline of the
/// outdoor room.
void cover_every_square(row& document, ground_rectangle bounds);
/// Writes the digest of a floor after a change of its patches, as a save does.
void renew_digest(row& document, std::string_view floor);
[[nodiscard]] row ground_strip(const row& sample);

void sculpt_ground(row& document, bool corner);
void add_editable_floor(row& document);

/// What stands in the far patch beside the outdoor room.
enum class far_record : std::uint8_t {
    /// A chain on another surface.
    chain,
    /// A wall whose two chains stand in two other patches.
    wall,
};
/// Puts the outdoor room into a patch far away from the ground that names it.
void part_outdoors(row& document, far_record beside);
/// Lets every row name the outdoor room where part_outdoors has put it, and gives the surfaces their digests again.
void follow_outdoors(row& document);

} // namespace map_random
