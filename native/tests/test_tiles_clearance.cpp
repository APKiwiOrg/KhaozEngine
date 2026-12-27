#include "worlddata/tiles/clearance_result.hpp"

#include "abi/tiles_clearance.hpp"
#include "abi/tiles_plan.hpp"
#include "common/fp_scope.hpp"
#include "fp_test_environment.hpp"
#include "khaoz/khaoz_tiles.h"
#include "tiles_clearance_fixture.hpp"
#include "tiles_format_replay.hpp"
#include "tiles_handover_fixture.hpp"
#include "tiles_inventory.hpp"
#include "tiles_manifest_frame.hpp"
#include "tiles_outcome_rows.hpp"
#include "tiles_patch_product_fixture.hpp"
#include "tiles_plan_calls.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_rule_fixture.hpp"
#include "tiles_rule_replay.hpp"
#include "tiles_storage_checks.hpp"
#include "tiles_world_replay.hpp"
#include "worlddata/tiles/clearance_query.hpp"
#include "worldstore_checks.hpp"

#include <algorithm>
#include <array>
#include <barrier>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <memory>
#include <optional>
#include <span>
#include <stdexcept>
#include <string>
#include <string_view>
#include <thread>
#include <utility>
#include <variant>
#include <vector>

#include <doctest/doctest.h>

namespace {
using namespace khaoz::worlddata::tiles;
using namespace khaoz::test;
using khaoz::fp::FpScope;

using given_mesh = std::variant<mesh_input, acquisition_fault>;

khaoz_tiles_clearance_math math_record(runtime_math math) {
    khaoz_tiles_clearance_math record{};
    record.byte_size = static_cast<std::uint32_t>(sizeof(record));
    record.abi_version = KHAOZ_NATIVE_ABI_VERSION;
    record.fused_steps = static_cast<std::uint8_t>(math.fused_steps ? 1 : 0);
    record.sse_inverse = static_cast<std::uint8_t>(math.sse_inverse ? 1 : 0);
    return record;
}

/// One descriptor for each mesh, over a copy of its geometry.
class mesh_records {
  public:
    explicit mesh_records(std::span<const given_mesh> meshes) {
        for (const auto& given : meshes) {
            auto& record = rows.emplace_back();
            record.byte_size = static_cast<std::uint32_t>(sizeof(record));
            record.abi_version = KHAOZ_NATIVE_ABI_VERSION;
            record.ordinal = static_cast<std::uint32_t>(rows.size() - 1);
            if (const auto* mesh = std::get_if<mesh_input>(&given))
                lend(record, *mesh);
            else
                record.outcome = outcome_of(std::get<acquisition_fault>(given));
        }
    }

    std::vector<khaoz_tiles_clearance_mesh_desc> rows;

  private:
    static std::uint8_t outcome_of(acquisition_fault fault) {
        switch (fault) {
        case acquisition_fault::missing:
            return static_cast<std::uint8_t>(KHAOZ_TILES_ACQUISITION_MISSING);
        case acquisition_fault::null_success:
            return static_cast<std::uint8_t>(KHAOZ_TILES_ACQUISITION_NULL_SUCCESS);
        case acquisition_fault::argument_failure:
            break;
        }
        return static_cast<std::uint8_t>(KHAOZ_TILES_ACQUISITION_ARGUMENT_FAILURE);
    }

    void lend(khaoz_tiles_clearance_mesh_desc& record, const mesh_input& mesh) {
        auto& points = positions_.emplace_back(mesh.positions.size());
        std::ranges::transform(mesh.positions, points.begin(),
                               [](const vec3& point) { return khaoz_tiles_vec3{point.x, point.y, point.z}; });
        const auto& corners = indices_.emplace_back(mesh.indices);
        record.positions = points.data();
        record.position_count = static_cast<std::uint32_t>(points.size());
        record.indices = corners.data();
        record.index_count = static_cast<std::uint32_t>(corners.size());
    }

    std::vector<std::vector<khaoz_tiles_vec3>> positions_;
    std::vector<std::vector<std::int32_t>> indices_;
};

struct checked {
    khaoz_status status;
    khaoz_worldstore_token token;
    khaoz_tiles_refusal refusal;
};

checked check(khaoz_worldstore_token plan, const khaoz_tiles_clearance_math& math,
              std::span<const khaoz_tiles_clearance_mesh_desc> meshes) {
    checked answer;
    dirty(answer.token, answer.refusal);
    answer.status = with_hostile_fp([&] {
        return khaoz_tiles_check_clearance(plan, &math, meshes.data(), static_cast<std::uint32_t>(meshes.size()),
                                           &answer.token, &answer.refusal);
    });
    CHECK(all_zero(answer.refusal));
    return answer;
}

/// Releases its result on scope exit unless the test did.
class owned_result {
  public:
    explicit owned_result(khaoz_worldstore_token held) noexcept : token(held) {}
    owned_result(khaoz_worldstore_token plan, runtime_math math, const mesh_records& meshes) {
        const auto answer = check(plan, math_record(math), meshes.rows);
        REQUIRE(answer.status == KHAOZ_OK);
        REQUIRE(answer.token != 0);
        token = answer.token;
    }
    ~owned_result() {
        if (token != 0)
            khaoz_tiles_release_clearance_result(token);
    }
    owned_result(owned_result&& other) noexcept : token(std::exchange(other.token, 0)) {}
    owned_result(const owned_result&) = delete;
    owned_result& operator=(const owned_result&) = delete;
    owned_result& operator=(owned_result&&) = delete;

    khaoz_status release() noexcept { return khaoz_tiles_release_clearance_result(std::exchange(token, 0)); }

    khaoz_worldstore_token token{};
};

struct report {
    khaoz_status status = KHAOZ_OK;
    std::vector<khaoz_tiles_clearance_issue> issues;
    std::vector<khaoz_tiles_text_range> tags;
    std::vector<std::uint8_t> text;
    khaoz_tiles_clearance_issue_counts counts{};

    [[nodiscard]] std::u16string text_at(const khaoz_tiles_text_range& range) const { return units_at(text, range); }
};

/// Reads a result into arrays that have the required counts of an earlier report.
report read_with(khaoz_worldstore_token result, const khaoz_tiles_clearance_issue_counts& room) {
    report copy;
    copy.issues.resize(room.rows_required);
    copy.tags.resize(room.tags_required);
    copy.text.resize(room.text_required);
    const khaoz_tiles_clearance_issue_buffers buffers{copy.issues.data(),
                                                      copy.tags.data(),
                                                      copy.text.data(),
                                                      room.rows_required,
                                                      room.tags_required,
                                                      room.text_required,
                                                      0};
    khaoz_tiles_refusal refusal;
    dirty(copy.counts, refusal);
    copy.status =
        with_hostile_fp([&] { return khaoz_tiles_read_clearance_issues(result, &buffers, &copy.counts, &refusal); });
    CHECK(all_zero(refusal));
    return copy;
}

report read_report(khaoz_worldstore_token result) {
    auto copy = read_with(result, read_with(result, {}).counts);
    REQUIRE(copy.status == KHAOZ_OK);
    CHECK((copy.counts.rows_written == copy.issues.size() && copy.counts.tags_written == copy.tags.size() &&
           copy.counts.text_written == copy.text.size()));
    return copy;
}
} // namespace

namespace khaoz::worlddata::tiles::trace {
namespace {

/// Adds the rows of one report from its copied records alone.
class report_rows {
  public:
    report_rows(manifest_frame& rows, const report& copy) : rows_(rows), copy_(copy) {}

    void add() const {
        if (copy_.counts.failure.kind != KHAOZ_TILES_CLEARANCE_FATAL_NONE)
            return add_unplaced(copy_.counts.failure);
        add_count(rows_, 1, copy_.issues.size());
        for (const auto& issue : copy_.issues) {
            rows_.number(2, field_type::u8, std::optional(issue.code));
            switch (issue.code) {
            case KHAOZ_TILES_CLEARANCE_RULE_ISSUE:
                add_rule(issue);
                break;
            case KHAOZ_TILES_CLEARANCE_MESH_ISSUE:
                add_mesh(issue);
                break;
            default:
                REQUIRE(issue.code == KHAOZ_TILES_CLEARANCE_OVERLAP_ISSUE);
                add_overlap(issue);
            }
        }
    }

  private:
    void add_unplaced(const khaoz_tiles_clearance_failure& failure) const {
        REQUIRE(failure.kind == KHAOZ_TILES_CLEARANCE_FATAL_PLACEMENT);
        product_outcome outcome;
        outcome.kind = static_cast<khaoz_tiles_outcome_kind>(failure.outcome.kind);
        outcome.parameter = static_cast<khaoz_tiles_outcome_parameter>(failure.outcome.parameter);
        REQUIRE(add_failure(rows_, outcome));
        rows_.signed_word(19, failure.region.rx);
        rows_.signed_word(20, failure.region.rz);
        add_count(rows_, 21, failure.slot);
        rows_.number(22, field_type::i64, std::optional(failure.object_id));
        rows_.signed_word(23, failure.plane);
    }

    void add_rule(const khaoz_tiles_clearance_issue& issue) const {
        add_text(3, issue.rule);
        rows_.present_row(4, issue.side == KHAOZ_TILES_CLEARANCE_OBSTACLE);
        add_count(rows_, 24, issue.tag_count);
        for (const auto& tag : std::span(copy_.tags).subspan(issue.tag_offset, issue.tag_count))
            add_text(25, tag);
    }

    void add_mesh(const khaoz_tiles_clearance_issue& issue) const {
        constexpr int first = KHAOZ_TILES_CLEARANCE_MESH_PARTIAL_TRIANGLE,
                      last = KHAOZ_TILES_CLEARANCE_MESH_INDEX_OUT_OF_RANGE;
        const int failure = issue.mesh_failure;
        const bool refused = failure >= first && failure <= last;
        const int reason = refused ? 5 : failure > last ? 6 : failure;
        const auto has = [&](khaoz_tiles_clearance_issue_presence part) { return (issue.presence & part) != 0; };
        add_text(5, issue.piece);
        add_text(6, issue.mesh_ref);
        rows_.number(7, field_type::u8, std::optional(static_cast<std::uint8_t>(reason)));
        rows_.number(8, field_type::i64,
                     has(KHAOZ_TILES_CLEARANCE_HAS_CELLS) ? std::optional(issue.requested_cells) : std::nullopt);
        const auto fault = refused ? static_cast<mesh_fault>(failure - first + 1) : mesh_fault::none;
        rows_.text(9, parameter_of(fault));
        rows_.number(10, field_type::u32,
                     has(KHAOZ_TILES_CLEARANCE_HAS_ELEMENT) ? std::optional(issue.element) : std::nullopt);
        rows_.number(26, field_type::u32,
                     has(KHAOZ_TILES_CLEARANCE_HAS_RESOURCE) ? std::optional(issue.resource) : std::nullopt);
    }

    void add_overlap(const khaoz_tiles_clearance_issue& issue) const {
        REQUIRE(issue.presence == KHAOZ_TILES_CLEARANCE_HAS_PLACE);
        add_text(3, issue.rule);
        rows_.signed_word(11, issue.region.rx);
        rows_.signed_word(12, issue.region.rz);
        add_tile(13, issue.subject.tile);
        rows_.number(16, field_type::i64, std::optional(issue.subject.id));
        rows_.number(17, field_type::i64, std::optional(issue.obstacle.id));
        rows_.number(18, field_type::f32, std::optional(issue.depth));
        add_text(27, issue.subject.archetype);
        add_text(28, issue.obstacle.archetype);
        add_tile(29, issue.obstacle.tile);
    }

    void add_text(std::uint32_t id, const khaoz_tiles_text_range& range) const {
        rows_.units(id, range.present != 0 ? std::optional(little_endian(copy_.text_at(range))) : std::nullopt);
    }

    void add_tile(std::uint32_t first, const khaoz_tiles_tile_coord& tile) const {
        rows_.signed_word(first, tile.x);
        rows_.signed_word(first + 1, tile.z);
        rows_.signed_word(first + 2, tile.plane);
    }

    manifest_frame& rows_;
    const report& copy_;
};

/// What the sources of a scene give for each mesh of a plan, in the order of the plan.
mesh_records acquired(const std::vector<mesh_source>& sources, khaoz_worldstore_token plan) {
    std::vector<given_mesh> meshes;
    for (const auto& [reference, products] : schedule_of(plan)) {
        const auto source = std::ranges::find(sources, reference, &mesh_source::reference);
        REQUIRE(source != sources.end());
        meshes.push_back(source->given);
    }
    return mesh_records(meshes);
}

} // namespace

void replay_clearance(const tile_command& step, row_sink& sink) {
    row_reader input(step.input.payload);
    REQUIRE(input.word() == 10);
    REQUIRE(inventory_member(step.entry, "operation").string() == "report-clearance");
    using math_results = std::array<std::vector<owned_result>, every_math.size()>;
    std::array<math_results, 2> results;
    {
        test::legacy_product_document document;
        for (auto left = input.count(ground_world_bytes); left > 0; --left) {
            const auto authored = read_rule_world(input);
            std::vector<mesh_source> sources;
            for (auto count = input.count(8); count > 0; --count)
                sources.push_back(read_source(input));
            const auto collect = [&](const test::product_publication& read, math_results& held) {
                const test::owned_plan plan(read);
                const auto meshes = acquired(sources, plan.token);
                for (std::size_t form = 0; form < every_math.size(); ++form)
                    held.at(form).emplace_back(plan.token, every_math.at(form).math, meshes);
            };
            const bool expressible = can_handover_trace_world(step, authored);
            if (expressible) {
                for (std::size_t mode = 0; mode < results.size(); ++mode) {
                    test::handover_document whole;
                    const auto publication = whole.prepare_world(authored, mode != 0);
                    whole.publish(publication);
                    collect(publication, results.at(mode));
                }
            } else {
                const auto patch = document.publish(authored);
                for (auto& mode : results)
                    collect(patch, mode);
            }
        }
    }
    input.end();
    // Every result is read after the later publications and without its plan or document. A row holds in every form.
    std::string answer;
    for (std::size_t form = 0; form < every_math.size(); ++form) {
        CAPTURE(every_math.at(form).name);
        for (const auto& mode : results) {
            manifest_frame rows;
            for (const auto& result : mode.at(form))
                report_rows(rows, read_report(result.token)).add();
            answer = rows.encode(step.input.step);
            compare_frame(step.expected, answer);
        }
    }
    sink.append(step, answer);
}

} // namespace khaoz::worlddata::tiles::trace

namespace {

constexpr runtime_math plain{false, false};

/// A subject s1 whose dot stands in the slab of the obstacle o2, and a subject g3 whose mesh the source lacks. The
/// rule "lost" has no obstacle.
product_input reported_world(float cell_size = 1.0F) {
    auto input =
        ruled({listing({0, 0}, {object_on("s", 1), object_on("o", 2), object_on("g", 3)})},
              {archetype_with("s", "dot", {utf8("s")}), archetype_with("o", "slab", {utf8("o")}),
               archetype_with("g", "gone", {utf8("s")})},
              {rule_between("lost", {utf8("s")}, {utf8("x")}), rule_between("near", {utf8("s")}, {utf8("o")})});
    if (auto& settings = input.header.clearance)
        settings->cell_size = cell_size;
    return input;
}

/// The meshes of that world in the order of its plan: gone, slab, dot.
std::vector<given_mesh> reported_meshes() {
    return {acquisition_fault::missing, slab(2.0F), mesh_input{{{0.0F, 0.5F, 0.0F}}, {0, 0, 0}}};
}

/// The authored rows behind a plan.
struct live_rows {
    manifest_clearance settings;
    std::vector<catalog_archetype> archetypes;
    khaoz::test::region_draft body;

    [[nodiscard]] clearance_plan plan(const region_block& stored) const {
        clearance_plan plan;
        plan.settings = &settings;
        for (std::size_t i = 0; i < archetypes.size(); ++i) {
            plan.pieces.push_back({&archetypes[i], 1, i});
            plan.objects.push_back({{4, -5}, i + 6, object_in(stored, i), i});
            plan.resources.push_back({u"unused", 1});
        }
        return plan;
    }
};

template <class Value> Value& writable(std::optional<Value>& held) {
    if (!held)
        throw std::runtime_error("The source has no value here");
    return *held;
}

live_rows two_objects() {
    live_rows rows;
    rows.settings.rules.emplace().emplace_back(
        clearance_rule{std::u16string(u"rule"), tag_list{std::u16string(u"first")},
                       tag_list{std::u16string(u"second"), std::u16string(u"third")}, 0.0F});
    for (const std::u16string name : {u"subject", u"obstacle"}) {
        auto& archetype = rows.archetypes.emplace_back();
        archetype.id = u"piece of " + name;
        archetype.mesh_ref = u"mesh of " + name;
        auto& object = rows.body.objects.emplace_back(object_on("", static_cast<std::int64_t>(name.size()), 3));
        object.archetype_id = u"key of " + name;
    }
    rows.body.objects.back().x = 65;
    return rows;
}

void overwrite(nullable_manifest_text& text) { std::ranges::fill(std::get<std::u16string>(writable(text)), u'#'); }

/// A record without the places of its texts, which only their order decides.
khaoz_tiles_clearance_issue without_texts(khaoz_tiles_clearance_issue row) {
    row.rule = row.piece = row.mesh_ref = row.subject.archetype = row.obstacle.archetype = {};
    return row;
}

} // namespace

TEST_SUITE("tiles_clearance") {
    TEST_CASE("ResultOutlivesItsPlanAndOwnsEveryIdentifier") {
        auto source = two_objects();
        auto stored = khaoz::test::store_region(source.body);
        const clearance_result found{{rule_issue{0, rule_side::obstacle},
                                      mesh_issue{1, acquisition_fault::null_success},
                                      overlap_issue{0, 0, 1, {7, 8}, 0.25F}},
                                     {}};
        const auto owned = materialize_clearance_result(source.plan(stored), found);
        CHECK(
            (measure_clearance_result(source.plan(stored), found) == clearance_sizes{3, 2, owned.text_utf16le.size()}));
        auto& rule = writable(writable(source.settings.rules).front());
        overwrite(rule.name);
        for (auto* tags : {&rule.subject_tags, &rule.obstacle_tags})
            std::ranges::for_each(writable(*tags), overwrite);
        for (auto& archetype : source.archetypes) {
            overwrite(archetype.id);
            overwrite(archetype.mesh_ref);
        }
        for (auto& object : source.body.objects) {
            overwrite(object.archetype_id);
            object.id = object.x = object.z = object.plane = 0;
        }
        stored = khaoz::test::store_region(std::move(source.body));

        REQUIRE((owned.issues.size() == 3 && owned.tags.size() == 2));
        const auto text = [&](const khaoz_tiles_text_range& range) { return units_at(owned.text_utf16le, range); };
        const auto &lost = owned.issues[0], &failed = owned.issues[1], &overlap = owned.issues[2];
        CHECK((text(lost.rule) == u"rule"));
        CHECK((text(owned.tags[0]) == u"second"));
        CHECK((text(owned.tags[1]) == u"third"));
        CHECK((text(failed.piece) == u"piece of obstacle"));
        CHECK((text(failed.mesh_ref) == u"mesh of obstacle"));
        CHECK((text(overlap.rule) == u"rule"));
        CHECK((text(overlap.subject.archetype) == u"key of subject"));
        CHECK((text(overlap.obstacle.archetype) == u"key of obstacle"));

        khaoz_tiles_clearance_issue wanted{};
        wanted.code = static_cast<std::uint8_t>(KHAOZ_TILES_CLEARANCE_RULE_ISSUE);
        wanted.side = static_cast<std::uint8_t>(KHAOZ_TILES_CLEARANCE_OBSTACLE);
        wanted.tag_count = 2;
        CHECK(same_bytes(without_texts(lost), wanted));
        wanted = {};
        wanted.code = static_cast<std::uint8_t>(KHAOZ_TILES_CLEARANCE_MESH_ISSUE);
        wanted.mesh_failure = static_cast<std::uint8_t>(KHAOZ_TILES_CLEARANCE_MESH_NULL_SUCCESS);
        wanted.presence = static_cast<std::uint8_t>(KHAOZ_TILES_CLEARANCE_HAS_RESOURCE);
        wanted.resource = 1;
        CHECK(same_bytes(without_texts(failed), wanted));
        wanted = {};
        wanted.code = static_cast<std::uint8_t>(KHAOZ_TILES_CLEARANCE_OVERLAP_ISSUE);
        wanted.presence = static_cast<std::uint8_t>(KHAOZ_TILES_CLEARANCE_HAS_PLACE);
        wanted.region = {7, 8};
        wanted.depth = 0.25F;
        wanted.subject = {7, {1, 1, 3}, {}};
        wanted.obstacle = {8, {65, 1, 3}, {}};
        CHECK(same_bytes(without_texts(overlap), wanted));
        CHECK(all_zero(owned.failure));
    }

    TEST_CASE("AFatalResultNamesItsObjectOrItsMeshAndHoldsNoIssue") {
        const auto source = two_objects();
        const auto stored = khaoz::test::store_region(source.body);
        const auto plan = source.plan(stored);
        khaoz_tiles_clearance_failure wanted{};
        wanted.object_id = 8;
        wanted.region = {4, -5};
        wanted.slot = 7;
        wanted.plane = 3;
        // The yaw of an object always has an inverse, so no world leads to a singular obstacle.
        const auto singular = materialize_clearance_result(plan, {{}, singular_object{1}});
        wanted.kind = static_cast<std::uint8_t>(KHAOZ_TILES_CLEARANCE_FATAL_SINGULAR_OBSTACLE);
        CHECK(same_bytes(singular.failure, wanted));

        product_outcome torn;
        torn.kind = KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE;
        torn.field = KHAOZ_TILES_OUTCOME_FIELD_HEIGHTS;
        torn.region = region_coord{1, 0};
        torn.plane = 0;
        torn.index = 1;
        const auto unplaced = materialize_clearance_result(plan, {{}, unplaced_object{1, torn}});
        wanted.kind = static_cast<std::uint8_t>(KHAOZ_TILES_CLEARANCE_FATAL_PLACEMENT);
        wanted.outcome.kind = static_cast<std::uint8_t>(KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE);
        wanted.outcome.field = static_cast<std::uint8_t>(KHAOZ_TILES_OUTCOME_FIELD_HEIGHTS);
        wanted.outcome.presence = static_cast<std::uint8_t>(std::uint32_t{KHAOZ_TILES_OUTCOME_HAS_KEY} |
                                                            std::uint32_t{KHAOZ_TILES_OUTCOME_HAS_PLANE} |
                                                            std::uint32_t{KHAOZ_TILES_OUTCOME_HAS_INDEX});
        wanted.outcome.rx = 1;
        wanted.outcome.index = 1;
        CHECK(same_bytes(unplaced.failure, wanted));

        // The managed check has no limit on samples, so no row can hold this one.
        product_document document;
        const owned_plan endless(document.publish(reported_world()));
        auto meshes = reported_meshes();
        meshes.at(1) = mesh_input{{{0.0F, 0.0F, 0.0F}, {0.0F, 0x1p64F, 0.0F}}, {0, 1, 0}};
        const owned_result result(endless.token, plain, mesh_records(meshes));
        const auto copy = read_with(result.token, {});
        CHECK(copy.status == KHAOZ_OK);
        khaoz_tiles_clearance_issue_counts counts{};
        counts.failure.kind = static_cast<std::uint8_t>(KHAOZ_TILES_CLEARANCE_FATAL_TOO_MANY_SAMPLES);
        counts.failure.resource = 1;
        CHECK(same_bytes(copy.counts, counts));
    }

    TEST_CASE("AResultPast32BitsIsRefusedBeforeItIsCopied") {
        constexpr std::int64_t side = 256;
        constexpr std::uint64_t name_bytes = 65536, most = std::numeric_limits<std::uint32_t>::max();
        std::vector<region_object> objects;
        for (std::int64_t id = 0; id < side; ++id) {
            objects.emplace_back(object_on("s", id));
            objects.emplace_back(object_on("o", side + id));
        }
        const std::string name(name_bytes / 2, 'n');
        product_document document;
        const owned_plan plan(
            document.publish(ruled({listing({0, 0}, std::move(objects))},
                                   {archetype_with("s", "dot", {utf8("s")}), archetype_with("o", "slab", {utf8("o")})},
                                   {rule_between(name, {utf8("s")}, {utf8("o")})})));
        const std::vector<mesh_input> meshes{slab(2.0F), {{{0.0F, 0.5F, 0.0F}}, {0, 0, 0}}};

        std::shared_ptr<const clearance_plan> held;
        REQUIRE(acquire_clearance_plan(plan.token, held) == KHAOZ_OK);
        const std::vector<clearance_mesh_input> views{meshes[0].view(), meshes[1].view()};
        auto found = check_clearance(FpScope{}, *held, views, plain);
        // Each overlap holds the name and the keys of both objects.
        constexpr std::uint64_t overlap_bytes = name_bytes + 4, overlaps = side * side;
        REQUIRE(found.issues.size() == overlaps);
        CHECK((measure_clearance_result(*held, found) == clearance_sizes{overlaps, 0, overlaps * overlap_bytes}));
        for (const bool fits : {false, true}) {
            CAPTURE(fits);
            found.issues.resize(static_cast<std::size_t>(most / overlap_bytes) + (fits ? 0 : 1), found.issues.front());
            const auto sizes = measure_clearance_result(*held, found);
            CHECK((sizes == clearance_sizes{found.issues.size(), 0, found.issues.size() * overlap_bytes}));
            CHECK(sizes.fit_records() == fits);
        }
        CHECK((clearance_sizes{most, most, most}.fit_records() && !clearance_sizes{most + 1, 0, 0}.fit_records() &&
               !clearance_sizes{0, most + 1, 0}.fit_records()));

        const mesh_records given(std::vector<given_mesh>(meshes.begin(), meshes.end()));
        const auto refused = check(plan.token, math_record(plain), given.rows);
        CHECK((refused.status == KHAOZ_ERROR_UNSUPPORTED && refused.token == 0));
    }

    TEST_CASE("RefusedIndexCountsStayApart") {
        product_document document;
        const owned_plan plan(document.publish(reported_world()));
        const auto failure_of = [&](std::vector<std::int32_t> indices) {
            auto meshes = reported_meshes();
            meshes.at(0) = mesh_input{{{0.0F, 0.0F, 0.0F}}, std::move(indices)};
            const auto copy = read_report(owned_result(plan.token, plain, mesh_records(meshes)).token);
            REQUIRE(copy.issues.size() == 3);
            return int{copy.issues.at(1).mesh_failure};
        };
        CHECK(failure_of({0, 0, 0, 0}) == KHAOZ_TILES_CLEARANCE_MESH_PARTIAL_TRIANGLE);
        CHECK(failure_of({}) == KHAOZ_TILES_CLEARANCE_MESH_NO_TRIANGLES);
    }

    TEST_CASE("ACheckTakesOnlyTheMeshesFactsAndSettingsItCanUse") {
        product_document document;
        const owned_plan plan(document.publish(reported_world()));
        const mesh_records given(reported_meshes());
        struct change {
            std::string_view name;
            khaoz_status status;
            void (*apply)(khaoz_tiles_clearance_math& math, std::vector<khaoz_tiles_clearance_mesh_desc>& rows);
        };
        const std::vector<change> changes{
            {"nothing", KHAOZ_OK, [](auto&, auto&) {}},
            {"a missing row", KHAOZ_ERROR_INVALID_ARGUMENT, [](auto&, auto& rows) { rows.pop_back(); }},
            {"no row", KHAOZ_ERROR_INVALID_ARGUMENT, [](auto&, auto& rows) { rows.clear(); }},
            {"an extra row", KHAOZ_ERROR_INVALID_ARGUMENT,
             [](auto&, auto& rows) {
                 rows.push_back(rows.front());
                 rows.back().ordinal = 3;
             }},
            {"a repeated ordinal", KHAOZ_ERROR_INVALID_ARGUMENT, [](auto&, auto& rows) { rows[2].ordinal = 1; }},
            {"another order", KHAOZ_ERROR_INVALID_ARGUMENT, [](auto&, auto& rows) { std::swap(rows[1], rows[2]); }},
            {"an unknown outcome", KHAOZ_ERROR_INVALID_ARGUMENT, [](auto&, auto& rows) { rows[0].outcome = 4; }},
            {"positions without a mesh", KHAOZ_ERROR_INVALID_ARGUMENT,
             [](auto&, auto& rows) {
                 rows[0].positions = rows[1].positions;
                 rows[0].position_count = 1;
             }},
            {"indices without a mesh", KHAOZ_ERROR_INVALID_ARGUMENT,
             [](auto&, auto& rows) {
                 rows[0].indices = rows[1].indices;
                 rows[0].index_count = 3;
             }},
            {"a reserved byte of a mesh", KHAOZ_ERROR_INVALID_ARGUMENT,
             [](auto&, auto& rows) { rows[2].reserved[2] = 1; }},
            {"a short mesh", KHAOZ_ERROR_INVALID_ARGUMENT, [](auto&, auto& rows) { --rows[2].byte_size; }},
            {"a mesh of another version", KHAOZ_ERROR_UNSUPPORTED, [](auto&, auto& rows) { ++rows[2].abi_version; }},
            {"another number for fused steps", KHAOZ_ERROR_INVALID_ARGUMENT,
             [](auto& math, auto&) { math.fused_steps = 2; }},
            {"another number for the inverse", KHAOZ_ERROR_INVALID_ARGUMENT,
             [](auto& math, auto&) { math.sse_inverse = 2; }},
            {"a reserved byte of the math", KHAOZ_ERROR_INVALID_ARGUMENT,
             [](auto& math, auto&) { math.reserved[1] = 1; }},
            {"a short math", KHAOZ_ERROR_INVALID_ARGUMENT, [](auto& math, auto&) { --math.byte_size; }},
            {"a math of another version", KHAOZ_ERROR_UNSUPPORTED, [](auto& math, auto&) { ++math.abi_version; }},
        };
        for (const auto& [name, status, apply] : changes) {
            CAPTURE(name);
            auto math = math_record(plain);
            auto rows = given.rows;
            apply(math, rows);
            const auto answer = check(plan.token, math, rows);
            const owned_result held(answer.token);
            CHECK(answer.status == status);
            CHECK((answer.token != 0) == (status == KHAOZ_OK));
        }

        // Managed settings refuse these sizes, so the managed check never sees them.
        for (const float cell_size : {0.0199F, 1.001F}) {
            const owned_plan coarse(document.publish(reported_world(cell_size)));
            const auto answer = check(coarse.token, math_record(plain), given.rows);
            CHECK((answer.status == KHAOZ_ERROR_UNSUPPORTED && answer.token == 0));
        }

        auto ruleless = reported_world();
        ruleless.header.clearance.reset();
        ruleless.header.clearance_action = block_action::clear;
        const owned_plan idle(document.publish(ruleless));
        const owned_result empty(idle.token, plain, mesh_records({}));
        const auto copy = read_with(empty.token, {});
        CHECK((copy.status == KHAOZ_OK && all_zero(copy.counts)));
    }

    TEST_CASE("APlanReleasedDuringACheckStaysUntilItsEnd") {
        const mesh_records meshes(reported_meshes());
        std::optional<product_document> document(std::in_place);
        std::optional<owned_plan> plan(std::in_place, document->publish(reported_world()));
        const auto token = plan->token;
        khaoz_status acquired = KHAOZ_ERROR_INTERNAL, status = KHAOZ_ERROR_INTERNAL, released = KHAOZ_ERROR_INTERNAL;
        khaoz_worldstore_token result{};
        {
            std::barrier phase(2);
            const std::jthread checker([&] {
                std::shared_ptr<const clearance_plan> held;
                acquired = acquire_clearance_plan(token, held);
                phase.arrive_and_wait();
                phase.arrive_and_wait();
                if (held) {
                    const FpScope scope;
                    const auto math = math_record(plain);
                    status = check_acquired_plan(scope, held, {math, meshes.rows}, result);
                }
            });
            phase.arrive_and_wait();
            released = plan->release();
            document.reset();
            phase.arrive_and_wait();
        }
        const owned_result held(result);
        CHECK((acquired == KHAOZ_OK && released == KHAOZ_OK));
        REQUIRE(status == KHAOZ_OK);
        const auto copy = read_report(held.token);
        REQUIRE(copy.issues.size() == 3);
        CHECK((copy.text_at(copy.issues[0].rule) == u"lost"));
        CHECK((copy.text_at(copy.issues[1].mesh_ref) == u"gone"));
        CHECK((copy.text_at(copy.issues[2].obstacle.archetype) == u"o"));
        CHECK(check(token, math_record(plain), meshes.rows).status == KHAOZ_ERROR_STALE_HANDLE);
    }

    TEST_CASE("AResultIsItsOwnKindAndIsReleasedOnce") {
        product_document document;
        const auto world = document.publish(reported_world());
        const owned_plan plan(world);
        const mesh_records meshes(reported_meshes());
        owned_result first(plan.token, plain, meshes);
        const owned_result second(plan.token, plain, meshes);
        REQUIRE(first.token != second.token);
        const auto check_unread = [](khaoz_worldstore_token token, khaoz_status status) {
            const auto copy = read_with(token, {});
            CHECK((copy.status == status && all_zero(copy.counts)));
            CHECK(with_hostile_fp([&] { return khaoz_tiles_release_clearance_result(token); }) == status);
        };
        check_unread(plan.token, KHAOZ_ERROR_WRONG_KIND);
        check_unread(world.lease.token, KHAOZ_ERROR_WRONG_KIND);
        check_unread(0, KHAOZ_ERROR_STALE_HANDLE);
        for (const auto token : {first.token, world.lease.token}) {
            const auto answer = check(token, math_record(plain), meshes.rows);
            CHECK((answer.status == KHAOZ_ERROR_WRONG_KIND && answer.token == 0));
        }
        CHECK(khaoz_tiles_release_clearance_plan(first.token) == KHAOZ_ERROR_WRONG_KIND);

        const auto token = first.token;
        CHECK(first.release() == KHAOZ_OK);
        check_unread(token, KHAOZ_ERROR_STALE_HANDLE);
        CHECK(read_report(second.token).issues.size() == 3);
    }

    TEST_CASE("ClearanceExportsLeaveSharedStorageAloneAndClearTheRest") {
        product_document document;
        const owned_plan plan(document.publish(reported_world()));
        const mesh_records given(reported_meshes());
        SUBCASE("check") {
            constexpr std::size_t math = 0, meshes = 64, slab_positions = 192, slab_indices = 256, dot_positions = 320,
                                  dot_indices = 384, result = 448, refusal = 512, bytes = 576,
                                  meshes_end = meshes + 3 * sizeof(khaoz_tiles_clearance_mesh_desc);
            constexpr std::array sizes{sizeof(khaoz_worldstore_token), sizeof(khaoz_tiles_refusal)};
            struct inputs {
                std::string_view name;
                std::size_t math = 0, meshes = 64, dot_positions = 320, dot_indices = 384;
            };
            const auto fill = [&](arena& storage, const inputs& at) {
                const auto &solid = given.rows.at(1), &dot = given.rows.at(2);
                storage.put(math, math_record(plain));
                for (std::uint32_t i = 0; i < solid.position_count; ++i)
                    storage.put(slab_positions + i * sizeof(khaoz_tiles_vec3), solid.positions[i]);
                for (std::uint32_t i = 0; i < solid.index_count; ++i)
                    storage.put(slab_indices + i * sizeof(std::int32_t), solid.indices[i]);
                storage.put(dot_positions, *dot.positions);
                storage.clear(dot_indices, dot.index_count * sizeof(std::int32_t));
                auto rows = given.rows;
                rows.at(1).positions = storage.at<khaoz_tiles_vec3>(slab_positions);
                rows.at(1).indices = storage.at<std::int32_t>(slab_indices);
                rows.at(2).positions = place_in<khaoz_tiles_vec3>(storage, at.dot_positions);
                rows.at(2).indices = place_in<std::int32_t>(storage, at.dot_indices);
                for (std::size_t i = 0; i < rows.size(); ++i)
                    storage.put(meshes + i * sizeof(khaoz_tiles_clearance_mesh_desc), rows.at(i));
            };
            const auto tried = [&](const call_places<2>& records, const inputs& at, khaoz_status status) {
                CAPTURE(records.name);
                CAPTURE(at.name);
                arena storage(bytes);
                fill(storage, at);
                auto wanted = cleared(storage, records, sizes);
                CHECK(khaoz_tiles_check_clearance(plan.token, place_in<khaoz_tiles_clearance_math>(storage, at.math),
                                                  place_in<khaoz_tiles_clearance_mesh_desc>(storage, at.meshes), 3,
                                                  place_in<khaoz_worldstore_token>(storage, records.records[0]),
                                                  place_in<khaoz_tiles_refusal>(storage, records.records[1])) ==
                      status);
                if (status == KHAOZ_OK) {
                    const auto token = *storage.at<khaoz_worldstore_token>(result);
                    CHECK(khaoz_tiles_release_clearance_result(token) == KHAOZ_OK);
                    wanted.put(result, token);
                }
                CHECK((storage.bytes() == wanted.bytes()));
            };
            const call_places<2> usual{"apart", {result, refusal}, {true, true}};
            tried(usual, {"apart"}, KHAOZ_OK);
            const std::vector<call_places<2>> shared{
                {"result in the math", {math + 8, refusal}, {false, true}},
                {"result in the last mesh", {meshes_end - 8, refusal}, {false, true}},
                {"result in the first positions", {slab_positions + 56, refusal}, {false, true}},
                {"result in the first indices", {slab_indices, refusal}, {false, true}},
                {"result in the last positions", {dot_positions + 8, refusal}, {false, true}},
                {"result in the last indices", {dot_indices + 8, refusal}, {false, true}},
                {"refusal in the math", {result, math + 8}, {true, false}},
                {"refusal in the first mesh", {result, meshes + 32}, {true, false}},
                {"refusal in the last positions", {result, dot_positions + 8}, {true, false}},
                {"refusal in the last indices", {result, dot_indices + 8}, {true, false}},
                {"result in the refusal", {refusal + 40, refusal}, {false, false}},
                {"misaligned result", {result + 4, refusal}, {false, true}},
                {"misaligned refusal", {result, refusal + 4}, {true, false}},
                {"no result", {absent, refusal}, {false, true}},
                {"no refusal", {result, absent}, {true, false}},
            };
            for (const auto& records : shared)
                tried(records, {"apart"}, KHAOZ_ERROR_INVALID_ARGUMENT);
            for (const auto& at : {inputs{"misaligned math", math + 2}, inputs{"no math", absent},
                                   inputs{"misaligned meshes", math, meshes + 4}, inputs{"no meshes", math, absent},
                                   inputs{"misaligned positions", math, meshes, dot_positions + 2},
                                   inputs{"no positions", math, meshes, absent},
                                   inputs{"misaligned indices", math, meshes, dot_positions, dot_indices + 2},
                                   inputs{"no indices", math, meshes, dot_positions, absent}})
                tried(usual, at, KHAOZ_ERROR_INVALID_ARGUMENT);
        }
        SUBCASE("read") {
            // The gaps let each shared place touch one range only.
            constexpr std::size_t counts = 0, refusal = 128, rows = 256, tags = 896, text = 1088, buffers = 1728,
                                  bytes = 1984, text_room = 160;
            const owned_result result(plan.token, plain, given);
            const auto copy = read_report(result.token);
            REQUIRE((copy.issues.size() == 3 && copy.tags.size() == 1 && copy.text.size() <= text_room));
            const std::size_t buffers_end = buffers + sizeof(khaoz_tiles_clearance_issue_buffers),
                              rows_bytes = 3 * sizeof(khaoz_tiles_clearance_issue), rows_end = rows + rows_bytes,
                              tags_end = tags + sizeof(khaoz_tiles_text_range);
            constexpr std::array sizes{sizeof(khaoz_tiles_clearance_issue_counts), sizeof(khaoz_tiles_refusal)};
            struct arrays {
                std::string_view name;
                std::size_t rows = 256, tags = 896, text = 1088, buffers = 1728;
                std::uint32_t reserved = 0;
            };
            const auto tried = [&](const call_places<2>& records, const arrays& at, khaoz_status status) {
                CAPTURE(records.name);
                CAPTURE(at.name);
                arena storage(bytes);
                storage.put(buffers, khaoz_tiles_clearance_issue_buffers{
                                         place_in<khaoz_tiles_clearance_issue>(storage, at.rows),
                                         place_in<khaoz_tiles_text_range>(storage, at.tags),
                                         place_in<std::uint8_t>(storage, at.text), copy.counts.rows_required,
                                         copy.counts.tags_required, copy.counts.text_required, at.reserved});
                auto wanted = cleared(storage, records, sizes);
                if (status == KHAOZ_OK) {
                    for (std::size_t i = 0; i < copy.issues.size(); ++i)
                        wanted.put(rows + i * sizeof(khaoz_tiles_clearance_issue), copy.issues[i]);
                    wanted.put(tags, copy.tags.front());
                    for (std::size_t i = 0; i < copy.text.size(); ++i)
                        wanted.put(text + i, copy.text[i]);
                    wanted.put(counts, copy.counts);
                }
                CHECK(khaoz_tiles_read_clearance_issues(
                          result.token, place_in<khaoz_tiles_clearance_issue_buffers>(storage, at.buffers),
                          place_in<khaoz_tiles_clearance_issue_counts>(storage, records.records[0]),
                          place_in<khaoz_tiles_refusal>(storage, records.records[1])) == status);
                CHECK((storage.bytes() == wanted.bytes()));
            };
            const call_places<2> usual{"apart", {counts, refusal}, {true, true}};
            tried(usual, {"apart"}, KHAOZ_OK);
            const std::vector<call_places<2>> shared{
                {"counts in the buffers", {buffers_end - 8, refusal}, {false, true}},
                {"counts in the rows", {rows_end - 8, refusal}, {false, true}},
                {"counts in the tags", {tags_end / 8 * 8 - 8, refusal}, {false, true}},
                {"counts in the text", {text, refusal}, {false, true}},
                {"refusal in the buffers", {counts, buffers_end - 8}, {true, false}},
                {"refusal in the rows", {counts, rows_end - 8}, {true, false}},
                {"refusal in the tags", {counts, tags}, {true, false}},
                {"refusal in the text", {counts, text}, {true, false}},
                {"counts in the refusal", {refusal + 40, refusal}, {false, false}},
                {"misaligned counts", {counts + 4, refusal}, {false, true}},
                {"misaligned refusal", {counts, refusal + 4}, {true, false}},
                {"no counts", {absent, refusal}, {false, true}},
                {"no refusal", {counts, absent}, {true, false}},
            };
            for (const auto& records : shared)
                tried(records, {"apart"}, KHAOZ_ERROR_INVALID_ARGUMENT);
            for (const auto& at :
                 {arrays{"rows in the buffers", buffers + 8 - rows_bytes}, arrays{"misaligned rows", rows + 4},
                  arrays{"no rows", absent}, arrays{"tags in the buffers", rows, buffers_end - 4},
                  arrays{"tags in the rows", rows, rows_end - 4}, arrays{"misaligned tags", rows, tags + 2},
                  arrays{"no tags", rows, absent}, arrays{"text in the buffers", rows, tags, buffers_end - 1},
                  arrays{"text in the rows", rows, tags, rows_end - 1},
                  arrays{"text in the tags", rows, tags, tags_end - 1}, arrays{"no text", rows, tags, absent},
                  arrays{"no buffers", rows, tags, text, absent},
                  arrays{"a reserved word", rows, tags, text, buffers, 1}})
                tried(usual, at, KHAOZ_ERROR_INVALID_ARGUMENT);
        }
    }
}
