#pragma once

#include "membership_cold_input.hpp"
#include "membership_occupied.hpp"

#include <array>
#include <vector>

namespace khaoz::worlddata::map {

/// An occupied part under construction with the bounds its heights came from.
struct membership_cold_fact {
    membership_occupied_part part;
    std::array<membership_context_bound, 2> faces;
};

/// The workspace of one worker. A question reuses it, so a warm one takes no memory over a shared context.
struct membership_cold_scratch {
    membership_cold_plan plan;
    membership_face_tally tally;
    membership_point_work work{0, 0, true};
    std::vector<membership_cold_fact> facts;
    std::vector<const topology_record*> lineage;
    std::vector<const topology_record*> aliases;
    std::vector<std::size_t> targets;
    std::vector<const membership_part*> cuts;
    membership_cold_observation discarded;
};

} // namespace khaoz::worlddata::map
