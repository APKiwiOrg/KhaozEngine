#include "common/fp_scope.hpp"
#include "map_grown_scene.hpp"
#include "map_room_growth_scene.hpp"
#include "worlddata/map/filled.hpp"
#include "worlddata/map/membership_cold_geometry.hpp"
#include "worlddata/map/membership_cold_query.hpp"
#include "worlddata/map/roof_evaluation.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <memory>
#include <memory_resource>
#include <numbers>
#include <optional>
#include <ostream>
#include <string>
#include <string_view>
#include <vector>

namespace {

namespace map = khaoz::worlddata::map;

void check_work(const map::space_refusal& finding, std::string_view budget, std::int64_t limit) {
    CHECK(finding.detail.reason == map::refusal_reason::work_capacity_exceeded);
    CHECK(finding.detail.budget().view() == budget);
    CHECK(finding.detail.actual_count() == limit + 1);
    CHECK(finding.detail.limit() == limit);
}

TEST_SUITE("map_room_doors") {

    TEST_CASE("point column and prepared membership share the part limit") {
        const khaoz::fp::FpScope fp;
        for (const bool above : {false, true}) {
            CAPTURE(above);
            map_space_tests::grown_scene scene(6, [&](auto& records, auto& at) {
                const auto foot = at.find(records, "footprint");
                auto prism = std::get<map::prism_domain>(at.find(records, "room-prism").value);
                prism.lower_y = -1.0F;
                at.find(records, "room-prism").value = prism;
                std::erase_if(records, [](const auto& row) { return row.id == "portal"; });
                for (std::size_t i = 1; i < 63; ++i) {
                    const auto room = at.at(at.name(map_space_tests::numbered("room-", i)));
                    records.push_back(
                        {room.id, map::space_record{map::space_kind::room, prism.parent, {}, {}, {}, {}, {}}});
                    prism.space = room;
                    records.push_back({at.name(map_space_tests::numbered("prism-", i)), prism});
                }
                const std::size_t roots = above ? 65 : 64;
                for (std::size_t i = 1; i < roots; ++i)
                    records.push_back({at.name(map_space_tests::numbered("foot-", i)), foot.value});
            });
            const auto at = scene.centre();
            const auto frame = map::cold_presentation(fp, scene.view.scope, at);
            const map::membership_cold_view cold(scene.view);
            const auto point = map::query_cold_membership(cold, frame, at);
            const auto column = map::query_cold_membership(cold, frame, {}, {}, nullptr, true);
            const auto preparation = map::roof_evaluation_buffer::prepare({scene.view, {}, {}, true, false});
            REQUIRE(preparation.buffer);
            const auto& buffer = map::filled(preparation.buffer);
            map::roof_evaluation_scratch scratch(buffer);
            const auto prepared = buffer.evaluate(frame, map::roof_mode::automatic, scratch);
            if (above) {
                CHECK(point.observation.status() == map::membership_status::capacity_exceeded);
                CHECK(column.observation.status() == map::membership_status::capacity_exceeded);
                CHECK(prepared.status == map::membership_status::capacity_exceeded);
                REQUIRE(point.observation.reason());
                REQUIRE(column.observation.reason());
                REQUIRE(prepared.work_refusal);
                check_work(map::filled(point.observation.reason()), map::membership_parts_budget,
                           map::max_membership_parts);
                check_work(map::filled(column.observation.reason()), map::membership_parts_budget,
                           map::max_membership_parts);
                check_work(map::filled(prepared.work_refusal).finding(), map::membership_parts_budget,
                           map::max_membership_parts);
                CHECK(column.column.empty());
            } else {
                CHECK(point.observation.status() == map::membership_status::ambiguous);
                CHECK(prepared.status == point.observation.status());
                CHECK(column.observation.status() == map::membership_status::resolved);
                CHECK(column.column.size() == map::max_membership_parts);
            }
        }
    }

    TEST_CASE("portals charge the column before a later footprint can refuse") {
        const khaoz::fp::FpScope fp;
        const auto ask = [&](bool with_portal) {
            const map_space_tests::grown_scene scene(2, [&](auto& records, auto& at) {
                auto foot = std::get<map::space_footprint>(at.find(records, "footprint").value);
                foot.upper = {map::bound_kind::open_top, {}, {}};
                at.find(records, "footprint").value = foot;
                if (!with_portal)
                    std::erase_if(records, [](const auto& row) { return row.id == "portal"; });
                for (std::size_t i = 1; i < map::max_membership_parts; ++i)
                    records.push_back({at.name(map_space_tests::numbered("foot-", i)), foot});
                records.push_back(
                    {"bad-alias", map::space_record{map::space_kind::cave, {}, at.at("absent-owner"), {}, {}, {}, {}}});
                foot.space = at.at("bad-alias");
                records.push_back({"last-footprint", foot});
            });
            const auto at = scene.fixture.portal_points[1];
            const auto frame = map::cold_presentation(fp, scene.view.scope, {at.x, {}, at.z});
            const map::membership_cold_view cold(scene.view);
            const auto column = map::query_cold_membership(cold, frame, {}, {}, nullptr, true);
            REQUIRE(column.observation.reason());
            const auto& finding = map::filled(column.observation.reason());
            CHECK(column.column.empty());
            if (with_portal) {
                CHECK(column.observation.status() == map::membership_status::capacity_exceeded);
                check_work(finding, map::membership_parts_budget, map::max_membership_parts);
            } else {
                CHECK(column.observation.status() == map::membership_status::missing_geometry);
                CHECK(finding.detail.record_id().view() == "absent-owner");
            }
        };
        SUBCASE("portal occupies the first part") { ask(true); }
        SUBCASE("without the portal the later alias is read") { ask(false); }
    }

    TEST_CASE("the default allowance prepares a carried door window") {
        const map_space_tests::room_growth_scene window("room-window", 1536);
        const auto scene = window.scene();
        const auto prepared = map::roof_evaluation_buffer::prepare(scene);
        REQUIRE(prepared.buffer);
        const auto& buffer = map::filled(prepared.buffer);
        map::roof_evaluation_scratch scratch(buffer);
        const auto answer = buffer.evaluate({{0, 0}, 0.5F, 1.5F, -0.5F}, map::roof_mode::automatic, scratch);
        CHECK(answer.status == map::membership_status::resolved);
        REQUIRE(answer.space);
        CHECK(map::filled(answer.space) == "room-0000");
        CHECK(scene.view.records.size() == 1536);
    }

    TEST_CASE("preparation publishes the cell test refusal") {
        constexpr std::size_t side = 64;
        const map_space_tests::grown_scene scene(2, [](auto& records, auto& at) {
            auto foot = std::get<map::space_footprint>(at.find(records, "footprint").value);
            const auto cave = at.find(records, "a-cave");
            static constexpr std::array<std::int32_t, 1> slots{0};
            foot.space = at.at(cave.id);
            foot.lattice = {"lattice", 0, 0};
            foot.slot_cells = slots;
            foot.upper = {map::bound_kind::open_top, {}, {}};
            records.clear();
            records.push_back(cave);
            for (std::size_t i = 0; i <= map::max_membership_cell_tests / (side * side); ++i)
                records.push_back({at.name(map_space_tests::numbered("foot-", i)), foot});
        });

        static constexpr std::array<std::int32_t, (side + 1) * (side + 1)> heights{};
        static constexpr auto cells = [] {
            std::array<map::surface_cell, side * side> result{};
            result.fill({1, 0, 0, 0, 0, 0});
            return result;
        }();
        static constexpr auto presence = [] {
            std::array<std::uint64_t, side> result{};
            result.fill(~std::uint64_t{0});
            return result;
        }();
        auto storage = std::make_unique<map::patch_storage>(*std::pmr::get_default_resource(), std::size_t{1} << 20U);
        storage->view = {scene.anchor, {0, 0, side, side}, heights, cells, presence, {}, {}, {}};
        const auto original = map::filled(scene.patch).data().records;
        storage->records.assign(original.begin(), original.end());
        const auto patch = map::patch_storage::finish(std::move(storage));
        const std::array<map::space_patch_read, 1> reads{
            {{scene.anchor, map::surface_patch_status::present, &patch, {}}}};
        const auto x = static_cast<double>(scene.anchor.slot_x * 64);
        const auto z = static_cast<double>(scene.anchor.slot_z * 64);
        const std::array<map::effective_surface, 2> surfaces{{
            {{"floor", {{{1, 1}, {1, 100}, map::row_direction::positive_z}}}, {}, {}},
            {{"lattice", {{{512, 1}, {1, 100}, map::row_direction::positive_z}}},
             {},
             map::space_pose{x, 0, z - 256, std::numbers::pi / 4, 1}},
        }};
        auto view = scene.view;
        view.surfaces = surfaces;
        view.reads = reads;
        view.has_effective_context = true;
        const auto result =
            map::roof_evaluation_buffer::prepare({view, {}, {std::uint64_t{256} * 1024U * 1024U}, true, false});
        CHECK(result.status() == map::roof_prepare_status::capacity_exceeded);
        CHECK_FALSE(result.buffer);
        REQUIRE(result.reason());
        check_work(map::filled(result.reason()), map::membership_cell_tests_budget, map::max_membership_cell_tests);
    }

} // TEST_SUITE

} // namespace
