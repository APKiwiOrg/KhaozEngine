#include "common/fp_scope.hpp"
#include "map_ground_trace.hpp"
#include "map_grown_scene.hpp"
#include "worlddata/map/membership_cold_geometry.hpp"
#include "worlddata/map/support_reach.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstddef>
#include <ostream>
#include <span>
#include <string>
#include <string_view>
#include <variant>
#include <vector>

namespace {

namespace map = khaoz::worlddata::map;
using map_ground_tests::random_source;
using map_space_tests::grown_scene;
using map_space_tests::numbered;

struct reach_answer {
    std::string text;
    std::size_t rounds = 0;
};

std::string row_of(const map::reachable_support& reached) {
    std::string row;
    for (const auto& [owner, via] : reached)
        row.append(owner).append("<").append(via ? via->id : "-").append(";");
    return row;
}

template <typename Ask> std::string answer_of(Ask ask) {
    try {
        return ask();
    } catch (const map::membership_cold_failure& failure) {
        const auto& reason = failure.reason();
        return "refused " + std::to_string(static_cast<int>(failure.status())) +
               (reason ? map_space_tests::refusal_row(*reason) : "");
    }
}

/// MapSupportSelection.Reachable word for word: every record of the point again, until a round changes nothing.
reach_answer released_reach(const map::membership_cold_view& input, std::string_view owner,
                            std::span<const map::topology_record* const> footprints) {
    reach_answer answer;
    answer.text = answer_of([&] {
        map::reachable_support result{{owner, std::nullopt}};
        const auto same = [](const std::optional<map::record_ref>& a, map::record_ref b) {
            return a && map::compare_record_ref(*a, b) == 0;
        };
        bool changed = true;
        while (changed) {
            changed = false;
            ++answer.rounds;
            for (const auto* row : input.ordered()) {
                const auto reference = input.indexed().record_witness(row->id)->reference;
                if (const auto* portal = std::get_if<map::cave_portal>(&row->value)) {
                    const auto from = map::support_owner(input, portal->from_space);
                    const auto to = map::support_owner(input, portal->to_space);
                    if (result.contains(from))
                        changed |= result.try_emplace(to, reference).second;
                    if (result.contains(to))
                        changed |= result.try_emplace(from, reference).second;
                }
                const auto* link = std::get_if<map::vertical_link>(&row->value);
                if (link == nullptr)
                    continue;
                const auto upper = map::support_owner(input, link->upper_space);
                const auto lower = map::support_owner(input, link->lower_space);
                const auto bounds = [&](const map::topology_record* footprint) {
                    const auto& of = std::get<map::space_footprint>(footprint->value);
                    return result.contains(map::support_owner(input, of.space)) &&
                           std::ranges::any_of(link->openings, [&](map::record_ref ref) {
                               return same(of.lower.opening, ref) || same(of.upper.opening, ref);
                           });
                };
                if (!result.contains(upper) && !result.contains(lower) && !std::ranges::any_of(footprints, bounds))
                    continue;
                changed |= result.try_emplace(upper, reference).second;
                changed |= result.try_emplace(lower, reference).second;
            }
        }
        return row_of(result);
    });
    return answer;
}

/// Caves joined at one point by portals and links in no order, some of them only through an opening.
void add_joins(std::pmr::vector<map::topology_record>& records, grown_scene& scene, random_source& dice) {
    constexpr int spaces = 14, openings = 4, joins = 16, footprints = 6;
    const auto portal = grown_scene::find(records, "portal");
    const auto footprint = grown_scene::find(records, "footprint");
    std::erase_if(records, [](const auto& row) { return row.id == "portal" || row.id == "footprint"; });
    const auto space = [&] {
        return scene.at(scene.name(numbered("cave-", static_cast<std::size_t>(dice.below(spaces)))));
    };
    const auto opening = [&] {
        return scene.at(scene.name(numbered("opening-", static_cast<std::size_t>(dice.below(openings)))));
    };
    for (int i = 0; i < spaces; ++i)
        records.push_back({scene.name(numbered("cave-", static_cast<std::size_t>(i))),
                           map::space_record{map::space_kind::cave, {}, {}, {}, {}, {}, {}}});
    static constexpr std::array<std::int32_t, 1> cells{0};
    for (int i = 0; i < openings; ++i)
        records.push_back({scene.name(numbered("opening-", static_cast<std::size_t>(i))),
                           map::horizontal_opening{{"ceiling", scene.anchor.slot_x, scene.anchor.slot_z}, cells}});
    // A link stands at the point through this portal, which joins a cave with itself.
    auto gate = portal;
    gate.id = "a-gate";
    auto& joined = std::get<map::cave_portal>(gate.value);
    joined.from_space = joined.to_space = scene.at(scene.name(numbered("cave-", spaces - 1)));
    records.push_back(gate);
    auto& gates = scene.references.emplace_back();
    gates.push_back(scene.at("a-gate"));
    for (int i = 0; i < joins; ++i) {
        const auto id = scene.name(numbered("join-", static_cast<std::size_t>(i)));
        if (dice.chance(3)) {
            auto next = portal;
            next.id = id;
            auto& value = std::get<map::cave_portal>(next.value);
            value.from_space = space();
            value.to_space = space();
            records.push_back(next);
            continue;
        }
        auto& bounds = scene.references.emplace_back();
        for (int count = dice.below(3); count > 0; --count)
            bounds.push_back(opening());
        records.push_back({id, map::vertical_link{space(), space(), bounds, gates, {}}});
    }
    const bool broken = dice.chance(4);
    for (int i = 0; i < footprints; ++i) {
        auto next = footprint;
        next.id = scene.name(numbered("over-", static_cast<std::size_t>(i)));
        auto& value = std::get<map::space_footprint>(next.value);
        value.space = broken && i == 3 ? scene.at("missing") : space();
        if (!dice.chance(3))
            (dice.chance(2) ? value.lower : value.upper).opening = opening();
        records.push_back(next);
    }
}

} // namespace

TEST_SUITE("map_support_reach") {

    TEST_CASE("the owners in reach and their ways are those of the released rounds") {
        const khaoz::fp::FpScope fp;
        std::size_t late = 0, refused = 0, alone = 0;
        for (int seed = 0; seed < 300; ++seed) {
            CAPTURE(seed);
            random_source dice(0x7265616368ULL, seed);
            const grown_scene scene(1, [&](auto& records, grown_scene& at) { add_joins(records, at, dice); });
            const map::membership_cold_view input(scene.view);
            const std::string_view owner = "cave-0000";
            const auto released = released_reach(input, owner, input.footprints());
            CHECK(answer_of([&] {
                      return row_of(
                          map::support_reachable(fp, input, owner, input.footprints(), scene.fixture.portal_points[1]));
                  }) == released.text);
            late += released.rounds > 3 ? 1U : 0U;
            refused += released.text.starts_with("refused") ? 1U : 0U;
            alone += released.text == "cave-0000<-;" ? 1U : 0U;
        }
        CHECK(late > 20);
        CHECK(refused > 20);
        CHECK(alone < 100);
    }

    TEST_CASE("candidates share a seam when the released closure joins their patches") {
        const khaoz::fp::FpScope fp;
        std::size_t shared = 0, apart = 0;
        for (int seed = 0; seed < 300; ++seed) {
            CAPTURE(seed);
            random_source dice(0x7365616dULL, seed);
            std::vector<map::surface_seam> seams;
            const auto patch = [&] { return map::patch_key_view{"floor", dice.below(12), 0}; };
            const grown_scene scene(1, [&](auto& records, grown_scene& at) {
                const auto interval = std::get<map::cave_portal>(grown_scene::find(records, "portal").value).interval;
                for (int i = dice.below(12); i > 0; --i) {
                    // The point is on the first half of the interval only.
                    const bool here = !dice.chance(4);
                    const map::surface_edge_ref one{patch(), interval[here ? 0 : 1], interval[2]};
                    const map::surface_edge_ref other{patch(), interval[0], interval[2]};
                    const map::surface_seam seam{one, other, {}};
                    if (here)
                        seams.push_back(seam);
                    records.push_back({at.name(numbered("seam-", static_cast<std::size_t>(i))), seam});
                }
            });
            const map::membership_cold_view input(scene.view);
            std::vector<map::support_candidate> highest(static_cast<std::size_t>(1 + dice.below(3)));
            for (auto& candidate : highest)
                candidate.face.patch = patch();
            std::vector joined{highest.front().face.patch};
            const auto has = [&](map::patch_key_view key) { return std::ranges::find(joined, key) != joined.end(); };
            for (std::size_t round = 0; round < seams.size(); ++round)
                for (const auto& seam : seams) {
                    if (has(seam.first.patch) && !has(seam.second.patch))
                        joined.push_back(seam.second.patch);
                    if (has(seam.second.patch) && !has(seam.first.patch))
                        joined.push_back(seam.first.patch);
                }
            const bool released =
                std::ranges::all_of(highest, [&](const auto& candidate) { return has(candidate.face.patch); });
            CHECK(map::one_support_seam_owner(fp, input, highest, scene.fixture.portal_points[1]) == released);
            if (highest.size() > 1)
                ++(released ? shared : apart);
        }
        CHECK(shared > 20);
        CHECK(apart > 20);
    }
}
