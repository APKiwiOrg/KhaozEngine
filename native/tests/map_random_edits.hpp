#pragma once

#include <algorithm>
#include <array>
#include <cstdint>
#include <stdexcept>
#include <string>
#include <string_view>
#include <vector>

namespace map_random {

inline constexpr unsigned digest_ground = 1U << 0U;
inline constexpr unsigned digest_solid = 1U << 1U;
inline constexpr unsigned digest_water = 1U << 2U;
inline constexpr unsigned digest_rooms = 1U << 3U;
inline constexpr unsigned digest_looks = 1U << 4U;
inline constexpr unsigned digest_plants = 1U << 5U;
inline constexpr unsigned digest_paint = 1U << 6U;
inline constexpr unsigned digest_lights = 1U << 7U;
inline constexpr unsigned digest_game = 1U << 8U;

struct digest_requirements {
    unsigned changed = 0;
    unsigned unchanged = 0;
    unsigned relocated = 0;
};

struct edit_subject {
    std::string_view kind;
    std::string id;
    digest_requirements digests;
};

struct map_edit {
    std::string_view name;
    bool must_change = false;
    std::vector<edit_subject> subjects;
    bool plant_edit = false;
    bool moves_plant_owner = false;
    bool changes_settings = false;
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
    floor_horizontal,
    floor_vertical,
    ground_edge,
    ground_corner,
    pool_move,
    pool_shape,
    pool_add,
    mask_add,
    mask_owner,
    mask_move,
    mask_support,
    clearance_change,
    roof_change,
    roof_add,
    roof_remove,
    lamp_add,
    lamp_move,
    lamp_owner,
    placement_add,
    placement_shape,
    placement_remove,
    annex_add,
    child_add,
    child_move,
    child_remove,
    annex_remove,
    count
};

struct subject_spec {
    std::string_view kind;
    std::string_view id;
    digest_requirements digests{};
};

struct edit_definition {
    std::string_view name;
    bool must_change;
    subject_spec primary;
    subject_spec second{};
    subject_spec third{};
    bool plant_edit = false;
    bool moves_plant_owner = false;
    bool changes_settings = false;
};

constexpr digest_requirements move_solid_digests{digest_solid, digest_looks | digest_game, digest_looks | digest_game};
constexpr digest_requirements move_floor_digests{digest_rooms, digest_ground | digest_paint,
                                                 digest_ground | digest_paint};
constexpr digest_requirements move_water_digests{digest_water, digest_looks, digest_looks};
constexpr digest_requirements ground_edit_digests{digest_ground, digest_paint | digest_plants};
constexpr digest_requirements placed_row_digests{digest_solid | digest_looks | digest_game};
constexpr digest_requirements placement_model_digests{digest_solid, digest_looks | digest_game};
constexpr subject_spec moving_crate{"Placement", "crate", move_solid_digests};
constexpr subject_spec moving_hearth{"Marker", "hearth", {digest_game}};
constexpr subject_spec moving_house{"Prefab", "a", {digest_solid, digest_looks, digest_looks | digest_game}};
constexpr subject_spec fixture_mask{"PlantMask", "cross-square-mask", {digest_plants}};
constexpr subject_spec fixture_lamp{"Light", "cross-square-lamp", {digest_lights}};
constexpr subject_spec transfer_building{"Prefab", "b", {digest_game}};

constexpr std::array edit_table{
    edit_definition{"move placement with map-floor support", false, {"Placement", "beam-stand", move_solid_digests}},
    edit_definition{"move building", false, {"Prefab", {}, move_solid_digests}},
    edit_definition{"turn building", false, {"Prefab", {}, move_solid_digests}},
    edit_definition{"rename marker", false, moving_hearth},
    edit_definition{"remove building and retain names", true, {"Prefab", "tower", placed_row_digests}},
    edit_definition{"replace model with map-floor support", true, {"Placement", "beam-stand", placement_model_digests}},
    edit_definition{"replace child model", true, {"Prefab", {}, {digest_solid | digest_looks, digest_game}}},
    edit_definition{"replace placement model", true, {"Placement", "post", placement_model_digests}},
    edit_definition{"move water cover anchor by hand", false, {"WaterBody", "bath/pool-water", move_water_digests}},
    edit_definition{
        "move chain", false, {"Record", "village-cave-east-lower", {digest_rooms, digest_ground | digest_paint}}},
    edit_definition{"move map floor under model support", true, {"Surface", "cave-floor", move_floor_digests}},
    edit_definition{"move ground-supported placement", false, {"Placement", "ground-item", move_solid_digests}},
    edit_definition{"unpack building and take over attachments", true, {"Prefab", "b", placed_row_digests}},
    edit_definition{"retire marker transfer", true, {"Marker", "b/entry", {digest_game}}, transfer_building},
    edit_definition{"retire light attachment and transfer",
                    true,
                    {"Light", "prefab/b/Light/deck%2Fglow-light%2Fglow", {digest_lights}},
                    transfer_building},
    edit_definition{"move occupied building and its dependants", false, moving_house, moving_crate, moving_hearth},
    edit_definition{"seat west of border", false, moving_house, moving_crate, moving_hearth},
    edit_definition{"seat east of border", false, moving_house, moving_crate, moving_hearth},
    edit_definition{"seat south of border", false, moving_house, moving_crate, moving_hearth},
    edit_definition{"seat north of border", false, moving_house, moving_crate, moving_hearth},
    edit_definition{"move authored floor", true, {"Surface", "editable-floor", move_floor_digests}},
    edit_definition{"lift authored floor", true, {"Surface", "editable-floor", move_floor_digests}},
    edit_definition{"edit ground beside a square edge", true, {"Patch", "exterior/0/0", ground_edit_digests}},
    edit_definition{"edit ground at a square corner", true, {"Patch", "exterior/0/0", ground_edit_digests}},
    edit_definition{"move water across a square", true, {"WaterBody", "bath/pool-water", move_water_digests}},
    edit_definition{"raise and reshape water", true, {"WaterBody", "bath/pool-water", move_water_digests}},
    edit_definition{"add a second water body", true, {"WaterBody", "outer-pool", {digest_water | digest_looks}}},
    edit_definition{"add cross-square plant mask", true, {"Placement", "plant-mask-owner"}, fixture_mask, {}, true},
    edit_definition{"move an object carrying a plant mask",
                    true,
                    {"Placement", "plant-mask-owner", move_solid_digests},
                    {"PlantMask", "cross-square-mask", {0, digest_plants, digest_plants}},
                    {},
                    true,
                    true},
    edit_definition{"alter a plant mask rectangle", true, {"Placement", "plant-mask-owner"}, fixture_mask, {}, true},
    edit_definition{
        "change a distant plant mask support", true, {"Placement", "plant-mask-owner"}, fixture_mask, {}, true},
    edit_definition{"change plant clearance",
                    true,
                    {"Placement", "plant-mask-owner"},
                    {"PlantMask", "cross-square-mask", {0, digest_plants}},
                    {},
                    true,
                    false,
                    true},
    edit_definition{"change an existing roof link", true, {"RoofLink", "bath/roof-link", {digest_looks}}},
    edit_definition{"add a roof link", true, {"RoofLink", "annex-link", {digest_looks}}},
    edit_definition{"remove a roof link", true, {"RoofLink", "annex-link", {digest_looks}}},
    edit_definition{
        "add a cross-square owned light", true, fixture_lamp, {"Placement", "lamp-stand", placed_row_digests}},
    edit_definition{"move a cross-square light", true, {"Light", "cross-square-lamp", {digest_lights, digest_solid}}},
    edit_definition{"move the owner of a cross-square light",
                    true,
                    {"Placement", "lamp-stand", move_solid_digests},
                    {"Light", "cross-square-lamp", {0, 0, digest_lights}}},
    edit_definition{"add an ordinary placement", true, {"Placement", "edit-stool", placed_row_digests}},
    edit_definition{"lift, scale and turn a placement", true, {"Placement", "edit-stool", move_solid_digests}},
    edit_definition{"delete an ordinary placement", true, {"Placement", "edit-stool", placed_row_digests}},
    edit_definition{"add an ordinary building", true, {"Prefab", "draft-annex", placed_row_digests}},
    edit_definition{"add a building child override", true, {"Prefab", "draft-annex", placed_row_digests}},
    edit_definition{
        "move a building child override", true, {"Prefab", "draft-annex", {digest_solid | digest_looks, digest_game}}},
    edit_definition{"remove a building child override", true, {"Prefab", "draft-annex", placed_row_digests}},
    edit_definition{"delete an ordinary building", true, {"Prefab", "draft-annex", placed_row_digests}},
};

static_assert(edit_table.size() == static_cast<std::size_t>(edit_kind::count));
static_assert(std::ranges::all_of(edit_table, [](const edit_definition& edit) {
    if (edit.name.empty() || edit.primary.kind.empty())
        return false;
    const auto checks = [](const subject_spec& subject) {
        return subject.digests.changed != 0 || subject.digests.unchanged != 0 || subject.digests.relocated != 0;
    };
    return edit.changes_settings || checks(edit.primary) || checks(edit.second) || checks(edit.third);
}));

inline map_edit describe(edit_kind kind, std::string_view selected = {}) {
    const auto& definition = edit_table.at(static_cast<std::size_t>(kind));
    const auto id = definition.primary.id.empty() ? selected : definition.primary.id;
    if (id.empty())
        throw std::logic_error("Missing subject for fixture edit " + std::string(definition.name));
    map_edit edit{definition.name,
                  definition.must_change,
                  {{definition.primary.kind, std::string(id), definition.primary.digests}},
                  definition.plant_edit,
                  definition.moves_plant_owner,
                  definition.changes_settings};
    for (const auto subject : {definition.second, definition.third})
        if (!subject.kind.empty())
            edit.subjects.push_back({subject.kind, std::string(subject.id), subject.digests});
    return edit;
}

} // namespace map_random
