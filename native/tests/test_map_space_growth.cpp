#include "common/fp_scope.hpp"
#include "map_grown_scene.hpp"
#include "worlddata/map/filled.hpp"
#include "worlddata/map/map_text.hpp"
#include "worlddata/map/membership_cold_geometry.hpp"
#include "worlddata/map/membership_cold_query.hpp"
#include "worlddata/map/support_reach.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <exception>
#include <list>
#include <memory>
#include <memory_resource>
#include <optional>
#include <ostream>
#include <span>
#include <string>
#include <string_view>
#include <utility>
#include <variant>
#include <vector>

namespace {

namespace map = khaoz::worlddata::map;
using map_space_tests::grown_scene;
using map_space_tests::numbered;

constexpr std::size_t many = 512;

/// More than any sort needs for so many keys and far less than comparing every pair.
constexpr std::size_t indexed(std::size_t keys) { return 4 * keys * static_cast<std::size_t>(std::bit_width(keys)); }
static_assert(indexed(many) < many * (many - 1) / 4);

map::space_record cave(std::optional<map::record_ref> parent = {}, std::span<const std::string_view> tags = {}) {
    return {map::space_kind::cave, parent, {}, tags, {}, {}, {}};
}

/// Adds a cave and a footprint of it over the cells of the footprint that is there.
void add_cave(std::pmr::vector<map::topology_record>& records, grown_scene& scene, std::size_t number,
              std::optional<map::record_ref> parent) {
    const auto id = scene.name(numbered("cave-", number));
    auto footprint = grown_scene::find(records, "footprint");
    footprint.id = scene.name(numbered("over-", number));
    std::get<map::space_footprint>(footprint.value).space = scene.at(id);
    records.push_back({id, cave(parent)});
    records.push_back(footprint);
}

/// One floor of flat patches with an opening in the second cell of each.
struct wide_floor {
    static constexpr std::int32_t missing = 1;

    explicit wide_floor(std::size_t count) {
        surfaces.push_back({{"floor", map::imported_metre_centimetre, 0, 0}, {}, {}});
        references.reserve(count);
        patches.reserve(count);
        for (std::size_t i = 0; i < count; ++i) {
            const map::patch_key_view key{"floor", static_cast<std::int64_t>(i), 0};
            constexpr std::size_t side = 64;
            auto storage =
                std::make_unique<map::patch_storage>(*std::pmr::get_default_resource(), std::size_t{1} << 14U);
            const std::size_t width = i == 0 ? side : 2, depth = i == 0 ? side : 1;
            const auto used = width * depth, knots = (width + 1) * (depth + 1);
            auto* heights = storage->allocate<std::int32_t>(knots);
            auto* rows = storage->allocate<map::surface_cell>(used);
            auto* presence = storage->allocate<std::uint64_t>((used + 63) / 64);
            std::fill_n(heights, knots, 0);
            std::fill_n(rows, used, map::surface_cell{1, 0, 0, 0, 0, 0});
            std::fill_n(presence, (used + 63) / 64, ~std::uint64_t{0});
            presence[0] = i == 0 ? ~std::uint64_t{2} : 1;
            storage->view = {key,
                             {0, 0, static_cast<std::int32_t>(width), static_cast<std::int32_t>(depth)},
                             {heights, knots},
                             {rows, used},
                             {presence, (used + 63) / 64},
                             {},
                             {},
                             {}};
            const std::string_view id = names.emplace_back(numbered("opening-", i));
            storage->records.push_back({id, map::horizontal_opening{key, slots}});
            references.push_back({id, key});
            patches.push_back(map::patch_storage::finish(std::move(storage)));
            reads.push_back({key, map::surface_patch_status::present, &patches.back(), {}});
        }
        view.surfaces = surfaces;
        view.reads = reads;
        view.witness.complete = true;
    }
    wide_floor(const wide_floor&) = delete;

    std::array<std::int32_t, 1> slots{missing};
    std::list<std::string> names;
    std::vector<map::effective_surface> surfaces;
    std::vector<map::surface_patch> patches;
    std::vector<map::space_patch_read> reads;
    std::vector<map::record_ref> references;
    map::map_effective_view view{};
};

map::membership_bound_context context_of(const wide_floor& floor, std::span<const map::membership_bound_request> of,
                                         map::membership_context_limits limits,
                                         map::membership_patch_validation evidence = {}) {
    auto made = map::membership_bound_context::prepare(floor.view, of, limits, std::move(evidence));
    REQUIRE(std::holds_alternative<map::membership_bound_context>(made));
    return std::move(std::get<map::membership_bound_context>(made));
}

} // namespace

TEST_SUITE("map_space_growth") {

    TEST_CASE("cell test admission is inclusive") {
        for (const auto existing : {8'388'607LL, 8'388'608LL, 8'388'612LL}) {
            auto tested = static_cast<std::int64_t>(existing);
            const auto refusal = map::charge_membership_cell_test(tested);
            CHECK(tested == existing + 1);
            if (existing == 8'388'607LL) {
                CHECK_FALSE(refusal);
            } else {
                REQUIRE(refusal);
                const auto finding = map::filled(refusal).finding();
                CHECK(finding.detail.reason == map::refusal_reason::work_capacity_exceeded);
                CHECK(finding.detail.budget().view() == "MaxMembershipCellTests");
                CHECK(finding.detail.actual_count() == existing + 1);
                CHECK(finding.detail.limit() == 8'388'608);
            }
        }
    }

    TEST_CASE("point work cannot grow past the part limit") {
        map::membership_point_work below(4095, 0, 0, true);
        CHECK(below.grow());
        CHECK(below.raw.size() == 4096);
        CHECK_NOTHROW(map::check_membership_part(4095));
        for (const auto existing : {4096U, 4100U}) {
            CAPTURE(existing);
            map::membership_point_work full(existing, 0, 0, true);
            CHECK_FALSE(full.grow());
            try {
                map::check_membership_part(existing);
                FAIL("expected a part limit refusal");
            } catch (const map::membership_work_stopped& error) {
                const auto finding = error.count.finding();
                CHECK(finding.detail.reason == map::refusal_reason::work_capacity_exceeded);
                CHECK(finding.detail.budget().view() == "MaxMembershipParts");
                CHECK(finding.detail.actual_count() == static_cast<std::int64_t>(existing + 1));
                CHECK(finding.detail.limit() == 4096);
            }
        }
    }

    TEST_CASE("opposite ceiling rows take linear writes even when every new read comes first") {
        const khaoz::fp::FpScope scope;
        map_space_tests::prepared_fixture fixture(1, "ceiling-other-context-limit");
        auto& view = fixture.view;
        std::vector<map::effective_surface> surfaces(view.surfaces.begin(), view.surfaces.end());
        surfaces[0].ground.frame.lattice.rows = map::row_direction::positive_z;
        surfaces[2].ground.frame = map::imported_metre_centimetre;
        constexpr auto side = static_cast<std::int32_t>(many * 64);
        surfaces.push_back({{"coarse", {{{side, 1}, {1, 100}, map::row_direction::positive_z}}}, {}, {}});
        view.surfaces = surfaces;
        auto& footprint = map_space_tests::edit_record<map::space_footprint>(view, "footprint");
        constexpr std::array<std::int32_t, 1> slots{1};
        footprint.lattice = {"coarse", 0, 0};
        footprint.slot_cells = slots;

        std::vector<map::space_patch_read> reads(view.reads.begin(), view.reads.end());
        std::vector<map::surface_patch> patches;
        patches.reserve(2 * many);
        // GCC 14 copies a constant local array into a lambda that takes its address.
        static constexpr std::array<std::int32_t, 4> heights{};
        static constexpr std::array<map::surface_cell, 1> cells{{{1, 0, 0, 0, 0, 0}}};
        static constexpr std::array<std::uint64_t, 1> presence{1};
        const auto add = [&](map::patch_key_view key, std::int32_t row) {
            auto storage = std::make_unique<map::patch_storage>(*std::pmr::get_default_resource(), 256U);
            storage->view = {key, {0, row, 1, 1}, heights, cells, presence, {}, {}, {}};
            patches.push_back(map::patch_storage::finish(std::move(storage)));
            reads.push_back({key, map::surface_patch_status::present, &patches.back(), {}});
        };
        constexpr auto column = static_cast<std::int64_t>(many);
        for (std::int64_t z = 0; z < static_cast<std::int64_t>(many); ++z) {
            add({"ceiling", column, z}, 0);
            add({"other-ceiling", column, -z - 1}, 63);
        }
        std::ranges::sort(reads, [](const auto& a, const auto& b) { return map::key_compare(a.key, b.key) < 0; });
        view.reads = reads;
        auto measured = map::membership_preparation::measure(view, {}, true);
        REQUIRE(std::holds_alternative<map::membership_preparation>(measured));
        auto& preparation = std::get<map::membership_preparation>(measured);
        REQUIRE_FALSE(preparation.preflight(scope));
        REQUIRE_FALSE(preparation.plan());
        map::membership_geometry_counts counts;
        const auto built = std::move(preparation).finish(scope, nullptr, &counts);
        REQUIRE(std::holds_alternative<map::membership_prepared_view>(built));
        const auto& scene = std::get<map::membership_prepared_view>(built);
        const auto footprints = scene.footprints();
        REQUIRE(footprints.size() == 1);
        const auto& upper = footprints.front().bounds[1].by_cell;
        REQUIRE(upper.size() == many);
        CHECK(std::ranges::all_of(upper,
                                  [](const auto& plan) { return plan.status == map::membership_status::resolved; }));
        CHECK(counts.ceiling_validations == 0);
        CHECK(counts.ceiling_read_writes >= many);
        CHECK(counts.ceiling_read_writes <= reads.size() + many);
    }

    TEST_CASE("the bands of one point are found by an index") {
        const khaoz::fp::FpScope fp;
        const grown_scene scene(2, [](auto& records, grown_scene& at) {
            const auto portal = grown_scene::find(records, "portal");
            const auto band = grown_scene::find(records, "bottom");
            for (std::size_t i = 0; i < many; ++i) {
                auto next = portal;
                next.id = at.name(numbered("portal-", i));
                auto chain = band;
                // Every fourth portal stands on the band of the one before.
                const auto own = i % 4 == 3 ? i - 1 : i;
                chain.id = at.name(numbered("band-", own));
                std::get<map::cave_portal>(next.value).band_bottom = at.at(chain.id);
                records.push_back(next);
                if (own == i)
                    records.push_back(chain);
            }
        });
        const map::membership_cold_view cold(scene.view);
        map::membership_cold_plan plan;
        REQUIRE(!map::plan_cold_membership(fp, cold, scene.fixture.portal_points[1], {}, nullptr, plan));
        REQUIRE(plan.portals.size() == many + 1);
        CHECK(plan.chains.size() == many - many / 4 + 2);
        for (const auto& portal : plan.portals) {
            const auto& record = std::get<map::cave_portal>(portal.record->value);
            CHECK(map::compare_record_ref(plan.chains[portal.lower].reference, record.band_bottom) == 0);
            CHECK(map::compare_record_ref(plan.chains[map::filled(portal.upper)].reference,
                                          map::filled(record.band_top)) == 0);
        }
        CHECK(plan.bands.comparisons() >= many);
        CHECK(plan.bands.comparisons() < indexed(2 * many));
        CHECK(plan.validated.visits() <= 2 * many);
    }

    TEST_CASE("the validated patches of one plan carry their number") {
        const wide_floor floor(many);
        std::vector<map::membership_bound_request> requests;
        requests.reserve(many);
        for (std::size_t i = 0; i < many; ++i)
            requests.push_back({{i, wide_floor::missing}, floor.references[i]});
        const auto context = context_of(floor, requests, {many, 4 * many});
        CHECK(context.validation().count() == many);
        CHECK(context.validation().visits() == many);

        // Evidence that a plan brings along counts against the limit and is not validated again.
        const auto evidence = [&] {
            map::membership_patch_validation held;
            held.reset(many);
            for (std::size_t i = many / 2; i < many; ++i)
                REQUIRE(std::holds_alternative<std::size_t>(
                    map::validate_membership_patch(floor.view, floor.reads[i].key, held, many, "ValidatedPatch")));
            return held;
        };
        const std::span first{requests.data(), many / 2};
        CHECK(context_of(floor, first, {many, 4 * many}, evidence()).validation().visits() == many);
        const auto full = map::membership_bound_context::prepare(floor.view, first, {many - 1, 4 * many}, evidence());
        const auto* failure = std::get_if<map::membership_cold_failure>(&full);
        REQUIRE(failure != nullptr);
        CHECK(failure->status() == map::membership_status::capacity_exceeded);
        CHECK(map::filled(failure->reason()).detail.actual_count() == static_cast<std::int64_t>(many));
        CHECK(map::filled(failure->reason()).detail.limit() == static_cast<std::int64_t>(many - 1));
    }

    TEST_CASE("the faces of one point are counted by an index of its cells and openings") {
        const wide_floor floor(many);
        const auto context = context_of(floor, {}, {many, 4 * many});
        std::vector<map::membership_bound_request> demands;
        map::membership_face_tally tally;
        for (std::size_t round = 0; round < 2; ++round)
            for (const auto& reference : floor.references)
                demands.push_back({{0, wide_floor::missing}, reference});
        CHECK(!map::count_membership_point_faces(context, demands, 2 * many, tally));
        CHECK(tally.openings.comparisons() >= 2 * many - 1);
        CHECK(tally.openings.comparisons() < indexed(2 * many));
        CHECK(map::count_membership_point_faces(context, demands, 2 * many - 1, tally).has_value());

        demands.clear();
        for (std::size_t round = 0; round < 2; ++round)
            for (std::size_t slot = 0; slot < many; ++slot)
                demands.push_back({{0, static_cast<std::int32_t>(slot)}, {}});
        CHECK(!map::count_membership_point_faces(context, demands, 2 * (many - 1), tally));
        CHECK(tally.cells.comparisons() >= 2 * many - 1);
        CHECK(tally.cells.comparisons() < indexed(2 * many));
        CHECK(map::count_membership_point_faces(context, demands, 2 * (many - 1) - 1, tally).has_value());
    }

    TEST_CASE("a deep room names its keys once and in their order") {
        const khaoz::fp::FpScope fp;
        const auto chain = [](bool closed) {
            return [closed](auto& records, grown_scene& at) {
                std::get<map::space_record>(grown_scene::find(records, "a-cave").value).parent =
                    at.at(at.name(numbered("deep-", 0)));
                for (std::size_t i = 0; i < many; ++i) {
                    const auto parent = i + 1 < many ? std::optional{at.at(at.name(numbered("deep-", i + 1)))}
                                        : closed     ? std::optional{at.at(at.name(numbered("deep-", 7)))}
                                                     : std::nullopt;
                    auto& tags = at.tags.emplace_back();
                    tags = {at.name(numbered("tag-", i)), "shared", "cave-tag"};
                    records.push_back({at.name(numbered("deep-", i)), cave(parent, tags)});
                }
            };
        };
        map::membership_cold_scratch scratch;
        map::membership_cold_result answer;
        const auto ask = [&](const grown_scene& scene) {
            const map::membership_cold_view cold(scene.view);
            const auto point = scene.centre();
            map::query_cold_membership(cold, map::cold_presentation(fp, scene.view.scope, point), point, {}, nullptr,
                                       false, false, scratch, answer);
        };
        const grown_scene open(2, chain(false));
        ask(open);
        const auto& seen = answer.observation;
        REQUIRE(seen.status() == map::membership_status::resolved);
        std::vector<std::string> expected{"a-cave"};
        for (std::size_t i = 0; i < many; ++i)
            expected.push_back(numbered("deep-", i));
        CHECK(std::ranges::equal(seen.parents, std::span{expected}.subspan(1)));
        expected.insert(expected.end(), {"cave-tag", numbered("tag-", 0), "shared"});
        for (std::size_t i = 1; i < many; ++i)
            expected.push_back(numbered("tag-", i));
        CHECK(std::ranges::equal(seen.domain_keys, expected));
        CHECK(scratch.keys.comparisons() < indexed(4 * many + 2));
        CHECK(scratch.lineage.seen.comparisons() >= many);
        CHECK(scratch.lineage.seen.comparisons() < indexed(many + 1));

        const grown_scene closed(2, chain(true));
        ask(closed);
        CHECK(seen.status() == map::membership_status::invalid);
        const auto& reason = map::filled(seen.reason());
        CHECK(reason.detail.reason == map::refusal_reason::space_parent_cycle);
        CHECK(reason.space_id == numbered("deep-", 7));
        CHECK(scratch.lineage.seen.comparisons() < indexed(many + 2));
    }

    TEST_CASE("caves over one point walk the lineage they share once") {
        const khaoz::fp::FpScope fp;
        grown_scene scene(2, [](auto& records, grown_scene& at) {
            for (std::size_t i = 0; i < many; ++i) {
                add_cave(records, at, i, at.at(at.name(numbered("deep-", 0))));
                const auto parent =
                    i + 1 < many ? std::optional{at.at(at.name(numbered("deep-", i + 1)))} : std::nullopt;
                records.push_back({at.name(numbered("deep-", i)), cave(parent)});
            }
            // An ancestor in the middle of the lineage gives way to the caves below it.
            auto footprint = grown_scene::find(records, "footprint");
            footprint.id = "over-ancestor";
            std::get<map::space_footprint>(footprint.value).space = at.at(at.name(numbered("deep-", many / 2)));
            records.push_back(footprint);
        });
        scene.view.has_effective_context = true;
        // Every ancestor has an indoor surface of its own.
        std::vector<map::effective_surface> surfaces(scene.view.surfaces.begin(), scene.view.surfaces.end());
        for (std::size_t i = 0; i < many; ++i) {
            auto hall = *scene.view.surface("floor");
            hall.ground.id = scene.name(numbered("hall-", i));
            hall.indoor = map::space_indoor_span{hall.ground.id, scene.at(scene.name(numbered("deep-", i))), 0, 1, {}};
            surfaces.push_back(hall);
        }
        scene.view.surfaces = surfaces;
        const map::membership_cold_view cold(scene.view);
        const auto point = scene.centre();
        map::membership_cold_scratch scratch;
        map::membership_cold_result answer;
        for (int round = 0; round < 2; ++round) {
            map::query_cold_membership(cold, map::cold_presentation(fp, scene.view.scope, point), point, {}, nullptr,
                                       false, false, scratch, answer);
            CHECK(answer.observation.status() == map::membership_status::ambiguous);
            CHECK(answer.observation.overlap_owners.size() == many + 1);
            CHECK(std::ranges::none_of(answer.observation.overlap_owners,
                                       [](std::string_view owner) { return owner.starts_with("deep-"); }));
            CHECK(scratch.work.parents >= many);
            CHECK(scratch.work.parents <= 2 * many);

            map::query_cold_membership(cold, map::cold_presentation(fp, scene.view.scope, point), {}, {}, nullptr, true,
                                       false, scratch, answer);
            CHECK(answer.observation.status() == map::membership_status::resolved);
            CHECK(answer.column.size() == many + 2);
            CHECK(scratch.work.parents >= 2 * many);
            CHECK(scratch.work.parents <= 3 * many + 3);
            CHECK(scratch.span_reads == many);
        }
    }

    TEST_CASE("links that name one portal and one opening ask the point about each once") {
        const khaoz::fp::FpScope fp;
        std::vector<map::lattice_vertex> wall;
        const grown_scene scene(2, [&](auto& records, grown_scene& at) {
            auto away = grown_scene::find(records, "portal");
            auto& portal = std::get<map::cave_portal>(away.value);
            const auto from = portal.interval.front().address;
            for (std::size_t i = 0; i <= many; ++i)
                wall.push_back({"floor", {from.x + 100 + static_cast<std::int64_t>(i), from.z, 1}});
            away.id = "wall";
            portal.interval = wall;
            records.push_back(away);
            static constexpr std::array<std::int32_t, 1> cells{0};
            records.push_back(
                {"hatch", map::horizontal_opening{{"ceiling", at.anchor.slot_x, at.anchor.slot_z}, cells}});
            auto& portals = at.references.emplace_back();
            portals.push_back(at.at("wall"));
            auto& openings = at.references.emplace_back();
            openings.push_back(at.at("hatch"));
            for (std::size_t i = 0; i < many; ++i)
                records.push_back({at.name(numbered("link-", i)),
                                   map::vertical_link{at.at("a-cave"), at.at("c-outside"), openings, portals, {}}});
        });
        const map::membership_cold_view cold(scene.view);
        const auto at = scene.centre();
        map::support_reach_work work;
        const auto reached = map::support_reachable(fp, cold, "a-cave", cold.footprints(), {at.x, at.z}, &work);
        CHECK(reached.size() == 1);
        CHECK(work.openings == 1);
        CHECK(work.segments >= many);
        CHECK(work.segments <= many + 2);
    }

    TEST_CASE("equal cut heights preserve the ordered boundary source") {
        struct topology {
            [[nodiscard]] bool cut_lineage_valid(std::size_t) const noexcept { return true; }
            [[nodiscard]] static std::span<const map::membership_space> cut_spaces() noexcept { return {}; }
            [[nodiscard]] std::size_t cut_parent(std::size_t space) const noexcept {
                return space == 0 ? map::no_space : 0;
            }
            [[nodiscard]] std::size_t cut_owner(std::size_t space) const noexcept { return space; }
            [[nodiscard]] bool before_space(std::size_t a, std::size_t b) const noexcept { return a < b; }
        };
        const auto h = [](std::int64_t value) {
            map::exact_value height{};
            REQUIRE(map::exact_value::make(value, 1, height) == map::exact_status::ok);
            return height;
        };
        const auto part = [&](std::size_t space, std::int64_t low, std::int64_t high) {
            return map::membership_part{space,         space,         h(low),       h(high),       {},           {},
                                        map::no_space, map::no_space, std::nullopt, map::no_space, map::no_space};
        };
        const std::array parts{part(0, 0, 10), part(2, 2, 4), part(1, 1, 4), part(4, 6, 8), part(3, 6, 9)};
        map::membership_point_cuts index;
        index.reserve(parts.size());
        const std::span<const map::membership_part> all(parts);
        index.build(all, topology{}, h(5));
        CHECK(index.choose(map::membership_cut::active, parts[0], all) == nullptr);
        CHECK(index.choose(map::membership_cut::below, parts[0], all) == &parts[2]);
        CHECK(index.choose(map::membership_cut::above, parts[0], all) == &parts[4]);
    }

    TEST_CASE("point and column replay the first unmatched broken ancestry") {
        struct refused final : std::exception {
            explicit refused(std::size_t child_space) noexcept : space(child_space) {}
            std::size_t space;
        };
        struct topology {
            std::span<const map::membership_space> rows;
            [[nodiscard]] bool cut_lineage_valid(std::size_t space) const noexcept { return rows[space].parent_valid; }
            [[nodiscard]] std::size_t cut_parent(std::size_t space) const noexcept { return rows[space].parent; }
            [[nodiscard]] std::size_t cut_owner(std::size_t space) const noexcept { return rows[space].owner; }
            [[nodiscard]] bool before_space(std::size_t a, std::size_t b) const noexcept { return a < b; }
            [[nodiscard]] auto cut_spaces() const noexcept { return rows; }
            // NOLINTNEXTLINE(bugprone-easily-swappable-parameters): Matches the point input's argument order.
            [[nodiscard]] bool ancestor(std::size_t target, std::size_t child) const {
                if (!rows[child].parent_valid)
                    throw refused{child};
                for (auto parent = rows[child].parent; parent != map::no_space; parent = rows[parent].parent) {
                    if (rows[parent].owner == map::no_space)
                        throw refused{child};
                    if (rows[parent].owner == target)
                        return true;
                }
                return false;
            }
        };
        std::array<map::membership_space, 8> spaces{{
            {nullptr, map::no_space, map::no_space, map::no_space, true},
            {nullptr, 0, map::no_space, 1, true},
            {nullptr, 7, map::no_space, 2, true},
            {nullptr, 0, map::no_space, 3, true},
            {nullptr, 3, map::no_space, 4, true},
            {nullptr, map::no_space, map::no_space, map::no_space, true},
            {nullptr, 5, map::no_space, 6, true},
            {nullptr, 1, map::no_space, 7, true},
        }};
        SUBCASE("broken alias") {}
        SUBCASE("broken parent") {
            spaces[0].owner = 0;
            spaces[5].owner = 5;
            spaces[4].parent_valid = false;
            spaces[6].parent_valid = false;
        }
        const auto h = [](std::int64_t value) {
            map::exact_value height{};
            REQUIRE(map::exact_value::make(value, 1, height) == map::exact_status::ok);
            return height;
        };
        const auto part = [&](std::size_t space, std::int64_t low, std::int64_t high) {
            return map::membership_part{space,         space,         h(low), h(high), {},           {},
                                        map::no_space, map::no_space, {},     space,   map::no_space};
        };
        std::array parts{part(1, 0, 10), part(2, 2, 4), part(4, 2, 4), part(6, 2, 4), part(1, 12, 14)};
        const topology input{spaces};
        map::membership_point_cuts index;
        index.reserve(spaces.size());
        const std::span<const map::membership_part> raw(parts);
        for (const auto expected : std::array<std::size_t, 2>{4, 6}) {
            index.build(raw, input, h(5));
            CHECK(index.choose(map::membership_cut::below, parts[0], raw) == &parts[1]);
            std::size_t failed = map::no_space;
            try {
                index.check_refusal(parts[0], raw, input);
            } catch (const refused& error) {
                failed = error.space;
            }
            CHECK(failed == expected);
            map::membership_column_cuts column;
            column.build(spaces, raw);
            failed = map::no_space;
            bool emitted = false;
            try {
                column.carve(
                    input, parts[0],
                    [&](auto, auto, const map::membership_part*, const map::membership_part*) { emitted = true; });
            } catch (const refused& error) {
                failed = error.space;
            }
            CHECK(failed == expected);
            CHECK_FALSE(emitted);
            std::swap(parts[2], parts[3]);
        }
    }

    TEST_CASE("column nodes stay bounded across alias chains") {
        struct topology {
            [[nodiscard]] static bool ancestor(std::size_t, std::size_t) { return false; }
        };
        const auto ask = [](bool crossed) {
            constexpr std::size_t count = 384;
            const auto owners = crossed ? count : std::size_t{1};
            map::exact_value upper{};
            REQUIRE(map::exact_value::make(2 * count, 1, upper) == map::exact_status::ok);
            std::vector<map::membership_space> spaces;
            std::vector<map::membership_part> parts;
            const auto occupy = [&](std::size_t row, std::size_t bottom) {
                map::exact_value lower{};
                REQUIRE(map::exact_value::make(static_cast<std::int64_t>(bottom), 1, lower) == map::exact_status::ok);
                parts.push_back({row, row, lower, upper, {}, {}, map::no_space, map::no_space, {}, row, map::no_space});
            };
            for (std::size_t i = 0; i < owners; ++i) {
                spaces.push_back({nullptr, map::no_space, map::no_space, i, true});
                occupy(i, count - 1);
            }
            for (std::size_t branch = 0; branch < (crossed ? 2U : 1U); ++branch) {
                auto parent = map::no_space;
                for (std::size_t i = 0; i < count; ++i) {
                    const auto owner = crossed ? (branch == 0 ? i : count - 1 - i) : 0;
                    const auto alias = spaces.size();
                    spaces.push_back({nullptr, parent, owner, owner, true});
                    const auto child = spaces.size();
                    spaces.push_back({nullptr, alias, map::no_space, child, true});
                    occupy(child, i);
                    parent = alias;
                }
            }
            map::membership_column_cuts cuts;
            cuts.build(spaces, parts);
            std::vector<std::size_t> visible;
            for (const auto& item : parts)
                cuts.carve(topology{}, item, [&](auto, auto, const map::membership_part*, const map::membership_part*) {
                    visible.push_back(item.owner);
                });
            REQUIRE(visible.size() == parts.size() - owners);
            for (std::size_t i = 0; i < visible.size(); ++i)
                CHECK(visible[i] == parts[owners + i].owner);
            const auto limit = 4 * parts.size() * (1 + std::bit_width(parts.size() - 1));
            CHECK(cuts.peak_nodes() <= limit);
            CHECK(cuts.reserved_nodes() <= 2 * limit);
        };
        SUBCASE("nested aliases") { ask(false); }
        SUBCASE("crossed owners") { ask(true); }
    }

    TEST_CASE("column comparisons grow with parts along a parent chain") {
        struct topology {
            [[nodiscard]] static bool ancestor(std::size_t, std::size_t) { return false; }
        };
        const auto ask = [](std::size_t count) {
            map::exact_value upper{};
            REQUIRE(map::exact_value::make(1, 1, upper) == map::exact_status::ok);
            std::vector<map::membership_space> spaces;
            std::vector<map::membership_part> parts;
            for (std::size_t row = 0; row < count; ++row) {
                spaces.push_back({nullptr, row == 0 ? map::no_space : row - 1, map::no_space, row, true});
                parts.push_back({row, row, {}, upper, {}, {}, map::no_space, map::no_space, {}, row, map::no_space});
            }
            map::membership_column_cuts cuts;
            cuts.build(spaces, parts);
            std::vector<std::size_t> pieces;
            for (const auto& part : parts)
                cuts.carve(topology{}, part, [&](auto, auto, const map::membership_part*, const map::membership_part*) {
                    pieces.push_back(part.owner);
                });
            REQUIRE(pieces.size() == 1);
            CHECK(pieces.front() == count - 1);
            return cuts.comparisons();
        };
        const auto small = ask(32);
        const auto large = ask(64);
        CHECK(large > 0);
        CHECK(large <= 3 * small);
    }

    TEST_CASE("the owners, cuts and spaces over one point are ordered by a sort") {
        const khaoz::fp::FpScope fp;
        for (const bool nested : {false, true}) {
            CAPTURE(nested);
            const grown_scene scene(nested ? 6 : 2, [&](auto& records, grown_scene& at) {
                for (std::size_t i = 0; i < many; ++i)
                    add_cave(records, at, i, nested ? std::optional{at.at("a-cave")} : std::nullopt);
            });
            const map::membership_cold_view cold(scene.view);
            const auto point = scene.centre();
            const auto frame = map::cold_presentation(fp, scene.view.scope, point);
            map::membership_cold_scratch scratch;
            map::membership_cold_result answer;
            map::query_cold_membership(cold, frame, point, {}, nullptr, false, false, scratch, answer);
            CHECK(answer.observation.status() == map::membership_status::ambiguous);
            CHECK(answer.observation.overlap_owners.size() >= many);
            CHECK(std::ranges::is_sorted(answer.observation.overlap_owners));
            CHECK(scratch.work.comparisons >= many);
            CHECK(scratch.work.comparisons < indexed(nested ? 4 * many : 2 * many));

            map::query_cold_membership(cold, frame, {}, {}, nullptr, true, false, scratch, answer);
            CHECK(answer.observation.status() == map::membership_status::resolved);
            CHECK(answer.column.size() >= many);
            CHECK(scratch.target_groups.comparisons() >= many - 1);
            CHECK(scratch.target_groups.comparisons() < indexed(2 * many));
        }
    }
}
