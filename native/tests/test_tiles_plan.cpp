#include "worlddata/tiles/clearance_plan.hpp"

#include "abi/tiles_plan.hpp"
#include "common/fp_scope.hpp"
#include "fp_test_environment.hpp"
#include "khaoz/khaoz_tiles.h"
#include "tiles_format_replay.hpp"
#include "tiles_inventory.hpp"
#include "tiles_manifest_frame.hpp"
#include "tiles_map_fixture.hpp"
#include "tiles_outcome_rows.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_trace_rows.hpp"
#include "tiles_world_replay.hpp"
#include "worlddata/tiles/clearance_solid.hpp"
#include "worldstore_checks.hpp"

#include <algorithm>
#include <array>
#include <barrier>
#include <cstddef>
#include <cstdint>
#include <memory>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <thread>
#include <utility>
#include <vector>

#include <doctest/doctest.h>

namespace khaoz::worlddata::tiles::trace {
namespace {

/// Counted units, or -1 for null. A text goes to the patch as raw units unless it is ASCII.
nullable_manifest_text read_text(row_reader& input) {
    const auto length = integer(input);
    if (length < 0)
        return std::nullopt;
    std::u16string units;
    for (std::int32_t i = 0; i < length; ++i)
        units.push_back(static_cast<char16_t>(input.word()));
    if (std::ranges::any_of(units, [](char16_t unit) { return unit >= 0x80; }))
        return units;
    std::string text;
    for (const char16_t unit : units)
        text.push_back(static_cast<char>(unit));
    return text;
}

std::optional<manifest_text_rows> read_tags(row_reader& input) {
    const auto length = integer(input);
    if (length < 0)
        return std::nullopt;
    manifest_text_rows tags;
    for (std::int32_t i = 0; i < length; ++i)
        tags.push_back(read_text(input));
    return tags;
}

void read_settings(row_reader& input, manifest& header) {
    if (input.word() == 0)
        return;
    header.clearance_action = block_action::replace;
    auto& settings = header.clearance.emplace();
    settings.mesh_root = std::string("meshes");
    settings.waiver_tag = read_text(input);
    auto& rules = settings.rules.emplace();
    for (auto left = input.count(8); left > 0; --left) {
        auto& rule = rules.emplace_back().emplace();
        rule.name = std::to_string(rules.size());
        rule.subject_tags = read_tags(input);
        rule.obstacle_tags = read_tags(input);
    }
}

/// Settings, counted archetypes, then counted regions with their counted object slots. Ids count every slot from 1. The
/// regions are -1 and 0 on each axis, so the numbers of a region are also a tile of it.
test::product_input read_plan_world(row_reader& input) {
    auto world = test::empty_world();
    read_settings(input, world.header);
    auto& archetypes = world.catalog.emplace().archetypes;
    for (auto left = input.count(16); left > 0; --left) {
        auto& row = archetypes.emplace_back();
        row.key = required_row(read_key(input));
        row.source_name = std::string("plan");
        row.id = read_text(input);
        row.mesh_ref = read_text(input);
        row.tags = read_tags(input);
    }
    std::int64_t id = 0;
    for (auto left = input.count(12); left > 0; --left) {
        const auto rx = integer(input), rz = integer(input);
        auto& body = world.residents.emplace_back(test::empty_region({rx, rz}));
        for (auto slots = input.count(4); slots > 0; --slots) {
            auto& slot = body.objects.emplace_back();
            ++id;
            if (input.word() == 0)
                continue;
            slot = test::stored_object(std::string{}, {rx, rz, 0});
            slot->id = id;
            slot->archetype_id = read_key(input);
            slot->tags = read_tags(input);
        }
    }
    return world;
}

void add_number(manifest_frame& rows, std::uint32_t id, std::size_t value) {
    rows.number(id, field_type::u32, std::optional(static_cast<std::uint32_t>(value)));
}

std::string little_endian(std::u16string_view units) {
    std::string bytes;
    for (const char16_t unit : units)
        write_little(bytes, static_cast<std::uint16_t>(unit));
    return bytes;
}

void add_plan(manifest_frame& rows, const clearance_plan& plan) {
    add_number(rows, 1, plan.resources.size());
    for (std::size_t i = 0; i < plan.resources.size(); ++i) {
        add_number(rows, 2, i);
        rows.units(3, little_endian(plan.resources[i].reference));
        rows.number(4, field_type::u8, std::optional(plan.resources[i].products));
    }
    add_number(rows, 5, plan.pieces.size());
    for (const auto& piece : plan.pieces)
        rows.number(6, field_type::u32,
                    piece.resource ? std::optional(static_cast<std::uint32_t>(*piece.resource)) : std::nullopt);
    add_number(rows, 7, plan.rules.size());
    const auto add_side = [&](std::uint32_t id, const std::vector<std::size_t>& side) {
        add_number(rows, id, side.size());
        for (const auto place : side)
            rows.number(id + 1, field_type::i64, std::optional(plan.objects.at(place).object->id));
    };
    for (const auto& rule : plan.rules) {
        rows.present_row(8, rule.subject_missing);
        rows.present_row(9, rule.obstacle_missing);
        add_side(10, rule.subjects);
        add_side(12, rule.obstacles);
    }
}

} // namespace

void replay_plan(const tile_command& step, row_sink& sink) {
    row_reader input(step.input.payload);
    REQUIRE(input.word() == 7);
    REQUIRE(inventory_member(step.entry, "operation").string() == "plan-clearance");
    struct answer {
        std::optional<clearance_plan> plan;
        product_outcome outcome;
    };
    std::vector<answer> answers(input.count(12));
    {
        test::product_document document;
        for (auto& [plan, outcome] : answers)
            plan = plan_clearance(step.scope, document.publish(read_plan_world(input)).snapshot, outcome);
    }
    input.end();
    // Every plan is read after the later publications and without its document.
    manifest_frame rows;
    for (const auto& [plan, outcome] : answers)
        if (!add_failure(rows, outcome))
            add_plan(rows, required_row(plan));
    sink.append(step, rows.encode(step.input.step));
}

} // namespace khaoz::worlddata::tiles::trace

namespace {
using namespace khaoz::worlddata::tiles;
namespace test = khaoz::test;
using test::absent;
using test::all_zero;
using test::place_in;

constexpr region_coord home{0, 0}, east{2, 0};
constexpr std::uint8_t both_products = samples_product | solid_product;

using tag_list = std::vector<nullable_manifest_text>;

manifest_text utf8(std::string_view value) { return std::string(value); }

/// Its key is its id.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): Keeps the id before the mesh, as in the catalog.
catalog_archetype archetype_with(std::string_view id, std::string_view mesh, tag_list tags) {
    catalog_archetype row;
    row.key = utf8(id);
    row.id = utf8(id);
    row.source_name = utf8("plan");
    row.mesh_ref = utf8(mesh);
    row.tags = std::move(tags);
    return row;
}

clearance_rule rule_between(std::string_view name, tag_list subjects, tag_list obstacles) {
    return {utf8(name), std::move(subjects), std::move(obstacles), 0.0F};
}

region_object object_named(std::string_view key) { return test::stored_object(utf8(key), {1, 1, 0}); }

region_block listing(region_coord coord, std::vector<std::optional<region_object>> objects) {
    auto body = test::empty_region(coord);
    body.objects = std::move(objects);
    return body;
}

manifest_clearance& settings_of(test::product_input& input) {
    input.header.clearance_action = block_action::replace;
    return input.header.clearance.emplace();
}

test::product_input ruled(std::vector<region_block> residents, std::vector<catalog_archetype> archetypes,
                          std::vector<std::optional<clearance_rule>> rules, nullable_manifest_text waiver = {}) {
    auto input = test::catalog_world(std::move(residents), std::move(archetypes));
    auto& settings = settings_of(input);
    settings.mesh_root = utf8("meshes");
    settings.waiver_tag = std::move(waiver);
    settings.rules = std::move(rules);
    return input;
}

/// A subject "a" and an obstacle "c" that share the mesh "k" unless "a" gets another one, and an obstacle "b" with the
/// mesh "m" between them.
test::product_input shared_mesh_world(std::string_view subject_mesh = "k") {
    return ruled({listing(home, {object_named("a"), object_named("b"), object_named("c")})},
                 {archetype_with("a", subject_mesh, {utf8("s")}), archetype_with("b", "m", {utf8("o")}),
                  archetype_with("c", "k", {utf8("o")})},
                 {rule_between("near", {utf8("s")}, {utf8("o")})});
}

struct planned {
    std::optional<clearance_plan> plan;
    product_outcome outcome;
};

planned plan_of(const test::product_publication& world) {
    const khaoz::fp::FpScope scope;
    planned answer;
    answer.plan = plan_clearance(scope, world.snapshot, answer.outcome);
    return answer;
}

/// A mesh reference and its products.
using demand = std::pair<std::u16string, std::uint8_t>;

std::vector<demand> demands_of(const clearance_plan& plan) {
    std::vector<demand> demands;
    demands.reserve(plan.resources.size());
    for (const auto& resource : plan.resources)
        demands.emplace_back(resource.reference, resource.products);
    return demands;
}

struct prepared {
    khaoz_status status;
    khaoz_worldstore_token token;
    khaoz_tiles_product_outcome outcome;
    khaoz_tiles_refusal refusal;
};

prepared prepare(khaoz_worldstore_token lease, const khaoz_tiles_read_context& context) {
    prepared answer;
    test::dirty(answer.token, answer.outcome, answer.refusal);
    answer.status = test::with_hostile_fp([&] {
        return khaoz_tiles_prepare_clearance(lease, &context, &answer.token, &answer.outcome, &answer.refusal);
    });
    return answer;
}

khaoz_status release_plan(khaoz_worldstore_token token) {
    return test::with_hostile_fp([&] { return khaoz_tiles_release_clearance_plan(token); });
}

/// Releases its plan on scope exit unless the test did.
class owned_plan {
  public:
    explicit owned_plan(const test::product_publication& world) {
        const auto answer = prepare(world.lease.token, world.context);
        REQUIRE(answer.status == KHAOZ_OK);
        CHECK((all_zero(answer.outcome) && all_zero(answer.refusal)));
        REQUIRE(answer.token != 0);
        token = answer.token;
    }
    ~owned_plan() {
        if (token != 0)
            khaoz_tiles_release_clearance_plan(token);
    }
    owned_plan(const owned_plan&) = delete;
    owned_plan& operator=(const owned_plan&) = delete;

    khaoz_status release() noexcept { return khaoz_tiles_release_clearance_plan(std::exchange(token, 0)); }

    khaoz_worldstore_token token{};
};

struct schedule_room {
    std::uint32_t rows, text;
};

struct schedule_copy {
    khaoz_status status;
    std::vector<khaoz_tiles_clearance_input> rows;
    std::vector<std::uint8_t> text;
    khaoz_tiles_clearance_input_counts counts;
    khaoz_tiles_refusal refusal;

    [[nodiscard]] bool untouched() const {
        const auto canary = [](std::byte value) { return value == std::byte{test::canary}; };
        return std::ranges::all_of(std::as_bytes(std::span(rows)), canary) &&
               std::ranges::all_of(std::as_bytes(std::span(text)), canary);
    }
};

schedule_copy read_schedule(khaoz_worldstore_token plan, schedule_room room) {
    schedule_copy copy;
    copy.rows.resize(room.rows);
    copy.text.resize(room.text, static_cast<std::uint8_t>(test::canary));
    for (auto& row : copy.rows)
        test::dirty(row);
    test::dirty(copy.counts, copy.refusal);
    const khaoz_tiles_clearance_input_buffers buffers{copy.rows.data(), copy.text.data(), room.rows, room.text};
    copy.status = test::with_hostile_fp(
        [&] { return khaoz_tiles_read_clearance_inputs(plan, &buffers, &copy.counts, &copy.refusal); });
    return copy;
}

/// Reads one plan with exactly the room that it asks for.
std::vector<demand> schedule_of(khaoz_worldstore_token plan) {
    const auto sized = read_schedule(plan, {0, 0});
    const schedule_room room{sized.counts.rows_required, sized.counts.text_required};
    const auto copy = read_schedule(plan, room);
    REQUIRE(copy.status == KHAOZ_OK);
    CHECK((copy.counts.rows_written == room.rows && copy.counts.text_written == room.text));
    CHECK(all_zero(copy.refusal));
    std::vector<demand> demands;
    std::uint32_t end = 0;
    for (const auto& row : copy.rows) {
        CHECK((row.ordinal == demands.size() && all_zero(row.reserved) && all_zero(row.mesh_ref.reserved)));
        CHECK((row.mesh_ref.present == 1 && row.mesh_ref.offset_bytes == end && row.mesh_ref.length_bytes % 2 == 0));
        std::u16string units;
        for (end += row.mesh_ref.length_bytes; units.size() * 2 < row.mesh_ref.length_bytes;) {
            const auto at = row.mesh_ref.offset_bytes + units.size() * 2;
            units.push_back(static_cast<char16_t>(unsigned{copy.text.at(at)} | (unsigned{copy.text.at(at + 1)} << 8U)));
        }
        demands.emplace_back(std::move(units), row.demand);
    }
    CHECK(end == room.text);
    return demands;
}

/// Where the records of one call lie in an arena, and which of them it still has to clear when it refuses.
template <std::size_t Records> struct call_places {
    std::string_view name;
    std::array<std::size_t, Records> records;
    std::array<bool, Records> clears;
};

template <std::size_t Records>
test::arena cleared(const test::arena& storage, const call_places<Records>& tried,
                    const std::array<std::size_t, Records>& sizes) {
    auto wanted = storage;
    for (std::size_t i = 0; i < Records; ++i)
        if (tried.clears.at(i))
            wanted.clear(tried.records.at(i), sizes.at(i));
    return wanted;
}

} // namespace

TEST_SUITE("tiles_plan") {
    TEST_CASE("PlanRetainsFirstUseAcrossCatalogReplacement") {
        const std::vector<demand> first{{u"k", both_products}, {u"m", solid_product}};
        std::optional<owned_plan> held;
        {
            test::product_document document;
            held.emplace(document.publish(shared_mesh_world()));
            const owned_plan fresh(document.publish(shared_mesh_world("z")));
            CHECK((schedule_of(held->token) == first));
            CHECK((schedule_of(fresh.token) ==
                   std::vector<demand>{{u"z", samples_product}, {u"m", solid_product}, {u"k", solid_product}}));
        }
        CHECK((schedule_of(held->token) == first));

        for (const auto room : {schedule_room{0, 0}, schedule_room{1, 4}, schedule_room{2, 3}}) {
            CAPTURE(room.rows);
            const auto copy = read_schedule(held->token, room);
            CHECK(copy.status == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
            CHECK((copy.counts.rows_required == 2 && copy.counts.text_required == 4));
            CHECK((copy.counts.rows_written == 0 && copy.counts.text_written == 0));
            CHECK((copy.untouched() && all_zero(copy.refusal)));
        }

        const auto token = held->token;
        khaoz_status acquired = KHAOZ_ERROR_INTERNAL, late = KHAOZ_ERROR_INTERNAL, released = KHAOZ_ERROR_INTERNAL;
        std::vector<demand> survived;
        std::shared_ptr<const clearance_plan> refused;
        {
            std::barrier phase(2);
            const std::jthread borrower([&] {
                std::shared_ptr<const clearance_plan> retained;
                acquired = acquire_clearance_plan(token, retained);
                phase.arrive_and_wait();
                phase.arrive_and_wait();
                if (retained)
                    survived = demands_of(*retained);
                late = acquire_clearance_plan(token, refused);
            });
            phase.arrive_and_wait();
            released = held->release();
            phase.arrive_and_wait();
        }
        CHECK((acquired == KHAOZ_OK && released == KHAOZ_OK));
        CHECK((survived == first));
        CHECK(late == KHAOZ_ERROR_STALE_HANDLE);
        CHECK_FALSE(refused);
    }

    TEST_CASE("PiecesKeepTheirFirstArchetypeSourcesAndIssueSlots") {
        auto first = archetype_with("q", "q.glb", {utf8("o")}), second = archetype_with("p", "p.glb", {utf8("s")});
        first.id = second.id = utf8("x");
        test::product_document document;
        const auto world = document.publish(
            ruled({listing(east, {object_named("q"), object_named("t")}),
                   listing(home, {object_named("nowhere"), object_named("p"), object_named("r")})},
                  {second, first, archetype_with("r", " \t", {utf8("o"), utf8("s")}),
                   archetype_with("t", "t.glb", {utf8("t")})},
                  {rule_between("kept", {utf8("s")}, {utf8("o")}), rule_between("half", {utf8("t")}, {utf8("none")}),
                   rule_between("empty", {utf8("none")}, {utf8("none")})}));
        const auto [found, outcome] = plan_of(world);
        REQUIRE((found && !outcome.failed()));
        const auto& plan = required_row(found);
        const auto view = product_view_of(*world.snapshot, product_need::clearance);
        CHECK((plan.owner == world.snapshot && plan.settings == view.clearance));

        REQUIRE(plan.pieces.size() == 2);
        CHECK((plan.pieces[0].archetype == find_archetype(*view.catalog, utf8("r")) &&
               plan.pieces[0].products == both_products && !plan.pieces[0].resource));
        CHECK((plan.pieces[1].archetype == find_archetype(*view.catalog, utf8("q")) &&
               plan.pieces[1].products == solid_product && plan.pieces[1].resource == std::size_t{0}));
        CHECK((demands_of(plan) == std::vector<demand>{{u"q.glb", solid_product}}));

        struct source {
            region_coord region;
            std::size_t slot, piece;
        };
        constexpr std::array sources{source{east, 0, 1}, source{home, 1, 1}, source{home, 2, 0}};
        REQUIRE(plan.objects.size() == sources.size());
        for (std::size_t i = 0; i < sources.size(); ++i) {
            CAPTURE(i);
            const auto& [region, slot, object, piece] = plan.objects[i];
            CHECK((region == sources.at(i).region && slot == sources.at(i).slot && piece == sources.at(i).piece));
            CHECK(object == &required_row(view.resident(region)->objects.at(slot)));
        }

        REQUIRE(plan.rules.size() == 3);
        const auto &kept = plan.rules[0], &half = plan.rules[1], &empty = plan.rules[2];
        CHECK_FALSE((kept.subject_missing || kept.obstacle_missing));
        CHECK((kept.subjects == std::vector<std::size_t>{2} && kept.obstacles == std::vector<std::size_t>{0, 1, 2}));
        CHECK((!half.subject_missing && half.obstacle_missing && half.subjects.empty() && half.obstacles.empty()));
        CHECK((empty.subject_missing && empty.obstacle_missing && empty.subjects.empty() && empty.obstacles.empty()));
    }

    TEST_CASE("TextsMatchByTheirUnitsInEitherEncoding") {
        auto raw = archetype_with("raw", "k", {std::u16string(u"s")});
        raw.id = std::u16string(u"b");
        raw.mesh_ref = std::u16string(u"k");
        auto scalar = archetype_with("scalar", "k", {utf8("s")}), blank = archetype_with("blank", "", {utf8("s")});
        scalar.id = utf8("b");
        blank.mesh_ref = std::u16string(u" \x3000");
        auto other = archetype_with("other", "k", {utf8("s")});
        auto waived = object_named("other");
        waived.tags = tag_list{std::u16string(u"w")};
        const auto input =
            ruled({listing(home, {object_named("raw"), object_named("scalar"), object_named("blank"),
                                  object_named("other"), waived})},
                  {raw, scalar, blank, other}, {rule_between("one", {utf8("s")}, {std::u16string(u"s")})}, utf8("w"));
        test::product_document document;
        const auto answer = plan_of(document.publish(input));
        const auto& plan = required_row(answer.plan);
        CHECK((demands_of(plan) == std::vector<demand>{{u"k", both_products}}));
        CHECK(plan.objects.size() == 4);
        REQUIRE(plan.pieces.size() == 3);
        CHECK((plan.pieces[0].resource == std::size_t{0} && !plan.pieces[1].resource &&
               plan.pieces[2].resource == std::size_t{0}));
    }

    TEST_CASE("ANullIdHasNoPlanOnceTheScanReachesIt") {
        auto nameless = archetype_with("n", "n.glb", {utf8("s")});
        nameless.id = std::nullopt;
        auto waived = object_named("n");
        waived.tags = tag_list{utf8("w")};
        const auto input = [&](std::vector<std::optional<region_object>> objects) {
            return ruled({listing(home, std::move(objects))}, {nameless, archetype_with("a", "k", {utf8("o")})},
                         {rule_between("near", {utf8("s")}, {utf8("o")})}, utf8("w"));
        };
        test::product_document document;
        const auto unread = plan_of(document.publish(input({waived, object_named("a")})));
        CHECK((demands_of(required_row(unread.plan)) == std::vector<demand>{{u"k", solid_product}}));

        const auto reached = document.publish(input({object_named("a"), object_named("n"), std::nullopt}));
        const auto stopped = plan_of(reached);
        CHECK_FALSE((stopped.plan || stopped.outcome.failed()));
        const auto answer = prepare(reached.lease.token, reached.context);
        CHECK(answer.status == KHAOZ_ERROR_UNSUPPORTED);
        CHECK((answer.token == 0 && all_zero(answer.outcome) && all_zero(answer.refusal)));

        const auto holed = plan_of(document.publish(input({std::nullopt, object_named("n")})));
        CHECK_FALSE(holed.plan);
        CHECK(holed.outcome.kind == KHAOZ_TILES_OUTCOME_NULL_REFERENCE);
    }

    TEST_CASE("PlanExportKeepsOutcomeRefusalAndTransportApart") {
        test::product_document document, other;
        const auto input = shared_mesh_world();
        auto world = document.publish(input);
        const auto check_clear = [](const prepared& answer, khaoz_status status) {
            CHECK(answer.status == status);
            CHECK((answer.token == 0 && all_zero(answer.outcome)));
        };
        const auto refused = [&](const test::product_publication& asked, const khaoz_tiles_read_context& context,
                                 khaoz_tiles_admission_reason reason) {
            const auto answer = prepare(asked.lease.token, context);
            check_clear(answer, KHAOZ_OK);
            test::check_reason(answer.refusal, reason);
        };
        const auto plans_nothing = [&](const test::product_input& asked) {
            const auto published = document.publish(asked);
            const owned_plan plan(published);
            const auto copy = read_schedule(plan.token, {0, 0});
            CHECK((copy.status == KHAOZ_OK && all_zero(copy.counts) && all_zero(copy.refusal)));
        };

        // Without a rule no slot is read, so a null object and a null marker stay unseen.
        auto holed = test::null_slot_world();
        holed.catalog = input.catalog;
        plans_nothing(holed);
        settings_of(holed);
        plans_nothing(holed);
        holed.header.clearance = input.header.clearance;
        holed.residents.front().objects.insert(holed.residents.front().objects.begin(), object_named("nowhere"));
        const auto failing = document.publish(holed);
        const auto failed = prepare(failing.lease.token, failing.context);
        CHECK((failed.status == KHAOZ_OK && failed.token == 0 && all_zero(failed.refusal)));
        khaoz_tiles_product_outcome wanted{};
        wanted.kind = static_cast<std::uint8_t>(KHAOZ_TILES_OUTCOME_NULL_REFERENCE);
        wanted.field = static_cast<std::uint8_t>(KHAOZ_TILES_OUTCOME_FIELD_OBJECTS);
        wanted.presence = static_cast<std::uint8_t>(KHAOZ_TILES_OUTCOME_HAS_KEY | KHAOZ_TILES_OUTCOME_HAS_INDEX);
        wanted.index = 1;
        CHECK(test::same_bytes(failed.outcome, wanted));

        auto uncovered = input;
        uncovered.header.clearance.reset();
        uncovered.header.clearance_action = block_action::keep;
        const auto partial = document.publish(uncovered);
        refused(partial, partial.context, KHAOZ_TILES_INCOMPLETE_SCOPE);
        auto bare = input;
        bare.catalog.reset();
        const auto unselected = document.publish(bare);
        refused(unselected, unselected.context, KHAOZ_TILES_CATALOG_UNAVAILABLE);
        auto unbound = world.context;
        ++unbound.expected_binding;
        refused(world, unbound, KHAOZ_TILES_WRONG_BINDING);
        refused(world, other.publish(input).context, KHAOZ_TILES_WRONG_LINEAGE);
        test::exported_map map;
        map.publish(test::two_plane_map());
        const auto flags = map.current();
        refused(flags, flags.context, KHAOZ_TILES_WRONG_FAMILY);

        auto unread = world.context;
        --unread.byte_size;
        check_clear(prepare(world.lease.token, unread), KHAOZ_ERROR_INVALID_ARGUMENT);
        ++unread.byte_size;
        ++unread.abi_version;
        check_clear(prepare(world.lease.token, unread), KHAOZ_ERROR_UNSUPPORTED);
        check_clear(prepare(document.token(), world.context), KHAOZ_ERROR_WRONG_KIND);
        const auto released = world.lease.token;
        REQUIRE(world.lease.release() == KHAOZ_OK);
        check_clear(prepare(released, world.context), KHAOZ_ERROR_STALE_HANDLE);
    }

    TEST_CASE("APlanIsItsOwnKindAndIsReleasedOnce") {
        test::product_document document;
        const auto world = document.publish(shared_mesh_world());
        owned_plan first(world);
        const owned_plan second(world);
        REQUIRE(first.token != second.token);
        const auto check_unread = [](khaoz_worldstore_token token, khaoz_status status) {
            const auto copy = read_schedule(token, {2, 4});
            CHECK(copy.status == status);
            CHECK((copy.untouched() && all_zero(copy.counts) && all_zero(copy.refusal)));
            CHECK(release_plan(token) == status);
            std::shared_ptr<const clearance_plan> retained;
            CHECK(acquire_clearance_plan(token, retained) == status);
            CHECK_FALSE(retained);
        };
        check_unread(world.lease.token, KHAOZ_ERROR_WRONG_KIND);
        check_unread(document.token(), KHAOZ_ERROR_WRONG_KIND);
        check_unread(0, KHAOZ_ERROR_STALE_HANDLE);
        CHECK(khaoz_worldstore_release_lease(first.token) == KHAOZ_ERROR_WRONG_KIND);
        CHECK(khaoz_tiles_release_collision(first.token) == KHAOZ_ERROR_WRONG_KIND);
        CHECK(khaoz_tiles_release_refusal(first.token) == KHAOZ_ERROR_WRONG_KIND);
        CHECK(prepare(first.token, world.context).status == KHAOZ_ERROR_WRONG_KIND);

        const auto token = first.token;
        CHECK(first.release() == KHAOZ_OK);
        check_unread(token, KHAOZ_ERROR_STALE_HANDLE);
        CHECK(schedule_of(second.token).size() == 2);
    }

    TEST_CASE("PlanExportsLeaveSharedStorageAloneAndClearTheRest") {
        test::product_document document;
        const auto world = document.publish(shared_mesh_world());
        SUBCASE("prepare") {
            constexpr std::size_t context = 0, plan = 64, outcome = 128, refusal = 192, bytes = 320;
            constexpr std::array sizes{sizeof(khaoz_worldstore_token), sizeof(khaoz_tiles_product_outcome),
                                       sizeof(khaoz_tiles_refusal)};
            const auto check = [&](const call_places<3>& tried, khaoz_status status, std::size_t source = context) {
                CAPTURE(tried.name);
                test::arena storage(bytes);
                storage.put(context, world.context);
                auto wanted = cleared(storage, tried, sizes);
                CHECK(khaoz_tiles_prepare_clearance(
                          world.lease.token, place_in<khaoz_tiles_read_context>(storage, source),
                          place_in<khaoz_worldstore_token>(storage, tried.records[0]),
                          place_in<khaoz_tiles_product_outcome>(storage, tried.records[1]),
                          place_in<khaoz_tiles_refusal>(storage, tried.records[2])) == status);
                if (status == KHAOZ_OK) {
                    const auto token = *storage.at<khaoz_worldstore_token>(plan);
                    CHECK(release_plan(token) == KHAOZ_OK);
                    wanted.put(plan, token);
                }
                CHECK((storage.bytes() == wanted.bytes()));
            };
            const call_places<3> usual{"apart", {plan, outcome, refusal}, {true, true, true}};
            check(usual, KHAOZ_OK);
            check(usual, KHAOZ_ERROR_INVALID_ARGUMENT, absent);
            const std::vector<call_places<3>> refused{
                {"plan in the context", {context + 16, outcome, refusal}, {false, true, true}},
                {"outcome in the context", {plan, context + 20, refusal}, {true, false, true}},
                {"refusal in the context", {plan, outcome, context + 16}, {true, true, false}},
                {"plan in the outcome", {outcome + 16, outcome, refusal}, {false, false, true}},
                {"plan in the refusal", {refusal + 40, outcome, refusal}, {false, true, false}},
                {"outcome in the refusal", {plan, refusal + 44, refusal}, {true, false, false}},
                {"misaligned plan", {plan + 4, outcome, refusal}, {false, true, true}},
                {"misaligned outcome", {plan, outcome + 2, refusal}, {true, false, true}},
                {"misaligned refusal", {plan, outcome, refusal + 4}, {true, true, false}},
                {"no plan", {absent, outcome, refusal}, {false, true, true}},
                {"no outcome", {plan, absent, refusal}, {true, false, true}},
                {"no refusal", {plan, outcome, absent}, {true, true, false}},
            };
            for (const auto& tried : refused)
                check(tried, KHAOZ_ERROR_INVALID_ARGUMENT);
        }
        SUBCASE("read") {
            constexpr std::size_t buffers = 0, counts = 64, refusal = 128, rows = 192, text = 256, bytes = 320;
            constexpr schedule_room room{2, 4};
            constexpr std::size_t buffers_end = buffers + sizeof(khaoz_tiles_clearance_input_buffers),
                                  rows_end = rows + room.rows * sizeof(khaoz_tiles_clearance_input),
                                  text_end = text + room.text;
            constexpr std::array sizes{sizeof(khaoz_tiles_clearance_input_counts), sizeof(khaoz_tiles_refusal)};
            const owned_plan plan(world);
            const auto copy = read_schedule(plan.token, room);
            REQUIRE(copy.status == KHAOZ_OK);
            struct arrays {
                std::size_t rows, text, buffers = 0;
            };
            const auto check = [&](const call_places<2>& tried, const arrays& at, khaoz_status status) {
                CAPTURE(tried.name);
                CAPTURE(at.rows);
                CAPTURE(at.text);
                test::arena storage(bytes);
                storage.put(buffers, khaoz_tiles_clearance_input_buffers{
                                         place_in<khaoz_tiles_clearance_input>(storage, at.rows),
                                         place_in<std::uint8_t>(storage, at.text), room.rows, room.text});
                auto wanted = cleared(storage, tried, sizes);
                if (status == KHAOZ_OK) {
                    for (std::size_t i = 0; i < copy.rows.size(); ++i)
                        wanted.put(rows + i * sizeof(khaoz_tiles_clearance_input), copy.rows.at(i));
                    for (std::size_t i = 0; i < copy.text.size(); ++i)
                        wanted.put(text + i, copy.text.at(i));
                    wanted.put(counts, khaoz_tiles_clearance_input_counts{room.rows, room.rows, room.text, room.text});
                }
                CHECK(khaoz_tiles_read_clearance_inputs(
                          plan.token, place_in<khaoz_tiles_clearance_input_buffers>(storage, at.buffers),
                          place_in<khaoz_tiles_clearance_input_counts>(storage, tried.records[0]),
                          place_in<khaoz_tiles_refusal>(storage, tried.records[1])) == status);
                CHECK((storage.bytes() == wanted.bytes()));
            };
            constexpr arrays apart{rows, text};
            const call_places<2> usual{"apart", {counts, refusal}, {true, true}};
            check(usual, apart, KHAOZ_OK);
            const std::vector<call_places<2>> refused{
                {"counts in the buffers", {buffers_end - 4, refusal}, {false, true}},
                {"counts in the rows", {rows_end - 4, refusal}, {false, true}},
                {"counts in the text", {text_end - 4, refusal}, {false, true}},
                {"refusal in the buffers", {counts, buffers_end - 8}, {true, false}},
                {"refusal in the rows", {counts, rows_end - 8}, {true, false}},
                {"refusal in the text", {counts, text}, {true, false}},
                {"counts in the refusal", {refusal + 44, refusal}, {false, false}},
                {"misaligned counts", {counts + 2, refusal}, {false, true}},
                {"misaligned refusal", {counts, refusal + 4}, {true, false}},
                {"no counts", {absent, refusal}, {false, true}},
                {"no refusal", {counts, absent}, {true, false}},
            };
            for (const auto& tried : refused)
                check(tried, apart, KHAOZ_ERROR_INVALID_ARGUMENT);
            for (const auto& at : {arrays{buffers_end - 4, text}, arrays{rows + 2, text}, arrays{absent, text},
                                   arrays{rows, buffers_end - 1}, arrays{rows, rows_end - 1}, arrays{rows, absent},
                                   arrays{rows, text, absent}})
                check(usual, at, KHAOZ_ERROR_INVALID_ARGUMENT);
        }
    }
}
