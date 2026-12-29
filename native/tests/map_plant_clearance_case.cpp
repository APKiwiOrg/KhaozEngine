#include "map_plant_clearance_case.hpp"

#include "common/fp_scope.hpp"
#include "map_ground_trace.hpp"
#include "worlddata/map/plant_scan.hpp"

#include <doctest/doctest.h>

#include <numbers>
#include <stdexcept>

namespace map_plant_tests {
namespace {

constexpr std::array<std::string_view, 4> asset_names{"house", "tree", "door", "rock"};
constexpr std::array<std::string_view, 5> seat_names{"floor", "floor", "a-floor", "z-floor", "other"};
constexpr std::array<std::string_view, 4> ordinal_floors{"floor", "a-floor", "z-floor", "other"};
constexpr std::array<std::string_view, 4> rule_ids{"r-b", "r-a", "r-d", "r-c"};
constexpr std::array<std::string_view, 2> mask_ids{"m-b", "m-a"};
constexpr std::array<std::string_view, 8> blocker_ids{"p0", "p1", "p2", "p3", "p4", "p5", "p6", "p7"};
constexpr std::array<std::string_view, 2> guest_ids{"q0", "q1"};
constexpr std::array<std::string_view, 1> door_rule{"door"};
constexpr std::array<std::string_view, 3> rule_tags{"big", "Big", "BIG"};
constexpr std::array<std::string_view, 1> one_tag{"BiG"};
constexpr std::array<std::string_view, 2> two_tags{"small", "big"};
constexpr std::array<float, 4> door_reaches{0.0F, 0.25F, 0.5F, 1.0F};
constexpr std::array<float, 3> fades{0.0F, 0.5F, 1.5F};
constexpr std::array<double, 3> scales{1.0, 0.5, 1.5};

map::foliage::rect footprint(map_ground_tests::random_source& dice) {
    const auto width = static_cast<float>(1 + dice.below(12)) * 0.5F;
    const auto depth = static_cast<float>(1 + dice.below(12)) * 0.5F;
    const auto x = -width * 0.5F + static_cast<float>(dice.below(5) - 2) * 0.25F;
    const auto z = -depth * 0.5F + static_cast<float>(dice.below(5) - 2) * 0.25F;
    return {x, z, x + width, z + depth};
}

} // namespace

clearance_case::clearance_case(int theme, int index)
    : ground(clearance_themes[static_cast<std::size_t>(theme)].ground, index,
             clearance_themes[static_cast<std::size_t>(theme)].posed) {
    map_ground_tests::random_source dice{0x636c656172ULL + static_cast<std::uint64_t>(theme % 3) * 0x100000001b3ULL,
                                         index};
    auto& layer = ground.layer();
    auto& view = ground.view;
    const khaoz::fp::FpScope scope;
    const auto rectangle = map::plant_chunk_rectangle(scope, view);
    if (!rectangle)
        throw std::logic_error("clearance fixture has an unrepresentable chunk");
    const auto& chunk = *rectangle;
    const double side = chunk.max_x - chunk.min_x;

    layer.exclude_indoors = !dice.chance(3);
    layer.exclude_solid_objects = !dice.chance(6);
    layer.door_clearance = door_reaches[static_cast<std::size_t>(dice.below(4))];
    layer.edge_fade = fades[static_cast<std::size_t>(dice.below(3))];
    // The scope of the space scenes ends close to their patches, so a fade mostly refuses the whole chunk.
    if (clearance_themes[static_cast<std::size_t>(theme)].ground == ground_theme::spaces)
        layer.edge_fade = dice.chance(6) ? 0.5F : 0.0F;
    layer.ordinals.clear();
    for (const auto floor : ordinal_floors)
        if (!dice.chance(4))
            layer.ordinals.push_back({floor, dice.below(3)});
    layer.rules.clear();
    const auto rules = 1 + dice.below(4);
    for (std::int32_t i = 0; i < rules; ++i) {
        const auto asset = asset_names[static_cast<std::size_t>(dice.below(3))];
        std::optional<std::string_view> tag;
        if (dice.chance(3))
            tag = rule_tags[static_cast<std::size_t>(dice.below(3))];
        const auto kind = static_cast<map::foliage::clearance_kind>(dice.below(3));
        const auto shape = footprint(dice);
        layer.rules.push_back({rule_ids[static_cast<std::size_t>(i)], asset, tag, kind, shape});
    }
    const auto count = 2 + dice.below(7);
    for (std::int32_t i = 0; i < count; ++i) {
        map::plant_blocker blocker{};
        blocker.asset_id = asset_names[static_cast<std::size_t>(dice.below(4))];
        if (dice.chance(3))
            blocker.tags = one_tag;
        else if (dice.chance(4))
            blocker.tags = two_tags;
        const double x = chunk.min_x + dice.below(64) / 64.0 * side;
        const double z = chunk.min_z + dice.below(64) / 64.0 * side;
        const double yaw = dice.chance(2)   ? 0
                           : dice.chance(2) ? dice.below(4) * (std::numbers::pi / 2)
                                            : dice.below(628) / 100.0;
        blocker.owner.pose = {x, 0, z, yaw, scales[static_cast<std::size_t>(dice.below(3))]};
        if (dice.chance(12))
            blocker.owner.refused =
                dice.chance(2) ? map::plant_status::missing_support : map::plant_status::unavailable;
        else
            blocker.owner.seat = seat_names[static_cast<std::size_t>(dice.below(5))];
        blockers_.push_back(blocker);
    }
    // Owners of masks alone, so that two masks can refuse their seats in different ways.
    std::array<map::plant_owner, 2> guests{};
    for (auto& guest : guests) {
        const double x = chunk.min_x + dice.below(64) / 64.0 * side;
        const double z = chunk.min_z + dice.below(64) / 64.0 * side;
        guest.pose = {x, 0, z, 0, 1};
        if (dice.chance(2))
            guest.refused = dice.chance(2) ? map::plant_status::missing_support : map::plant_status::unavailable;
        else
            guest.seat = seat_names[static_cast<std::size_t>(dice.below(5))];
    }
    layer.masks.clear();
    const auto masks = dice.below(3);
    for (std::int32_t i = 0; i < masks; ++i) {
        const bool invited = dice.chance(2);
        const auto owner = static_cast<std::size_t>(dice.below(invited ? 2 : count));
        const auto kind = static_cast<map::foliage::clearance_kind>(dice.below(3));
        const auto shape = footprint(dice);
        map::foliage::binding target{map::foliage::support_kind::surface, {}};
        if (dice.chance(3)) {
            target = {map::foliage::support_kind::space, dice.chance(2) ? std::string_view{"a-cave"} : "c-outside",
                      0.5F, 2.0F, 1.0F};
        } else {
            target.id = ordinal_floors[static_cast<std::size_t>(dice.below(3))];
        }
        layer.masks.push_back({mask_ids[static_cast<std::size_t>(i)],
                               {map::foliage::reference_scope::world, map::foliage::child_kind::placement,
                                invited ? guest_ids[owner] : blocker_ids[owner]},
                               target,
                               kind,
                               shape});
        mask_owners_.push_back(invited ? guests[owner] : blockers_[owner].owner);
    }
    const auto unbounded = view.limits;
    if (dice.chance(6))
        view.limits.rule_candidates = dice.below(12);
    // Two masks whose seats refuse in different ways, so that their order shows. Random scenes hardly meet this.
    const bool staged = index % 10 == 7;
    if (staged) {
        layer.rules.clear();
        layer.masks.clear();
        layer.exclude_solid_objects = true;
        mask_owners_.clear();
        for (std::size_t i = 0; i < 2; ++i) {
            const map::foliage::owner_ref owner{map::foliage::reference_scope::world,
                                                map::foliage::child_kind::placement, guest_ids[i]};
            layer.masks.push_back({mask_ids[i],
                                   owner,
                                   {map::foliage::support_kind::surface, "floor"},
                                   map::foliage::clearance_kind::solid,
                                   {-8.0F, -8.0F, 8.0F, 8.0F}});
            auto guest = guests[i];
            guest.pose = {chunk.min_x, 0, chunk.min_z, 0, 1};
            guest.refused = i == 0 ? map::plant_status::missing_support : map::plant_status::unavailable;
            mask_owners_.push_back(guest);
        }
    }
    if (dice.chance(12) && !staged)
        view.limits.mask_candidates = 0;
    const auto other_blockers = dice.below(3);
    view.masks_inspected = dice.below(3);
    // A door one metre east of a candidate has that candidate exactly on its radius. Random scenes never meet this.
    if (index % 10 == 3) {
        view.limits = unbounded;
        layer.rules = {{rule_ids[0], door_rule[0], {}, map::foliage::clearance_kind::door, {-2.0F, -2.0F, 2.0F, 2.0F}}};
        layer.masks.clear();
        layer.ordinals.clear();
        layer.exclude_indoors = false;
        layer.exclude_solid_objects = false;
        layer.door_clearance = 1.0F;
        layer.edge_fade = 0.0F;
        mask_owners_.clear();
        blockers_.clear();
        std::vector<std::pair<float, float>> exact;
        auto begun = map::plant_scan::of(scope, view);
        REQUIRE(std::holds_alternative<map::plant_scan>(begun));
        map::plant_candidate candidate{};
        while (std::get<map::plant_scan>(begun).next(scope, candidate)) {
            const auto x = candidate.at.world_x;
            if (candidate.place == map::plant_candidate_place::on_raster &&
                static_cast<float>(static_cast<double>(x) + 1.0) - x == 1.0F)
                exact.emplace_back(x, candidate.at.world_z);
        }
        for (std::size_t quarter = 1; quarter < 4 && !exact.empty(); ++quarter) {
            const auto [x, z] = exact[exact.size() * quarter / 4];
            map::plant_blocker door{};
            door.asset_id = door_rule[0];
            door.owner.pose = {static_cast<double>(x) + 1.0, 0, z, 0, 1};
            door.owner.seat = "floor";
            blockers_.push_back(door);
        }
    }
    view.blocker_candidates = static_cast<std::int64_t>(blockers_.size()) + other_blockers;
    view.blockers = blockers_;
    view.mask_owners = mask_owners_;
}

} // namespace map_plant_tests
