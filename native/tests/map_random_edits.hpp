#pragma once

#include <algorithm>
#include <array>
#include <cstdint>
#include <stdexcept>
#include <string>
#include <string_view>
#include <vector>

namespace map_random {

struct edit_subject {
    std::string_view kind;
    std::string id;
};

struct map_edit {
    std::string_view name;
    bool must_change = false;
    std::vector<edit_subject> subjects;
};

enum class edit_kind : std::uint8_t {
    move_beam,
    move_building,
    turn_building,
    rename_marker,
    remove_tower,
    replace_beam_model,
    replace_child,
    replace_placement_model,
    move_cover,
    move_chain,
    move_floor,
    move_ground_seat,
    unpack,
    retire_marker,
    retire_light,
    move_occupied,
    seat_west,
    seat_east,
    seat_south,
    seat_north,
    count
};

struct subject_spec {
    std::string_view kind;
    std::string_view id;
};

struct edit_definition {
    std::string_view name;
    bool must_change;
    subject_spec primary;
    subject_spec second{};
    subject_spec third{};
};

constexpr std::array edit_table{
    edit_definition{"move placement with map-floor support", false, {"Placement", "beam-stand"}},
    edit_definition{"move building", false, {"Prefab", {}}},
    edit_definition{"turn building", false, {"Prefab", {}}},
    edit_definition{"rename marker", false, {"Marker", "hearth"}},
    edit_definition{"remove building and retain names", true, {"Prefab", "tower"}},
    edit_definition{"replace model with map-floor support", true, {"Placement", "beam-stand"}},
    edit_definition{"replace child model", true, {"Prefab", {}}},
    edit_definition{"replace placement model", true, {"Placement", "post"}},
    edit_definition{"move water cover anchor by hand", false, {"WaterBody", "bath/pool-water"}},
    edit_definition{"move chain", false, {"Record", "village-cave-east-lower"}},
    edit_definition{"move map floor under model support", true, {"Surface", "cave-floor"}},
    edit_definition{"move ground-supported placement", false, {"Placement", "ground-item"}},
    edit_definition{"unpack building and take over attachments", true, {"Prefab", "b"}},
    edit_definition{"retire marker transfer", true, {"Marker", "b/entry"}},
    edit_definition{"retire light attachment and transfer", true, {"Light", "prefab/b/Light/deck%2Fglow-light%2Fglow"}},
    edit_definition{"move occupied building and its dependants",
                    false,
                    {"Prefab", "a"},
                    {"Placement", "crate"},
                    {"Marker", "hearth"}},
    edit_definition{"seat west of border", false, {"Prefab", "a"}, {"Placement", "crate"}, {"Marker", "hearth"}},
    edit_definition{"seat east of border", false, {"Prefab", "a"}, {"Placement", "crate"}, {"Marker", "hearth"}},
    edit_definition{"seat south of border", false, {"Prefab", "a"}, {"Placement", "crate"}, {"Marker", "hearth"}},
    edit_definition{"seat north of border", false, {"Prefab", "a"}, {"Placement", "crate"}, {"Marker", "hearth"}},
};

static_assert(edit_table.size() == static_cast<std::size_t>(edit_kind::count));
static_assert(std::ranges::all_of(edit_table, [](const edit_definition& edit) {
    return !edit.name.empty() && !edit.primary.kind.empty();
}));

inline map_edit describe(edit_kind kind, std::string_view selected = {}) {
    const auto& definition = edit_table.at(static_cast<std::size_t>(kind));
    const auto id = definition.primary.id.empty() ? selected : definition.primary.id;
    if (id.empty())
        throw std::logic_error("Missing subject for fixture edit " + std::string(definition.name));
    map_edit edit{definition.name, definition.must_change, {{definition.primary.kind, std::string(id)}}};
    for (const auto subject : {definition.second, definition.third})
        if (!subject.kind.empty())
            edit.subjects.push_back({subject.kind, std::string(subject.id)});
    return edit;
}

} // namespace map_random
