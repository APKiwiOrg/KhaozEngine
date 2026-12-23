#include "worlddata/tiles/clearance_query.hpp"

#include "common/fp_scope.hpp"
#include "tiles_clearance_fixture.hpp"
#include "tiles_format_replay.hpp"
#include "tiles_inventory.hpp"
#include "tiles_manifest_frame.hpp"
#include "tiles_outcome_rows.hpp"
#include "tiles_placement_replay.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_rule_fixture.hpp"
#include "tiles_world_replay.hpp"
#include "worlddata/tiles/list_sort.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <optional>
#include <ostream>
#include <span>
#include <stdexcept>
#include <string>
#include <string_view>
#include <utility>
#include <variant>
#include <vector>

#include <doctest/doctest.h>

namespace khaoz::worlddata::tiles::trace {
namespace {

/// What the source of a scene gives for one reference.
struct mesh_source {
    std::u16string reference;
    std::variant<test::mesh_input, acquisition_fault> given;
};

mesh_source read_source(row_reader& input) {
    mesh_source source{required_row(ordinal_key(required_row(read_text(input)))), {}};
    switch (const auto outcome = input.word(); outcome) {
    case 0:
        source.given = read_mesh(input);
        break;
    case 2:
        source.given = acquisition_fault::missing;
        break;
    case 3:
        source.given = acquisition_fault::null_success;
        break;
    case 4:
        source.given = acquisition_fault::argument_failure;
        break;
    default:
        throw std::runtime_error("Unknown source outcome " + std::to_string(outcome));
    }
    return source;
}

/// A placement world, the settings, the texts of each archetype, then the tags of each object.
test::product_input read_rule_world(row_reader& input) {
    auto world = read_placement_world(input);
    world.header.clearance_action = block_action::replace;
    auto& settings = world.header.clearance.emplace();
    settings.mesh_root = std::string("meshes");
    settings.cell_size = single(input);
    settings.waiver_tag = read_text(input);
    auto& rules = settings.rules.emplace();
    for (auto left = input.count(16); left > 0; --left) {
        auto& rule = rules.emplace_back().emplace();
        rule.name = read_text(input);
        rule.subject_tags = read_tags(input);
        rule.obstacle_tags = read_tags(input);
        rule.tolerance = single(input);
    }
    auto catalog = test::taken(std::move(world.catalog));
    for (auto& archetype : catalog.archetypes) {
        archetype.id = read_text(input);
        archetype.mesh_ref = read_text(input);
        archetype.tags = read_tags(input);
    }
    world.catalog = std::move(catalog);
    for (auto& body : world.residents)
        for (auto& object : body.objects)
            if (object)
                object->tags = read_tags(input);
    return world;
}

/// A plan and one input for each of its resources, which borrow the sources.
struct planned_scene {
    clearance_plan plan;
    std::vector<mesh_source> sources;

    [[nodiscard]] std::vector<clearance_mesh_input> inputs() const {
        std::vector<clearance_mesh_input> inputs;
        for (const auto& resource : plan.resources) {
            const auto source = std::ranges::find(sources, resource.reference, &mesh_source::reference);
            REQUIRE(source != sources.end());
            if (const auto* mesh = std::get_if<test::mesh_input>(&source->given))
                inputs.emplace_back(mesh->view());
            else
                inputs.emplace_back(std::get<acquisition_fault>(source->given));
        }
        return inputs;
    }
};

void add_id(manifest_frame& rows, std::uint32_t id, std::int64_t value) {
    rows.number(id, field_type::i64, std::optional(value));
}

void add_text(manifest_frame& rows, std::uint32_t id, const nullable_manifest_text& text) {
    rows.units(id, little_endian(required_row(ordinal_key(required_row(text)))));
}

/// Adds the fields of one issue, with every identifier read through the plan.
class issue_rows {
  public:
    issue_rows(manifest_frame& rows, const clearance_plan& plan) : rows_(rows), plan_(plan) {}

    void operator()(const rule_issue& issue) const {
        add_kind(1);
        add_text(rows_, 3, rule(issue.rule).name);
        rows_.present_row(4, issue.side == rule_side::obstacle);
    }

    void operator()(const mesh_issue& issue) const {
        const auto& piece = plan_.pieces.at(issue.piece);
        add_kind(2);
        add_text(rows_, 5, piece.archetype->id);
        rows_.units(6, piece.resource ? std::optional(little_endian(plan_.resources.at(*piece.resource).reference))
                                      : std::nullopt);
        const auto* source = std::get_if<acquisition_fault>(&issue.fault);
        const auto* refused = std::get_if<refused_geometry>(&issue.fault);
        const auto* oversized = std::get_if<oversized_solid>(&issue.fault);
        const int reason = source ? 2 + static_cast<int>(*source) : refused ? 5 : oversized ? 6 : 1;
        rows_.number(7, field_type::u8, std::optional(static_cast<std::uint8_t>(reason)));
        rows_.number(8, field_type::i64, oversized ? std::optional(oversized->requested_cells) : std::nullopt);
        const auto [fault, element] = refused ? *refused : refused_geometry{mesh_fault::none, 0};
        add_mesh_fault(rows_, 9, fault, element);
    }

    void operator()(const overlap_issue& issue) const {
        const auto &subject = *plan_.objects.at(issue.subject).object,
                   &obstacle = *plan_.objects.at(issue.obstacle).object;
        add_kind(3);
        add_text(rows_, 3, rule(issue.rule).name);
        rows_.signed_word(11, issue.region.rx);
        rows_.signed_word(12, issue.region.rz);
        rows_.signed_word(13, subject.x);
        rows_.signed_word(14, subject.z);
        rows_.signed_word(15, subject.plane);
        add_id(rows_, 16, subject.id);
        add_id(rows_, 17, obstacle.id);
        rows_.number(18, field_type::f32, std::optional(issue.depth));
    }

  private:
    void add_kind(std::uint8_t kind) const { rows_.number(2, field_type::u8, std::optional(kind)); }

    [[nodiscard]] const clearance_rule& rule(std::size_t index) const {
        return required_row(required_row(plan_.settings->rules).at(index));
    }

    manifest_frame& rows_;
    const clearance_plan& plan_;
};

void add_result(manifest_frame& rows, const clearance_plan& plan, const clearance_result& result) {
    if (result.failure) {
        CHECK(result.issues.empty());
        const auto& [index, outcome] = std::get<unplaced_object>(*result.failure);
        const auto& [region, slot, object, piece] = plan.objects.at(index);
        REQUIRE(add_failure(rows, outcome));
        rows.signed_word(19, region.rx);
        rows.signed_word(20, region.rz);
        add_count(rows, 21, slot);
        add_id(rows, 22, object->id);
        rows.signed_word(23, object->plane);
        return;
    }
    add_count(rows, 1, result.issues.size());
    for (const auto& issue : result.issues)
        std::visit(issue_rows(rows, plan), issue);
}

void replay_check(const tile_command& step, row_reader input, row_sink& sink) {
    std::vector<planned_scene> scenes;
    {
        test::product_document document;
        for (auto left = input.count(ground_world_bytes); left > 0; --left) {
            product_outcome outcome;
            auto plan = plan_clearance(step.scope, document.publish(read_rule_world(input)).snapshot, outcome);
            auto& scene = scenes.emplace_back(planned_scene{test::taken(std::move(plan)), {}});
            for (auto sources = input.count(8); sources > 0; --sources)
                scene.sources.push_back(read_source(input));
        }
    }
    input.end();
    // Every plan is checked after the later publications and without its document. The runtime of either side may take
    // any of the forms, so a row has to hold in all of them.
    std::string answer;
    for (const auto& [name, math] : every_math) {
        CAPTURE(name);
        manifest_frame rows;
        for (const auto& scene : scenes)
            add_result(rows, scene.plan, check_clearance(step.scope, scene.plan, scene.inputs(), math));
        answer = rows.encode(step.input.step);
        compare_frame(step.expected, answer);
    }
    sink.append(step, answer);
}

void replay_sort(const tile_command& step, row_reader input, row_sink& sink) {
    manifest_frame rows;
    for (auto lists = input.word(); lists > 0; --lists) {
        std::vector<std::int64_t> ids(input.count(8));
        for (auto& id : ids) {
            const auto low = input.word();
            id = std::bit_cast<std::int64_t>((std::uint64_t{input.word()} << 32U) | low);
        }
        std::vector<std::size_t> places(ids.size());
        for (std::size_t i = 0; i < places.size(); ++i)
            places[i] = i;
        sort_as_list(std::span(places), [&](std::size_t left, std::size_t right) { return ids[left] < ids[right]; });
        add_count(rows, 1, places.size());
        for (const auto place : places)
            add_count(rows, 2, place);
    }
    input.end();
    sink.append(step, rows.encode(step.input.step));
}

} // namespace

void replay_clearance_rules(const tile_command& step, row_sink& sink) {
    row_reader input(step.input.payload);
    const auto operation = input.word();
    REQUIRE((operation == 8 || operation == 9));
    const bool sorts = operation == 9;
    REQUIRE(inventory_member(step.entry, "operation").string() == (sorts ? "sort-ids" : "check-clearance"));
    return sorts ? replay_sort(step, input, sink) : replay_check(step, input, sink);
}

} // namespace khaoz::worlddata::tiles::trace

namespace {

using namespace khaoz::worlddata::tiles;
using namespace khaoz::test;
using khaoz::fp::FpScope;
namespace trace = khaoz::worlddata::tiles::trace;

/// A flat top of two by two metres over the ground. The far corner widens the bounds alone.
mesh_input slab(float top, float far = 1.0F) {
    return {{{-1.0F, top, -1.0F}, {1.0F, top, -1.0F}, {-1.0F, top, 1.0F}, {1.0F, top, 1.0F}, {far, 0.0F, 0.0F}},
            {0, 1, 2, 1, 3, 2}};
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): Keeps the id before the plane, as in a listed object.
region_object object_on(std::string_view key, std::int64_t id, std::int32_t plane = 0) {
    auto object = object_named(key);
    object.id = id;
    object.plane = plane;
    return object;
}

/// The plan of one rule, s over o, on two planes with all objects on one tile.
clearance_plan plan_of(std::vector<std::optional<region_object>> objects, std::vector<catalog_archetype> archetypes,
                       float cell_size = 1.0F) {
    auto input = ruled({listing({0, 0}, std::move(objects))}, std::move(archetypes),
                       {rule_between("near", {utf8("s")}, {utf8("o")})});
    input.residents.front().planes.resize(2);
    input.header.plane_count = 2;
    if (auto& settings = input.header.clearance)
        settings->cell_size = cell_size;
    const FpScope scope;
    product_document document;
    product_outcome outcome;
    return taken(plan_clearance(scope, document.publish(input).snapshot, outcome));
}

constexpr runtime_math plain{false, false};

} // namespace

TEST_SUITE("tiles_clearance_rules") {
    TEST_CASE("SharedMeshFailureIsPerPieceAndPlanesCanOverlap") {
        // The solid of the wide mesh is too large, which stops the obstacle b but not the subjects a. They stand on
        // the plane over the tower c, and one of them has its id.
        const auto plan = plan_of({object_on("a", 3, 1), object_on("b", 2), object_on("c", 3), object_on("a", 1, 1)},
                                  {archetype_with("a", "wide", {utf8("s")}), archetype_with("b", "wide", {utf8("o")}),
                                   archetype_with("c", "tower", {utf8("o")})});
        const auto wide = slab(1.0F, 4194304.0F), tower = slab(6.0F);
        REQUIRE(plan.resources.size() == 2);
        REQUIRE(plan.resources.front().reference == u"wide");
        const FpScope scope;
        const auto result =
            check_clearance(scope, plan, std::array<clearance_mesh_input, 2>{wide.view(), tower.view()}, plain);
        CHECK_FALSE(result.failure);
        REQUIRE(result.issues.size() == 2);
        const auto& refused = std::get<mesh_issue>(result.issues.front());
        CHECK(refused.piece == 1);
        CHECK(std::get<oversized_solid>(refused.fault).requested_cells == 2 * (max_solid_cells + 1));
        const auto& overlap = std::get<overlap_issue>(result.issues.back());
        CHECK((overlap.rule == 0 && overlap.subject == 3 && overlap.obstacle == 2));
        CHECK((overlap.region == region_coord{0, 0} && overlap.depth == 0.5F));
    }

    TEST_CASE("EveryResourceNeedsExactlyOneInput") {
        const std::vector<catalog_archetype> archetypes{archetype_with("a", "k", {utf8("s")}),
                                                        archetype_with("b", "m", {utf8("o")})};
        const std::vector<clearance_mesh_input> three(3, acquisition_fault::missing);
        const std::span inputs(three);
        const FpScope scope;
        const auto plan = plan_of({object_on("a", 1), object_on("b", 2)}, archetypes);
        CHECK(check_clearance(scope, plan, inputs.first(2), plain).issues.size() == 2);
        CHECK_THROWS_AS(static_cast<void>(check_clearance(scope, plan, inputs.first(1), plain)), std::logic_error);
        CHECK_THROWS_AS(static_cast<void>(check_clearance(scope, plan, inputs, plain)), std::logic_error);

        const auto idle = check_clearance(scope, clearance_plan{}, {}, plain);
        CHECK((idle.issues.empty() && !idle.failure));
    }

    TEST_CASE("ACellSizeThatNoSolidAcceptsIsRefused") {
        const auto coarse =
            plan_of({object_on("a", 1), object_on("b", 2)},
                    {archetype_with("a", "k", {utf8("s")}), archetype_with("b", "m", {utf8("o")})}, 2.0F);
        const std::array<clearance_mesh_input, 2> inputs{acquisition_fault::missing, acquisition_fault::missing};
        const FpScope scope;
        CHECK_THROWS_AS(static_cast<void>(check_clearance(scope, coarse, inputs, plain)), std::logic_error);
    }

    TEST_CASE("AMeshWithTooManySamplesLeavesTheCheckToTheCaller") {
        const mesh_input endless{{{0.0F, 0.0F, 0.0F}, {0.0F, 0x1p64F, 0.0F}}, {0, 1, 0}};
        const auto low = slab(1.0F);
        const FpScope scope;
        for (const auto* tag : {"s", "o"}) {
            CAPTURE(tag);
            const auto plan =
                plan_of({object_on("a", 1), object_on("b", 2), object_on("c", 3)},
                        {archetype_with("a", "gone", {utf8("s")}), archetype_with("b", "endless", {utf8(tag)}),
                         archetype_with("c", "low", {utf8("o")})});
            const std::array<clearance_mesh_input, 3> meshes{acquisition_fault::missing, endless.view(), low.view()};
            const auto result = check_clearance(scope, plan, meshes, plain);
            CHECK(result.issues.empty());
            CHECK(std::get<tall_piece>(taken(result.failure)).piece == 1);
        }
    }

    TEST_CASE("ASingularObstacleEndsTheSearchUnlessItIsNeverProbed") {
        // The yaw of an object always has an inverse, so no plan leads here.
        const FpScope scope;
        const auto solid = taken(build_solid(scope, accept(scope, slab(2.0F)), 1.0F).solid);
        const clearance_samples samples{{{0.0F, 0.5F, 0.0F}}};
        mat4 upright{};
        for (std::size_t i = 0; i < 4; ++i)
            upright.rows.at(i).at(i) = 1.0F;
        auto flat = upright;
        flat.rows[1][1] = 0.0F;
        constexpr planar_bounds here{{-1.0F, -1.0F}, {1.0F, 1.0F}}, away{{1.5F, -1.0F}, {3.5F, 1.0F}};
        const auto obstacle = [&](std::int64_t id, const mat4& matrix, const planar_bounds& bounds) {
            return placed_piece{id, matrix, bounds, nullptr, &solid};
        };
        placed_sides sides{{{7, upright, {{0.0F, 0.0F}, {0.0F, 0.0F}}, &samples, nullptr}},
                           {obstacle(1, upright, here), obstacle(7, flat, here), obstacle(8, flat, away)}};
        for (const auto& [name, math] : trace::every_math) {
            CAPTURE(name);
            const auto passed = find_overlaps(scope, sides, 0.0F, math);
            CHECK_FALSE(passed.singular_obstacle);
            REQUIRE(passed.pairs.size() == 1);
            CHECK((passed.pairs[0].subject == 0 && passed.pairs[0].obstacle == 0 && passed.pairs[0].depth == 0.5F));
        }
        sides.obstacles.push_back(obstacle(9, flat, here));
        for (const auto& [name, math] : trace::every_math) {
            CAPTURE(name);
            const auto ended = find_overlaps(scope, sides, 0.0F, math);
            CHECK(ended.singular_obstacle == std::size_t{3});
            CHECK(ended.pairs.empty());
        }
    }
}
