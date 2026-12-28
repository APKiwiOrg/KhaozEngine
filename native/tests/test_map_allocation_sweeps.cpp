#include "common/fp_scope.hpp"
#include "map_allocation_sweep.hpp"
#include "map_plant_reviewed_case.hpp"
#include "map_prepared_roof_fixture.hpp"
#include "worlddata/map/filled.hpp"
#include "worlddata/map/membership_cold_geometry.hpp"
#include "worlddata/map/plant_instances.hpp"
#include "worlddata/map/support_selection.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <barrier>
#include <memory>
#include <optional>
#include <ostream>
#include <span>
#include <string>
#include <string_view>
#include <thread>
#include <utility>
#include <variant>
#include <vector>

namespace {

namespace map = khaoz::worlddata::map;
using map_space_tests::swept;
using map_space_tests::swept_answer;

std::string ratio(map::exact_value value) {
    return std::to_string(value.numerator()) + "/" + std::to_string(value.denominator());
}

std::string list(std::span<const std::string_view> values) {
    std::string row;
    for (const auto value : values)
        row.append(value).append(",");
    return row;
}

std::string part(const map::membership_occupied_part& of) {
    return std::string(of.space) + ":" + std::string(of.owner) + ":" + ratio(of.lower) + ":" +
           (of.upper ? ratio(*of.upper) : "-") + ":" + std::string(of.floor.digest) + ":" +
           std::string(of.ceiling.digest) + ":" + list(of.path);
}

swept_answer read_membership(const map::membership_cold_result& answer) {
    const auto& seen = answer.observation;
    auto rest = std::string(seen.space.value_or("-")) + ";" + list(seen.parents) + ";" + list(seen.domain_keys) + ";" +
                list(seen.overlap_owners) + ";" + (seen.selected ? part(*seen.selected) : "-");
    for (const auto& row : answer.column)
        rest.append(";").append(part(row));
    return swept(seen, rest);
}

swept_answer read_support(const map::support_outcome& answer) {
    const auto& chosen = answer.result;
    return swept(chosen, std::string(chosen.space.value_or("-")) + ";" + list(chosen.overlap_owners) + ";" +
                             std::string(chosen.face ? chosen.face->owner : "-") + ";" +
                             std::to_string(chosen.world_y) + ";" + std::to_string(answer.candidates.size()));
}

/// A scene whose questions a cold view answers. Every direct exit of a query has one here.
struct cold_scene {
    cold_scene(int seed, std::string_view fault, map::space_query_limits limits = {})
        : fixture(seed, fault.starts_with("incomplete") || fault == "frozen" ? "" : fault, limits) {
        auto& view = fixture.view;
        view.scope.minimum = {-1e6F, -1e6F};
        view.scope.maximum = {1e6F, 1e6F};
        if (fault == "incomplete-outside") {
            view.has_effective_context = false;
            view.status = map::space_acquire_status::incomplete;
            unavailable[0] = {"patch", view.reads.front().key, map::surface_patch_status::unloaded};
            view.unavailable = unavailable;
        }
        if (fault == "frozen") {
            records.assign(view.records.begin(), view.records.end());
            const auto prism = std::ranges::find(records, std::string_view{"room-prism"},
                                                 [](const auto& row) { return row.reference.id; });
            REQUIRE(prism != records.end());
            prism->pose = map::space_pose{1'001'000, 0, 0, 0, 1};
            view.records = records;
        }
        REQUIRE(map::exact_value::make(3, 2, point.y) == map::exact_status::ok);
        point.x = fixture.centres[0].x;
        point.z = fixture.centres[0].z;
        if (fault == "incomplete-outside")
            REQUIRE(map::exact_value::make(4096, 1, point.x) == map::exact_status::ok);
    }

    [[nodiscard]] auto view() const {
        return [this] { return std::make_unique<map::membership_cold_view>(fixture.view); };
    }

    map_space_tests::prepared_fixture fixture;
    std::array<map::space_unavailable, 1> unavailable{};
    std::vector<map::space_record_read> records;
    map::exact_point point;
};

map::space_query_limits shallow() {
    map::space_query_limits limits;
    limits.record_depth = 0;
    return limits;
}

} // namespace

TEST_SUITE("map_space_allocations") {

    TEST_CASE("every room question names a failed allocation and answers whole the next time") {
        const khaoz::fp::FpScope fp;
        struct question {
            int seed;
            std::string_view fault;
            map::membership_status status;
        };
        using enum map::membership_status;
        for (const auto& [seed, fault, status] :
             {question{2, "", resolved}, question{6, "nested-room", resolved}, question{6, "frozen", not_representable},
              question{6, "pose-prism-later-record", resolved}, question{6, "prism-cycle", invalid},
              question{6, "deep-rooms", capacity_exceeded}, question{2, "competing", ambiguous},
              question{2, "incomplete-outside", missing_geometry},
              question{1, "ceiling-unnamed-opening", missing_geometry}}) {
            INFO("seed " << seed << " " << fault);
            const cold_scene scene(seed, fault, fault == "deep-rooms" ? shallow() : map::space_query_limits{});
            const auto frame = map::cold_presentation(fp, scene.fixture.view.scope, scene.point);
            const map::membership_cold_view kept(scene.fixture.view);
            const auto first = map::query_cold_membership(kept, frame, scene.point);
            CHECK(first.observation.status() == status);
            if (fault == "frozen") {
                // The managed reason and operation of the same prism, as the point refusals record them.
                const auto& reason = map::filled(first.observation.reason()).detail;
                CHECK(reason.reason == map::refusal_reason::value_outside_range);
                CHECK(reason.operation().view() == "Freeze");
            }
            const auto point = [&](const map::membership_cold_view& view) {
                return map::query_cold_membership(view, frame, scene.point);
            };
            const auto column = [&](const map::membership_cold_view& view) {
                return map::query_cold_membership(view, frame, {}, {}, nullptr, true);
            };
            map_space_tests::sweep_allocations(scene.view(), point, read_membership);
            map_space_tests::sweep_allocations(scene.view(), column, read_membership);
        }
    }

    TEST_CASE("two workers meet one room slot while one of them runs out of memory") {
        const khaoz::fp::FpScope fp;
        const cold_scene scene(6, "pose-prism-later-record");
        const auto frame = map::cold_presentation(fp, scene.fixture.view.scope, scene.point);
        const auto ask = [&](const map::membership_cold_view& view) {
            const khaoz::fp::FpScope own;
            return read_membership(map::query_cold_membership(view, frame, scene.point));
        };
        const auto fresh = scene.view();
        const auto alone = fresh();
        const auto begin = khaoz::test::scalar_allocations();
        const auto whole = ask(*alone);
        const auto allocations = khaoz::test::scalar_allocations() - begin;
        REQUIRE_FALSE(whole.out_of_memory);
        std::size_t refused = 0;
        for (std::size_t allowed = 0; allowed < allocations; ++allowed) {
            CAPTURE(allowed);
            const auto shared = fresh();
            swept_answer poor{}, rich{};
            std::barrier start(2);
            {
                const std::jthread other([&] {
                    start.arrive_and_wait();
                    rich = ask(*shared);
                });
                start.arrive_and_wait();
                khaoz::test::fail_allocation_after(allowed);
                const auto answer = map::query_cold_membership(*shared, frame, scene.point);
                khaoz::test::cancel_allocation_failure();
                poor = read_membership(answer);
            }
            // The failure belongs to one worker. The other one and every later question get the whole answer.
            CHECK(rich.text == whole.text);
            CHECK((poor.out_of_memory ? poor.full_capacity : poor.text == whole.text));
            CHECK(ask(*shared).text == whole.text);
            refused += poor.out_of_memory ? 1U : 0U;
        }
        CHECK(refused != 0);
    }

    TEST_CASE("a boundary that cannot be written names a failed allocation and refuses whole the next time") {
        const map_space_tests::prepared_fixture fixture(1);
        const auto* witness = fixture.view.record_witness("opening");
        REQUIRE(witness != nullptr);
        // A digest of an opening without cells is refused. The fixture owns the record.
        // NOLINTNEXTLINE(cppcoreguidelines-pro-type-const-cast)
        auto& record = const_cast<map::topology_record&>(*fixture.view.record(witness->reference).record);
        std::get<map::horizontal_opening>(record.value).slot_cells = {};
        const auto view = [&] { return std::make_unique<map::membership_cold_view>(fixture.view); };
        const auto ask = [](const map::membership_cold_view& of) {
            return of.boundary("opening", "canonical-ceiling");
        };
        map_space_tests::sweep_allocations(view, ask, [](const map::membership_boundary_result& boundary) {
            REQUIRE(std::holds_alternative<map::membership_cold_failure>(boundary));
            return swept(std::get<map::membership_cold_failure>(boundary), "");
        });
    }

    TEST_CASE("every support question names a failed allocation and answers whole the next time") {
        const khaoz::fp::FpScope fp;
        for (const auto& [seed, fault] : {std::pair{2, std::string_view{}},
                                          {6, ""},
                                          {2, "independent-tie"},
                                          {2, "competing"},
                                          {2, "incomplete-outside"},
                                          {6, "prism-cycle"}}) {
            INFO("seed " << seed << " " << fault);
            const cold_scene scene(seed, fault);
            map::support_request request{
                map::cold_presentation(fp, scene.fixture.view.scope, scene.point), {}, {}, {}, 2, 2, {}};
            const auto choose = [&](const map::membership_cold_view& view) {
                return map::select_support(view, request, false, scene.point);
            };
            const auto named = [&](const map::membership_cold_view& view) {
                auto on_floor = request;
                on_floor.surface = "floor";
                return map::select_support(view, on_floor, true, scene.point);
            };
            if (fault == "independent-tie")
                request.space = "a-cave";
            map_space_tests::sweep_allocations(scene.view(), choose, read_support);
            map_space_tests::sweep_allocations(scene.view(), named, read_support);
        }
    }

    TEST_CASE("every room preparation names a failed allocation and prepares the next time") {
        for (const auto& [seed, fault] : {std::pair{1, std::string_view{"chain-vertical"}},
                                          {2, "reused-bands"},
                                          {6, "pose-room"},
                                          {6, "pose-prism-later-record"},
                                          {6, "pose-prism-edge-order"},
                                          {1, "ceiling-unnamed-opening"},
                                          {1, "opening-missing"},
                                          {2, "chain-mid"}}) {
            INFO("seed " << seed << " " << fault);
            const map_space_tests::prepared_fixture fixture(seed, fault);
            const auto view = [&] { return std::make_unique<map::map_effective_view>(fixture.view); };
            const auto build = [](const map::map_effective_view& of) {
                return map::membership_prepared_view::build(of);
            };
            map_space_tests::sweep_allocations(view, build, [](const auto& built) {
                if (const auto* failure = std::get_if<map::membership_prepare_failure>(&built))
                    return swept(*failure, "");
                const auto& scene = std::get<map::membership_prepared_view>(built);
                return swept_answer{std::to_string(scene.cells().rows().size()) + ":" +
                                        std::to_string(scene.portals().size()) + ":" +
                                        std::to_string(scene.prisms().size()),
                                    false, false};
            });
        }
    }
}

TEST_SUITE("map_roof_allocations") {

    TEST_CASE("every roof question names a failed allocation and answers whole the next time") {
        for (const auto& [seed, geometry] : {std::pair{6, std::string_view{}}, {1, "chain-vertical"}}) {
            INFO("seed " << seed << " " << geometry);
            map_space_tests::prepared_roof_fixture fixture(seed, geometry);
            fixture.spaces.view.scope.minimum = {-1e6F, -1e6F};
            fixture.spaces.view.scope.maximum = {1e6F, 1e6F};
            const map::roof_scene scene{fixture.spaces.view, fixture.intent(), {}, true, false};
            const auto point = fixture.points().front();
            const auto same = [&] { return &scene; };
            map_space_tests::sweep_allocations(
                same, [](const map::roof_scene& of) { return map::roof_evaluation_buffer::prepare(of); },
                [](const map::roof_prepare_result& result) {
                    return swept(result, result.counts ? std::to_string(result.counts->header.bytes) : "-");
                });
            const auto read = [](const map::roof_policy_result& result) {
                // Rows made of an interrupted answer would look like a decision.
                if (result.out_of_memory())
                    CHECK(result.rows.empty());
                auto rest = std::string(result.space.value_or("-"));
                for (const auto& row : result.rows)
                    rest.append(row.colour_visible ? "1" : "0").append(row.cast_shadows ? "1" : "0");
                return swept(result, rest);
            };
            map_space_tests::sweep_allocations(
                same,
                [&](const map::roof_scene& of) { return evaluate_roof_policy(of, point, map::roof_mode::automatic); },
                read);
            fixture.spaces.view.has_effective_context = true;
            const map::roof_resources resources{"effective", fixture.intent()};
            const map::roof_acquisition acquired{fixture.spaces.view, "effective"};
            map_space_tests::sweep_allocations([&] { return &acquired; },
                                               [&](const map::roof_acquisition& of) {
                                                   return evaluate_roof_policy(resources, of, point,
                                                                               map::roof_mode::automatic);
                                               },
                                               read);
        }
    }
}

TEST_SUITE("map_plant_allocations") {

    TEST_CASE("every plant question names a failed allocation and answers whole the next time") {
        const khaoz::fp::FpScope scope;
        for (const std::string_view name : {"plain", "posed-floor", "room-without-alias", "opening-after-budget"}) {
            INFO(name);
            const map_plant_tests::reviewed_case fixture(name);
            const auto same = [&] { return &fixture.view; };
            const auto out_of_memory = [](const auto& refusal) {
                return refusal == std::optional{map::refusal_reason::out_of_memory};
            };
            map_space_tests::sweep_allocations(
                same,
                [&](const map::plant_chunk_view& of) {
                    // The cell proof is optional and its memory may be refused without a word.
                    return map::plant_ground::prepare(scope, of, false);
                },
                [&](const std::variant<map::plant_ground, map::plant_failure>& prepared) {
                    const auto* failure = std::get_if<map::plant_failure>(&prepared);
                    const auto status = failure ? failure->status : map::plant_status::complete;
                    return swept_answer{std::to_string(static_cast<int>(status)),
                                        failure != nullptr && out_of_memory(failure->refusal),
                                        status == map::plant_status::capacity_exceeded};
                },
                map_space_tests::sweep_buffers::optional);
        }
    }
}
