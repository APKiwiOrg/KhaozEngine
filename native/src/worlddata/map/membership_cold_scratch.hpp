#pragma once

#include "membership_cold_input.hpp"
#include "membership_column_cuts.hpp"
#include "membership_occupied.hpp"
#include "space_links.hpp"

#include <array>
#include <string_view>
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
    membership_point_work work{0, 0, 0, true};
    std::vector<membership_cold_fact> facts;
    space_walk lineage;
    space_walk aliases;
    std::vector<std::string_view> ancestors;
    arrival_groups keys;
    std::vector<std::size_t> targets;
    arrival_groups target_groups;
    std::vector<std::size_t> spans;
    /// The indoor surfaces that the last column read, by which a test tells one read from one for each target.
    std::size_t span_reads = 0;
    membership_column_cuts column_cuts;
    membership_cold_observation discarded;
};

} // namespace khaoz::worlddata::map
