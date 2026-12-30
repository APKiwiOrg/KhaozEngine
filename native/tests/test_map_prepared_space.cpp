#include "common/fp_scope.hpp"
#include "map_prepared_space_fixture.hpp"
#include "map_trace_environment.hpp"
#include "worlddata/map/filled.hpp"

#include "map_ground_trace.hpp"
#include "map_grown_scene.hpp"
#include "worlddata/map/ground_query.hpp"
#include "worlddata/map/membership_byte_sizes.hpp"
#include "worlddata/map/membership_cold_geometry.hpp"
#include "worlddata/map/membership_cold_query.hpp"
#include "worlddata/map/membership_observer.hpp"
#include "worlddata/map/membership_prism.hpp"
#include "worlddata/map/roof_evaluation.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstdint>
#include <filesystem>
#include <fstream>
#include <optional>
#include <ostream>
#include <string>
#include <string_view>
#include <type_traits>
#include <utility>
#include <vector>

namespace {

namespace map = khaoz::worlddata::map;

std::string format(std::optional<map::exact_value> value) {
    return value ? std::to_string(value->numerator()) + "/" + std::to_string(value->denominator()) : "-";
}

std::string bit(bool value) { return value ? "1" : "0"; }

std::optional<map::exact_value> height(const khaoz::fp::FpScope& scope, const map::map_effective_view& view,
                                       const map::membership_prepared_view& scene,
                                       const map::membership_bound_plan& bound, map::exact_xz point) {
    if (bound.cell == map::no_membership_cell || bound.status != map::membership_status::resolved)
        return std::nullopt;
    if (bound.opening != map::no_membership_cell) {
        std::optional<map::exact_value> result;
        REQUIRE(map::membership_height(scope, scene.openings()[bound.opening].triangles.faces, point, result) ==
                map::exact_status::ok);
        return result;
    }
    const auto& cell = scene.cells().rows()[bound.cell];
    if (bound.legacy) {
        if (const auto pose = map::pose_for(cell.surface->pose)) {
            const auto validated = map::validate_ground(cell.surface->ground, *view.reads[cell.demand.read].payload);
            const auto sampled = map::posed_legacy_height(scope, std::get<map::validated_ground>(validated), *pose,
                                                          cell.demand.slot, point);
            return std::get<map::exact_value>(sampled);
        }
        const auto sampled =
            map::legacy_height_metres(cell.surface->ground, *view.reads[cell.demand.read].payload, point);
        REQUIRE(sampled.status == map::legacy_status::ok);
        map::exact_value answer;
        REQUIRE(map::exact_value::from_single(sampled.metres, answer) == map::exact_status::ok);
        return answer;
    }
    map::face_height answer;
    const auto& patch = scene.cells().patch(cell.patch);
    const auto found = map::ground_run_heights(patch.world(), cell.physical, point, {&answer, 1});
    return found.count == 0 ? std::nullopt : std::optional{answer.height};
}

void compare(std::string_view file, const std::vector<std::string>& rows) {
    std::ifstream from("fixtures/map/" + std::string(file), std::ios::binary);
    REQUIRE(from.is_open());
    std::string expected;
    for (const auto& row : rows) {
        REQUIRE(std::getline(from, expected));
        if (expected.ends_with('\r'))
            expected.pop_back();
        CHECK(row == expected);
    }
    CHECK(!std::getline(from, expected));
}

void record_trace(int seed, std::string_view fault, const auto& emit) {
    const khaoz::fp::FpScope scope;
    const map_space_tests::prepared_fixture fixture(seed, fault);
    const auto& view = fixture.view;
    auto built = map::membership_prepared_view::build(view);
    const auto* failure = std::get_if<map::membership_prepare_failure>(&built);
    INFO("seed " << seed << " " << fault << ", setup status "
                 << (failure == nullptr ? 0 : static_cast<int>(failure->status())));
    REQUIRE(failure == nullptr);
    const auto& scene = std::get<map::membership_prepared_view>(built);
    const auto indexed = scene.indexed_view();
    const auto record_index = map::membership_record_index::build(view, std::size_t{64} * 1024 * 1024);
    const auto& input = std::get<map::membership_record_index>(record_index);
    const auto plan = map::plan_membership_demands(indexed, input.witness_order(), std::size_t{64} * 1024 * 1024);
    const auto& demand = std::get<map::membership_demands>(plan);
    emit("inventory:" + std::to_string(scene.cells().patch_count()) + ":" + std::to_string(demand.cells) + ":" +
         std::to_string(demand.associations) + ":" + std::to_string(scene.prism_vertices()));

    for (std::size_t rank = 0; rank < scene.cells().rows().size(); ++rank) {
        const auto& cell = scene.cells().rows()[rank];
        const auto key = view.reads[cell.demand.read].key;
        const auto point = cell.centre;
        std::optional<map::exact_value> low, high;
        REQUIRE(map::membership_height(scope, cell.spans[0].faces, point, low) == map::exact_status::ok);
        REQUIRE(map::membership_height(scope, cell.spans[1].faces, point, high) == map::exact_status::ok);
        emit("cell:" + std::to_string(rank) + ":" + std::string(key.surface_id) + ":" + std::to_string(key.slot_x) +
             ":" + std::to_string(key.slot_z) + ":" + std::to_string(cell.demand.slot) + ":" +
             std::to_string(cell.physical.count) + ":" + format(point.x) + ":" + format(point.z) + ":" + format(low) +
             ":" + format(high));
        for (const auto& footprint : scene.footprints())
            for (const auto& table : footprint.bounds) {
                const auto& bound = table.plan(scope, indexed, scene.cells(), point);
                const auto opening =
                    bound.opening == map::no_membership_cell ? "-" : scene.openings()[bound.opening].record->id;
                emit("bound:" + std::string(footprint.record->id) + ":" +
                     std::to_string(static_cast<int>(bound.status)) + ":" +
                     (bound.cell == map::no_membership_cell ? "-1" : std::to_string(bound.cell)) + ":" +
                     bit(bound.validates_patch) + ":" + std::string(opening) + ":" +
                     std::string(bound.legacy ? map::legacy_exterior_policy : "-") + ":" +
                     format(height(scope, indexed, scene, bound, point)));
            }
    }
    if (fault == "pose-mixed" || fault == "pose-spans") {
        for (const auto id : {"ceiling", "floor"}) {
            const auto rows = scene.cells().rows();
            const auto chosen = std::ranges::find_if(
                rows, [&](const auto& row) { return row.surface->ground.id == id && row.physical.count == 2; });
            REQUIRE(chosen != rows.end());
            const auto& patch = scene.cells().patch(chosen->patch);
            const auto& world = patch.world();
            const auto first =
                std::ranges::lower_bound(world.faces, chosen->demand.slot, {}, &map::ground_face::slot_cell);
            const auto second = first + 1;
            const std::array one{first->a, first->b, first->c};
            const std::array two{second->a, second->b, second->c};
            std::array<map::exact_xz, 2> shared{};
            std::size_t matches = 0;
            for (const auto a : one)
                if (std::ranges::find(two, a) != two.end()) {
                    REQUIRE(matches < shared.size());
                    shared[matches++] = map::horizontal(world.exact[a]);
                }
            REQUIRE(matches == 2);
            map::exact_xz middle{};
            REQUIRE(shared[0].x.add(shared[1].x, middle.x) == map::exact_status::ok);
            REQUIRE(shared[0].z.add(shared[1].z, middle.z) == map::exact_status::ok);
            REQUIRE(middle.x.divide_by_positive(2, middle.x) == map::exact_status::ok);
            REQUIRE(middle.z.divide_by_positive(2, middle.z) == map::exact_status::ok);
            auto outside = middle;
            map::exact_value shift;
            REQUIRE(map::exact_value::make(16, 1, shift) == map::exact_status::ok);
            REQUIRE(outside.x.add(shift, outside.x) == map::exact_status::ok);
            const auto pose = map::pose_for(chosen->surface->pose);
            for (const auto point : {middle, outside}) {
                const auto span = map::surface_span_height(scope, map::filled(patch.physical).data(),
                                                           map::pose_ptr(pose), chosen->demand.slot, point, -7);
                emit("span:" + std::string(id) + ":" + format(std::get<std::optional<map::exact_value>>(span)));
            }
        }
    }
    for (const auto& portal : scene.portals())
        for (const auto point : fixture.portal_points) {
            const auto text = [&](std::span<const map::membership_portal_segment> segments) {
                const auto* found = portal.select(scope, segments, point);
                if (found == nullptr)
                    return std::string("-");
                std::optional<map::exact_value> value;
                REQUIRE(map::membership_height(scope, {&found->height, 1}, point, value) == map::exact_status::ok);
                auto result = format(value) + ",";
                for (std::size_t i = 0; i < found->cell_count; ++i) {
                    if (i != 0)
                        result += ',';
                    result += std::to_string(found->cells[i]);
                }
                return result;
            };
            emit("portal:" + std::string(portal.record->id) + ":" + bit(portal.ignored) + ":" +
                 bit(portal.incident(scope, point)) + ":" + text(portal.bottom) + ":" + text(portal.top));
        }
    for (const auto& prism : scene.prisms())
        for (const auto point : fixture.portal_points)
            emit("prism:" + std::string(scene.spaces()[prism.owner].record->id) + ":" +
                 std::string(scene.spaces()[prism.parent].record->id) + ":" + format(prism.lower) + ":" +
                 format(prism.upper) + ":" + bit(prism.contains(scope, point)));
}

// What keeps a view takes none that ends with the call.
template <typename View>
concept prepares_from = requires { map::membership_prepared_view::build(std::declval<View>()); };
static_assert(prepares_from<const map::map_effective_view&> && !prepares_from<map::map_effective_view>);
static_assert(!std::is_constructible_v<map::membership_cold_view, map::map_effective_view>);
static_assert(!std::is_constructible_v<map::membership_observer, map::membership_prepared_view>);
template <typename View>
concept context_from = requires(std::span<const map::membership_bound_request> requests) {
    map::membership_bound_context::prepare(std::declval<View>(), requests, map::membership_context_limits{});
};
static_assert(context_from<const map::map_effective_view&> && !context_from<map::map_effective_view>);

template <typename View>
concept query_from = requires { map::query_cold_membership(std::declval<View>(), {}); };
static_assert(query_from<const map::membership_cold_view&> && !query_from<map::membership_cold_view>);

template <typename View>
concept query_into_from = requires(map::membership_cold_scratch& scratch, map::membership_cold_result& result) {
    map::query_cold_membership(std::declval<View>(), {}, {}, {}, nullptr, false, false, scratch, result);
};
static_assert(query_into_from<const map::membership_cold_view&> && !query_into_from<map::membership_cold_view>);

#define BORROWS_FROM_LVALUE(accessor, ...)                                                                             \
    template <typename View>                                                                                           \
    concept accessor##_from = requires { std::declval<View>().accessor(__VA_ARGS__); };                                \
    static_assert(accessor##_from<const map::membership_cold_view&> && !accessor##_from<map::membership_cold_view>)
BORROWS_FROM_LVALUE(source);
BORROWS_FROM_LVALUE(indexed);
BORROWS_FROM_LVALUE(spaces);
BORROWS_FROM_LVALUE(ordered);
BORROWS_FROM_LVALUE(footprints);
BORROWS_FROM_LVALUE(portals);
BORROWS_FROM_LVALUE(prisms);
BORROWS_FROM_LVALUE(indoor_surfaces);
BORROWS_FROM_LVALUE(boundary, "floor", "canonical-floor");
BORROWS_FROM_LVALUE(prism_rings, std::declval<const khaoz::fp::FpScope&>(),
                    std::declval<const map::topology_record&>());
#undef BORROWS_FROM_LVALUE

} // namespace

TEST_SUITE("map_spaces") {

    TEST_CASE("the room record limit is answered after a window has prepared") {
        const khaoz::fp::FpScope fp;
        constexpr std::array cases{std::pair{256U, 4096}, std::pair{257U, 4096}, std::pair{257U, 3}, std::pair{1U, 3}};
        for (const auto& [rooms, corner_limit] : cases) {
            CAPTURE(rooms);
            CAPTURE(corner_limit);
            map_space_tests::grown_scene scene(6, [rooms](auto& records, auto& grown) {
                const auto first = std::get<map::prism_domain>(grown.find(records, "room-prism").value);
                const auto room = std::get<map::space_record>(grown.find(records, first.space.id).value);
                for (std::size_t i = 1; i < rooms; ++i) {
                    const auto space = grown.name(map_space_tests::numbered("other-room-", i));
                    auto prism = first;
                    prism.space = grown.at(space);
                    records.push_back({space, room});
                    records.push_back({grown.name(map_space_tests::numbered("other-prism-", i)), prism});
                }
            });
            scene.view.scope.limits.inspected_faces = corner_limit;
            scene.view.scope.limits.record_reads = 0;
            const auto built = map::membership_prepared_view::build(scene.view);
            REQUIRE(std::holds_alternative<map::membership_prepared_view>(built));
            const auto& view = std::get<map::membership_prepared_view>(built);
            map::membership_observer observer(view);
            const auto answer =
                observer.query(scene.view, map::cold_presentation(fp, scene.view.scope, scene.centre()));
            if (rooms == 256U) {
                CHECK(view.prisms().size() == rooms);
                CHECK(answer.status != map::membership_status::capacity_exceeded);
            } else {
                CHECK(view.prisms().empty());
                CHECK(view.cells().rows().empty());
                CHECK(answer.status == map::membership_status::capacity_exceeded);
                REQUIRE(answer.work_refusal.has_value());
                const bool vertices = rooms == 1;
                const std::string_view budget = vertices ? "MaxInspectedFaces" : "MaxMembershipRooms";
                const auto actual = vertices ? 4 : static_cast<std::int64_t>(rooms);
                const auto limit = vertices ? corner_limit : 256;
                const auto& refusal = map::filled(answer.work_refusal);
                CHECK(refusal.budget == budget);
                CHECK(refusal.actual == actual);
                CHECK(refusal.limit == limit);
                const auto strict = map::roof_evaluation_buffer::prepare({scene.view, {}, {}, true, false}, true);
                CHECK(strict.status() == map::roof_prepare_status::capacity_exceeded);
                CHECK_FALSE(strict.buffer);
                REQUIRE(strict.reason());
                const auto& detail = map::filled(strict.reason()).detail;
                CHECK(detail.budget().view() == budget);
                CHECK(detail.actual_count() == actual);
                CHECK(detail.limit() == limit);
            }
        }
    }

    TEST_CASE("room preparation admits sparse geometry within the face allowance") {
        const map_space_tests::prepared_fixture fixture(4, "pose-legacy");
        constexpr std::size_t face_limit = 15;
        std::size_t window_faces = 0;
        for (const auto& read : fixture.view.reads) {
            if (read.status != map::surface_patch_status::present)
                continue;
            const auto* surface = fixture.view.surface(read.key.surface_id);
            REQUIRE(surface != nullptr);
            REQUIRE(read.payload != nullptr);
            std::int64_t faces = 0;
            const auto validated = map::validated_ground::for_membership(surface->ground, *read.payload, faces);
            REQUIRE(std::holds_alternative<map::validated_ground>(validated));
            window_faces += static_cast<std::size_t>(faces);
        }
        REQUIRE(window_faces > face_limit);
        const auto bytes = map::membership_prepare_limits{}.bytes;
        const auto prepared = map::membership_prepared_view::build(fixture.view, {face_limit, bytes});
        CHECK(std::holds_alternative<map::membership_prepared_view>(prepared));

        const auto scene = map::roof_evaluation_buffer::prepare({fixture.view, {}, {bytes, face_limit}, true, false});
        CHECK(scene.status() == map::roof_prepare_status::complete_for_scope);
        REQUIRE(scene.buffer);
        REQUIRE(scene.counts);
        const auto& plan = map::filled(scene.counts).plan;
        CHECK(plan.physical_faces > 0);
        CHECK(plan.physical_faces + plan.span_faces + plan.chart_faces < face_limit);
    }

    TEST_CASE("an opening on an unselected patch takes one short row for a while") {
        const map_space_tests::prepared_fixture fixture(3);
        const auto index = map::membership_record_index::build(fixture.view, map::membership_prepare_limits{}.bytes);
        const auto& records = std::get<map::membership_record_index>(index);
        const auto view = records.bind(fixture.view);
        const auto opening = std::ranges::find_if(records.witness_order(), [](const map::topology_record* record) {
            return std::holds_alternative<map::horizontal_opening>(record->value);
        });
        REQUIRE(opening != records.witness_order().end());
        const std::array selected{*opening};
        const khaoz::fp::FpScope scope;
        map::membership_demands demands;
        const map::membership_inventory inventory;
        const auto cells = map::membership_cells::build(scope, view, inventory, demands, {});
        const auto& prepared = std::get<map::membership_cells>(cells);
        map::membership_prepare_limits limits{0, map::membership_byte_sizes::opening_plane};
        const auto openings = map::prepare_openings(scope, view, selected, inventory, demands, prepared, limits);
        CHECK(std::get<std::vector<map::membership_opening>>(openings).empty());
        CHECK(limits.bytes == map::membership_byte_sizes::opening_plane);
    }

    TEST_CASE("the part limit does not hide the first missing prism owner") {
        map::map_effective_view view{};
        view.witness.complete = true;
        const map::topology_record footprint{"footprint", map::space_footprint{}};
        map::prism_domain domain{};
        domain.upper_y = 1;
        const map::topology_record prism{"prism", domain};
        std::vector<const map::topology_record*> records(map::max_membership_parts, &footprint);
        records.push_back(&prism);
        const map::membership_space_index spaces(view, records);
        const auto result = map::measure_membership(view, records, spaces, map::count_membership(view, records));
        REQUIRE(std::holds_alternative<map::membership_prepare_failure>(result));
        CHECK(std::get<map::membership_prepare_failure>(result).status() == map::membership_prepare_status::invalid);
    }

    TEST_CASE("extra point demands refuse an invalid read or slot") {
        map_space_tests::prepared_fixture fixture(2);
        fixture.view.scope.minimum = {-1e6F, -1e6F};
        fixture.view.scope.maximum = {1e6F, 1e6F};
        const map::membership_cold_view cold(fixture.view);
        const khaoz::fp::FpScope fp;
        const auto point = fixture.centres.front();
        map::exact_value height;
        REQUIRE(map::exact_value::make(3, 2, height) == map::exact_status::ok);
        const map::exact_point world{point.x, height, point.z};
        const auto frame = map::cold_presentation(fp, fixture.view.scope, world);
        const auto control = map::query_cold_membership(cold, frame, world);
        REQUIRE(control.prepared);
        const auto& context = map::filled(control.prepared);
        const std::array invalid_demands{map::membership_cell_demand{0, -1}, map::membership_cell_demand{0, 4096},
                                         map::membership_cell_demand{fixture.view.reads.size(), 0}};
        for (const auto cell : invalid_demands) {
            CAPTURE(cell.read);
            CAPTURE(cell.slot);
            const std::array extra{map::membership_bound_request{cell, {}}};
            for (const auto* shared : {&context, static_cast<const map::membership_bound_context*>(nullptr)}) {
                const auto result = map::query_cold_membership(cold, frame, world, extra, shared, false, true);
                REQUIRE(result.observation.status() == map::membership_status::invalid);
            }
            map::membership_face_tally tally;
            const auto failure = map::count_membership_point_faces(context, extra, 4096, tally);
            REQUIRE(failure);
            CHECK(map::filled(failure).status() == map::membership_status::invalid);
        }
    }

    TEST_CASE("prepared cell ranks bounds spans and portal joints match C#" * doctest::test_suite("map_spaces_seeds")) {
        std::vector<std::string> rows{"case\tanswer"};
        std::vector<std::string> summary{"group\tcount\titems\tkinds\tsha256"};
        map_ground_tests::group group;
        map_ground_tests::words words;
        const auto dump = map_trace::environment("KE_MAP_SPACES_DUMP");
        std::ofstream details;
        if (dump)
            details.open(std::filesystem::path(*dump) / "prepared.native.tsv");
        constexpr int count = 64;
        constexpr std::array<std::pair<int, std::string_view>, 11> shapes{{{2, "wide-border"},
                                                                           {6, "twin-rooms"},
                                                                           {6, "alias-twins"},
                                                                           {6, "concave-room"},
                                                                           {1, "ceiling-other-context-limit"},
                                                                           {4, "pose-legacy"},
                                                                           {6, "pose-room"},
                                                                           {6, "pose-surfaces"},
                                                                           {7, "pose-mixed"},
                                                                           {6, "pose-record-namespace"},
                                                                           {10, "pose-spans"}}};
        constexpr int total = count + static_cast<int>(shapes.size());
        for (int index = 0; index < total; ++index) {
            const auto [seed, fault] =
                index < count ? std::pair{index, std::string_view{}} : shapes[static_cast<std::size_t>(index - count)];
            record_trace(seed, fault, [&](const std::string& answer) {
                auto row = std::to_string(index) + "\t" + answer;
                if (index < 3 || index >= count)
                    rows.push_back(row);
                if (details.is_open())
                    details << row << '\n';
                words.clear();
                words.text(row);
                group.add(words.digest());
            });
        }
        summary.push_back(group.row("prepared", total));
        compare("space-prepared-cases.tsv", rows);
        compare("space-prepared-groups.tsv", summary);
    }

    TEST_CASE("posed fallback charts consume four faces before physical compilation") {
        const khaoz::fp::FpScope scope;
        const map_space_tests::prepared_fixture fixture(4, "pose-legacy");
        const auto prepare = [&](std::size_t limit) {
            auto measured = map::membership_preparation::measure(fixture.view, {}, true);
            REQUIRE(std::holds_alternative<map::membership_preparation>(measured));
            auto& stages = std::get<map::membership_preparation>(measured);
            REQUIRE_FALSE(stages.preflight(scope));
            map::membership_demand_counts counts{};
            REQUIRE_FALSE(stages.plan(&counts));
            CHECK(counts.chart_faces == 4);
            CHECK(counts.physical_faces == 10);
            map::membership_face_allowance faces(limit);
            return std::move(stages).finish(scope, &faces);
        };
        const auto below = prepare(3);
        const auto& refused = std::get<map::membership_prepare_failure>(below);
        REQUIRE(refused.faces);
        CHECK(map::filled(refused.faces).asked == 4);
        CHECK(map::filled(refused.faces).used == 0);
        CHECK(map::filled(refused.faces).limit == 3);

        const auto at = prepare(4);
        const auto& next = std::get<map::membership_prepare_failure>(at);
        REQUIRE(next.faces);
        CHECK(map::filled(next.faces).used == 4);
        CHECK(map::filled(next.faces).asked > 0);

        CHECK(std::holds_alternative<map::membership_prepared_view>(prepare(14)));
        const auto over = prepare(13);
        const auto& cumulative = std::get<map::membership_prepare_failure>(over);
        REQUIRE(cumulative.faces);
        CHECK(map::filled(cumulative.faces).used == 4);
        CHECK(map::filled(cumulative.faces).asked == 10);
    }

    TEST_CASE("portals with the same anchored band share its prepared segments") {
        const map_space_tests::prepared_fixture fixture(2, "reused-bands");
        const auto result = map::membership_prepared_view::build(fixture.view);
        REQUIRE(std::holds_alternative<map::membership_prepared_view>(result));
        const auto portals = std::get<map::membership_prepared_view>(result).portals();
        REQUIRE(portals.size() == 2);
        REQUIRE_FALSE(portals[0].bottom.empty());
        REQUIRE(portals[0].bottom.size() == portals[1].bottom.size());
        CHECK(portals[0].bottom.data() == portals[1].bottom.data());
        CHECK(portals[0].top.data() == portals[1].top.data());

        // The planner works the two bands out once each, not once for each portal.
        auto measured = map::membership_preparation::measure(fixture.view, {}, true);
        REQUIRE(std::holds_alternative<map::membership_preparation>(measured));
        map::membership_demand_counts counts;
        REQUIRE(!std::get<map::membership_preparation>(measured).plan(&counts));
        CHECK(counts.resolved_bands == 2);
    }

    TEST_CASE("a repeated cold opening cell consumes its face allowance once") {
        const map_space_tests::prepared_fixture fixture(1);
        const auto& view = fixture.view;
        const auto found =
            std::ranges::find_if(view.records, [](const auto& record) { return record.reference.id == "opening"; });
        REQUIRE(found != view.records.end());
        const auto* row = view.record(found->reference).record;
        REQUIRE(row != nullptr);
        const auto& opening = std::get<map::horizontal_opening>(row->value);
        const auto* read = view.read(opening.patch);
        REQUIRE(read != nullptr);
        const map::membership_cell_demand demand{static_cast<std::size_t>(read - view.reads.data()),
                                                 opening.slot_cells.front()};
        const map::membership_bound_request request{demand, found->reference};
        const std::array demands{request, request};
        const auto prepared = map::membership_bound_context::prepare(view, demands, {1, 2});
        REQUIRE(std::holds_alternative<map::membership_bound_context>(prepared));
        const auto& context = std::get<map::membership_bound_context>(prepared);
        const auto* faces = context.opening(found->reference, demand);
        REQUIRE(faces != nullptr);
        CHECK(faces->faces.size() == 2);
    }

    TEST_CASE("an admitted posed ring takes no memory beside its corners") {
        namespace charge = map::membership_byte_sizes;
        const khaoz::fp::FpScope scope;
        const map_space_tests::prepared_fixture fixture(6, "concave-room");
        const map::membership_cold_view view(fixture.view);
        const auto& prism = std::get<map::prism_domain>(view.prisms().front()->value);
        const map::resource_pose pose({0.25, 0, 0.5, 0, 1});
        REQUIRE_FALSE(map::check_prism_domain(scope, prism.footprint, &pose));
        const auto corners = prism.footprint.rings.front().size() * (charge::exact_xz + charge::polygon_edge);
        const auto retained = charge::polygon + corners;
        map::membership_byte_refusal bytes;
        const auto made = map::prepare_prism_rings(scope, prism.footprint, retained, false, &pose, &bytes);
        REQUIRE(std::holds_alternative<map::membership_prism_rings>(made));
        CHECK_FALSE(bytes);
        CHECK(std::get<map::membership_prism_rings>(made).bytes() == retained);
        const auto failed = map::prepare_prism_rings(scope, prism.footprint, retained - 1, false, &pose, &bytes);
        REQUIRE(std::holds_alternative<map::membership_prepare_failure>(failed));
        CHECK(std::get<map::membership_prepare_failure>(failed).status() ==
              map::membership_prepare_status::capacity_exceeded);
        REQUIRE(bytes);
        CHECK(map::filled(bytes).asked == corners);
        CHECK(map::filled(bytes).remaining == corners - 1);
    }

    TEST_CASE("the ceiling check takes a row for each patch it meets") {
        const khaoz::fp::FpScope scope;
        const map_space_tests::prepared_fixture fixture(1, "ceiling-other-context-limit");
        const auto built = map::membership_prepared_view::build(fixture.view);
        REQUIRE(std::holds_alternative<map::membership_prepared_view>(built));
        const auto& scene = std::get<map::membership_prepared_view>(built);
        const auto index = map::membership_record_index::build(fixture.view, map::membership_prepare_limits{}.bytes);
        const auto& records = std::get<map::membership_record_index>(index);
        const auto view = records.bind(fixture.view);
        const auto planned =
            map::plan_membership_demands(view, records.witness_order(), map::membership_prepare_limits{}.bytes);
        const auto& bounds = std::get<map::membership_demands>(planned).bounds;
        REQUIRE(bounds.size() == 1);
        const auto& cells = bounds.front().cells;
        namespace charge = map::membership_byte_sizes;
        const auto& footprint = std::get<map::space_footprint>(bounds.front().footprint->value);
        const auto held =
            footprint.slot_cells.size() * charge::cell_polygon + (cells[0].size() + cells[1].size()) * charge::bound;
        map::membership_byte_refusal refused;
        const auto prepare = [&](std::size_t& bytes, map::membership_geometry_counts* counts) {
            return map::prepare_footprint(scope, view, bounds.front(), scene.cells(), scene.openings(), {}, bytes,
                                          &refused, counts);
        };
        map::membership_geometry_counts counts;
        auto bytes = map::membership_prepare_limits{}.bytes;
        REQUIRE(std::holds_alternative<map::membership_footprint>(prepare(bytes, &counts)));
        CHECK(bytes == map::membership_prepare_limits{}.bytes - held);
        REQUIRE(counts.ceiling_read_writes > 0);
        constexpr auto row = charge::rank + charge::tree_links;
        const auto enough = held + (counts.ceiling_read_writes + 1) * row;
        bytes = enough;
        CHECK(std::holds_alternative<map::membership_footprint>(prepare(bytes, nullptr)));
        CHECK_FALSE(refused);
        CHECK(bytes == enough - held);
        bytes = enough - 1;
        const auto limited = prepare(bytes, nullptr);
        const auto* failure = std::get_if<map::membership_prepare_failure>(&limited);
        REQUIRE(failure != nullptr);
        CHECK(failure->status() == map::membership_prepare_status::capacity_exceeded);
        REQUIRE(refused);
        CHECK(map::filled(refused).asked == row);
        CHECK(map::filled(refused).remaining == row - 1);
    }

    TEST_CASE("prepared-scene refusals match C# preflight") {
        constexpr std::array<std::pair<int, std::string_view>, 33> cases{{
            {0, "incomplete"},
            {1, "present-opening"},
            {2, "missing-space"},
            {3, "missing-storey"},
            {6, "wrong-parent"},
            {9, "prism-precision"},
            {12, "pair-capacity"},
            {6, "null-instance"},
            {1, "ceiling-unnamed-opening"},
            {1, "chain-vertical"},
            {2, "chain-twice"},
            {2, "crowded-then-bad"},
            {2, "bad-then-crowded"},
            {1, "opening-wrong-kind"},
            {1, "opening-missing"},
            {1, "opening-unreferenced"},
            {2, "chain-mid"},
            {2, "chain-other-surface"},
            {2, "chain-twice-mid"},
            {2, "far-unloaded"},
            {1, "ceiling-unknown-surface"},
            {1, "ceiling-other-surface"},
            {1, "ceiling-other-empty"},
            {1, "ceiling-other-paint"},
            {2, "face-limit"},
            {2, "face-limit-plus-one"},
            {2, "face-limit-then-bad"},
            {2, "face-limit-plus-one-then-bad"},
            {2, "pose-cell-limit"},
            {2, "pose-cell-below"},
            {6, "pose-prism-edge-order"},
            {6, "prism-height-local"},
            {6, "pose-prism-height"},
        }};
        std::vector<std::string> rows{"case\tseed\tstatus\tnative-status\tdetail"};
        for (const auto& [seed, fault] : cases) {
            map_space_tests::prepared_fixture fixture(seed, fault);
            if (fault == "pair-capacity")
                fixture.view.scope.limits.inspected_faces = 4096;
            fixture.view.scope.minimum = {-1e6F, -1e6F};
            fixture.view.scope.maximum = {1e6F, 1e6F};
            const auto built = map::membership_prepared_view::build(fixture.view, {}, fault != "incomplete");
            const auto* refusal = std::get_if<map::membership_prepare_failure>(&built);
            INFO("seed " << seed << " " << fault);
            if (fault.starts_with("face-limit")) {
                const auto& patch = fixture.view.reads.back();
                const auto* surface = fixture.view.surface(patch.key.surface_id);
                REQUIRE(surface != nullptr);
                REQUIRE(patch.payload != nullptr);
                std::int64_t faces = 0;
                static_cast<void>(map::validated_ground::for_membership(surface->ground, *patch.payload, faces));
                CHECK(faces == (fault.find("plus-one") == std::string_view::npos ? 65'536 : 65'537));
                if (fault == "face-limit") {
                    CHECK(refusal == nullptr);
                    if (refusal == nullptr) {
                        rows.push_back("face-limit\t2\tCompleteForScope\tCompleteForScope\t-");
                        continue;
                    }
                }
            }
            if (fault == "pair-capacity") {
                REQUIRE(refusal == nullptr);
                const auto& prepared = std::get<map::membership_prepared_view>(built);
                map::membership_observer observer(prepared);
                const auto centre = fixture.centres[0];
                const auto seen = observer.query(fixture.view, {{}, centre.x.to_single(), 1.5F, centre.z.to_single()});
                CHECK(seen.status == map::membership_status::capacity_exceeded);
                REQUIRE(seen.work_refusal);
                const auto& finding = map::filled(seen.work_refusal);
                rows.push_back("pair-capacity\t12\tCompleteForScope\tCompleteForScope\tobserved|CapacityExceeded|" +
                               std::string(finding.budget) + "|" + std::to_string(finding.actual) + "|" +
                               std::to_string(finding.limit));
                continue;
            }
            if (fault == "ceiling-other-surface" || fault == "ceiling-other-empty") {
                REQUIRE(refusal == nullptr);
                const auto& prepared = std::get<map::membership_prepared_view>(built);
                map::membership_observer observer(prepared);
                const auto observe = [&](map::exact_xz at) {
                    const auto seen = observer.query(fixture.view, {{}, at.x.to_single(), 1.5F, at.z.to_single()});
                    return "observed|" + std::to_string(static_cast<int>(seen.status)) + "|" +
                           std::string(seen.space.value_or("-"));
                };
                auto detail = observe(fixture.centres[0]);
                if (fault == "ceiling-other-surface")
                    detail += "|" + observe(fixture.centres[1]);
                rows.push_back(std::string(fault) + "\t" + std::to_string(seed) +
                               "\tCompleteForScope\tCompleteForScope\t" + detail);
                continue;
            }
            if (refusal == nullptr) {
                rows.push_back(std::string(fault) + "\t" + std::to_string(seed) +
                               "\tCompleteForScope\tCompleteForScope\t-");
                continue;
            }
            std::string_view status;
            switch (refusal->status()) {
            case map::membership_prepare_status::invalid:
                status = "Invalid";
                break;
            case map::membership_prepare_status::capacity_exceeded:
                status = "CapacityExceeded";
                break;
            case map::membership_prepare_status::not_representable:
                status = "NotRepresentable";
                break;
            default:
                FAIL("unexpected preparation status");
            }
            const auto managed_status = refusal->reason() ? "Thrown" : status;
            const auto detail = refusal->reason() ? map_space_tests::refusal_row(*refusal->reason()) : "-";
            rows.push_back(std::string(fault) + "\t" + std::to_string(seed) + "\t" + std::string(managed_status) +
                           "\t" + std::string(status) + "\t" + detail);
        }
        compare("space-prepared-refusals.tsv", rows);
    }

} // TEST_SUITE
