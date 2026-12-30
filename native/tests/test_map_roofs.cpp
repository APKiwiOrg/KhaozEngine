#include "common/fp_scope.hpp"
#include "map_ground_trace.hpp"
#include "map_prepared_roof_fixture.hpp"
#include "map_roof_byte_fixture.hpp"
#include "map_trace_environment.hpp"
#include "worlddata/map/filled.hpp"
#include "worlddata/map/membership_byte_sizes.hpp"
#include "worlddata/map/membership_coordinates.hpp"
#include "worlddata/map/prism_coverage.hpp"
#include "worlddata/map/prism_coverage_domain.hpp"
#include "worlddata/map/prism_coverage_fragments.hpp"
#include "worlddata/map/prism_coverage_partition.hpp"
#include "worlddata/map/prism_coverage_refinement.hpp"
#include "worlddata/map/prism_footprint_cells.hpp"
#include "worlddata/map/prism_peer_ancestors.hpp"
#include "worlddata/map/refusal_error.hpp"
#include "worlddata/map/scene_acquisition.hpp"
#include "worlddata/map/scene_acquisition_admission.hpp"
#include "worlddata/map/water_occupied_geometry.hpp"
#include "worlddata/map/water_work.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <barrier>
#include <bit>
#include <charconv>
#include <chrono>
#include <cinttypes>
#include <cstdint>
#include <cstdio>
#include <filesystem>
#include <fstream>
#include <limits>
#include <optional>
#include <ostream>
#include <span>
#include <sstream>
#include <stdexcept>
#include <string>
#include <string_view>
#include <thread>
#include <utility>
#include <vector>

namespace {

namespace map = khaoz::worlddata::map;

constexpr std::array roof_modes{map::roof_mode::automatic, map::roof_mode::always_visible,
                                map::roof_mode::always_hidden};

template <class T> T number(std::string_view field) {
    T result{};
    const auto parsed = std::from_chars(field.data(), field.data() + field.size(), result);
    REQUIRE(parsed.ec == std::errc{});
    REQUIRE(parsed.ptr == field.data() + field.size());
    return result;
}

std::string_view name(map::roof_prepare_status status) {
    switch (status) {
        using enum map::roof_prepare_status;
    case complete_for_scope:
        return "CompleteForScope";
    case whole_world_complete:
        return "WholeWorldComplete";
    case invalid:
        return "Invalid";
    case capacity_exceeded:
        return "CapacityExceeded";
    case not_representable:
        return "NotRepresentable";
    }
    throw std::invalid_argument("unknown roof status");
}

void scope_from(map::map_effective_view& view, const std::array<std::string, 18>& fields) {
    const auto bits = [&fields](std::size_t field) {
        return std::bit_cast<float>(number<std::uint32_t>(fields[field]));
    };
    view.scope.frame = {number<std::int16_t>(fields[8]), number<std::int16_t>(fields[9])};
    view.scope.minimum = {bits(10), bits(11)};
    view.scope.maximum = {bits(12), bits(13)};
    view.witness = {fields[14], fields[15], view.scope.frame, number<std::int32_t>(fields[16]), fields[17] == "1"};
}

void strict_limits(map::space_query_limits& limits, std::string_view fault) {
    if (fault == "complete-policy-depth")
        limits.record_depth = 0;
    else if (fault == "complete-policy-refinement-faces")
        limits.refinement = map::space_refinement_limits{.faces = 2};
    else if (fault == "complete-policy-context-faces")
        limits.refinement = map::space_refinement_limits{.context_faces = 1};
    else if (fault == "complete-policy-source-faces")
        limits.refinement = map::space_refinement_limits{.source_faces_per_bound = 0};
    else if (fault == "complete-policy-pairs-1")
        limits.refinement = map::space_refinement_limits{.pair_checks = 1};
    else if (fault == "complete-policy-pairs-2")
        limits.refinement = map::space_refinement_limits{.pair_checks = 2};
    else if (fault == "complete-policy-parent-order")
        limits.refinement = map::space_refinement_limits{.faces = 3};
}

std::string finding_row(int index, const map::space_refusal& reason) {
    const auto& detail = reason.detail;
    const auto field = [&](map::refusal_field name, const map::refusal_text& text, std::string_view absent = "-") {
        return detail.has(name) ? text.view() : absent;
    };
    std::ostringstream row;
    row << index << "\tfinding\t" << static_cast<int>(detail.reason) << ','
        << field(map::refusal_field::budget, detail.budget()) << ',';
    if (detail.has(map::refusal_field::actual_count))
        row << detail.actual_count();
    row << ',';
    if (detail.has(map::refusal_field::limit))
        row << detail.limit();
    row << ',';
    if (reason.refinement_status)
        row << static_cast<int>(*reason.refinement_status);
    row << ',' << field(map::refusal_field::record_id, detail.record_id()) << ',' << reason.space_id.value_or("-")
        << ',' << field(map::refusal_field::surface_id, detail.surface_id()) << ',';
    if (detail.has(map::refusal_field::patch)) {
        const auto& patch = detail.patch();
        row << patch.surface_id.view() << '/' << patch.slot_x << '/' << patch.slot_z;
    } else {
        row << '-';
    }
    row << ',' << reason.related_record_id.value_or("-") << ','
        << field(map::refusal_field::field_path, detail.field_path()) << ',';
    if (reason.patch_status)
        row << static_cast<int>(*reason.patch_status);
    row << ',' << field(map::refusal_field::record_type, detail.record_type()) << ','
        << reason.expected_record_type.value_or("-");
    return row.str();
}

std::string counts_row(const map::roof_preparation_counts& counts) {
    const auto& p = counts.plan;
    const auto fields = std::array<std::uint64_t, 28>{counts.header.bytes,
                                                      counts.header.faces,
                                                      counts.header.cells,
                                                      counts.header.records,
                                                      counts.header.footprints,
                                                      counts.header.prisms,
                                                      counts.header.parts,
                                                      p.unique_target_slots,
                                                      p.footprint_target_slots,
                                                      p.indoor_target_slots,
                                                      p.portal_target_slots,
                                                      p.face_free_target_slots,
                                                      p.physical_faces,
                                                      p.span_faces,
                                                      p.chart_faces,
                                                      p.bound_associations,
                                                      counts.failed_bound_associations,
                                                      counts.unique_cell_products,
                                                      counts.unique_footprint_polygons,
                                                      counts.polygons,
                                                      counts.polygon_corners,
                                                      counts.triangles,
                                                      counts.span_triangles,
                                                      counts.legacy_triangles,
                                                      counts.opening_faces,
                                                      counts.opening_triangles,
                                                      counts.portal_triangles,
                                                      counts.face_key_rows};
    std::string row;
    for (const auto value : fields) {
        if (!row.empty())
            row += ',';
        row += std::to_string(value);
    }
    return row;
}

std::string preparation_row(int index, const map::roof_prepare_result& result, bool native_bytes = false) {
    std::ostringstream row;
    row << index << "\tprepare\t" << name(result.status()) << '\t';
    if (result.capacity) {
        const auto& capacity = *result.capacity;
        row << (capacity.limit == map::roof_capacity_limit::prepared_bytes ? "MaxPreparedBytes" : "MaxPreparedFaces");
        if (!native_bytes)
            row << ',' << capacity.demand << ',' << capacity.allowance;
    } else {
        row << '-';
    }
    row << '\t' << (result.counts ? counts_row(*result.counts) : "-");
    return row.str();
}

std::string observation_row(int index, int place, const map::roof_observation& result) {
    const auto& w = result.witness;
    std::ostringstream row;
    row << index << '\t' << place << '\t' << static_cast<int>(result.status) << '\t' << result.space.value_or("-")
        << '\t' << w.snapshot_id << ',' << w.scoped_digest << ',' << w.frame.x << ',' << w.frame.z << ','
        << w.query_policy_version << ',' << w.complete << '\t';
    bool first = true;
    for (const auto& entry : result.rows) {
        if (!first)
            row << ',';
        first = false;
        row << entry.roof << ':' << entry.colour_visible << entry.cast_shadows << entry.camera_boom_blocks
            << entry.sky_picking_blocks;
    }
    if (first)
        row << '-';
    return row.str();
}

map::roof_observation borrow(const map::roof_policy_result& answer) {
    return {answer.status(), answer.space, answer.witness, answer.rows};
}

std::vector<std::string> read_rows(const char* file) {
    std::vector<std::string> rows;
    std::ifstream in(file, std::ios::binary);
    REQUIRE(in.is_open());
    for (std::string line; std::getline(in, line);)
        rows.push_back(line.ends_with('\r') ? line.substr(0, line.size() - 1) : line);
    return rows;
}

template <std::size_t N = 6> std::array<std::string, N> work_receipt(std::string_view row) {
    std::array<std::string, N> columns;
    std::istringstream input{std::string(row)};
    for (auto& column : columns)
        REQUIRE(static_cast<bool>(std::getline(input, column, '\t')));
    return columns;
}

void check_work_receipt(std::span<const std::string> columns, std::size_t steps,
                        const std::optional<map::refusal>& refused) {
    CHECK(steps == number<std::size_t>(columns[1]));
    REQUIRE(refused.has_value() == (columns[2] == "WorkCapacityExceeded"));
    if (refused) {
        CHECK(refused->reason == map::refusal_reason::work_capacity_exceeded);
        CHECK(refused->budget().view() == columns[3]);
        CHECK(refused->actual_count() == number<std::int64_t>(columns[4]));
        CHECK(refused->limit() == number<std::int64_t>(columns[5]));
    }
}

void check_fragment_work(std::string_view row) {
    const auto columns = work_receipt<7>(row);
    namespace coverage = map::prism_coverage;
    const auto point = [](std::int64_t x, std::int64_t z) {
        return map::wide_xz{map::wide_rational::from(x), map::wide_rational::from(z)};
    };
    const std::array source{point(0, 0), point(2, 0), point(2, 2), point(0, 2)};
    const std::array outside{point(4, 4), point(5, 4), point(5, 5)};
    const std::array cutter{point(0, 0), point(1, 0), point(1, 1)};
    map::membership_byte_refusal bytes;
    coverage::workspace admission(number<std::size_t>(columns[6]), bytes);
    auto steps = number<std::size_t>(columns[0]);
    std::size_t peak = 0;
    coverage::uncovered fragments(source, {source.front(), source[2]}, admission, {steps, peak});
    std::optional<map::refusal> refused;
    try {
        fragments.subtract(outside, {outside.front(), outside.back()});
        fragments.subtract(cutter, {cutter.front(), cutter.back()});
    } catch (const map::refusal_error& failure) {
        refused = failure.detail;
    }

    check_work_receipt(columns, steps, refused);
    CHECK(fragments.any());
    CHECK_FALSE(static_cast<bool>(bytes));
}

void check_clip_work(std::string_view row, bool difference) {
    const auto columns = work_receipt(row);
    namespace coverage = map::prism_coverage;
    const auto point = [](std::int64_t x, std::int64_t z) {
        return map::wide_xz{map::wide_rational::from(x), map::wide_rational::from(z)};
    };
    constexpr std::int64_t side = 48;
    std::vector<map::wide_xz> outline;
    outline.reserve(4 * side);
    for (std::int64_t i = 0; i < side; ++i)
        outline.push_back(point(i, 0));
    for (std::int64_t i = 0; i < side; ++i)
        outline.push_back(point(side, i));
    for (std::int64_t i = 0; i < side; ++i)
        outline.push_back(point(side - i, side));
    for (std::int64_t i = 0; i < side; ++i)
        outline.push_back(point(0, side - i));
    const std::array triangle{point(1, 1), point(2, 1), point(1, 2)};
    const std::array enclosing{point(-1, -1), point(side + 1, -1), point(side + 1, side + 1), point(-1, side + 1)};
    auto steps = number<std::size_t>(columns[0]);
    coverage::occupied_clip_work work(steps);
    std::optional<map::refusal> refused;
    try {
        std::pmr::monotonic_buffer_resource memory;
        if (difference) {
            map::water_exact_storage storage(memory);
            const map::space_refinement_limits limits;
            map::water_occupied_collector target(storage, limits, nullptr, &work);
            const map::water_part_boundary lower{{}, map::exact_value{}};
            const map::water_occupied_part parent{"parent", lower, {}, {outline.begin(), outline.end()}, {}, {}};
            const map::water_occupied_part child{"child", lower, {}, {enclosing.begin(), enclosing.end()}, {}, {}};
            map::water_pair_budget pairs(limits.pair_checks, map::water_budget_mode::validation);
            map::carve_water_part(target, parent, child, pairs);
            CHECK(target.parts().empty());
        } else {
            coverage::arithmetic math(memory);
            const auto intersection = coverage::intersect(math, {triangle, outline}, memory, &work);
            CHECK(std::ranges::equal(intersection, triangle));
        }
    } catch (const map::refusal_error& failure) {
        refused = failure.detail;
    }
    check_work_receipt(columns, steps, refused);
}

struct transformed_budget {
    std::uint64_t used;
    std::uint64_t requested;
};

transformed_budget bytes_before_transform(const map::roof_scene& scene) {
    const auto baseline = map::roof_evaluation_buffer::prepare(scene);
    REQUIRE(baseline.counts);
    const auto& counts = map::filled(baseline.counts);
    const auto index = map::membership_record_index::build(scene.view, map::membership_prepare_limits{}.bytes);
    const auto& records = std::get<map::membership_record_index>(index);
    const auto indexed = records.bind(scene.view);
    const auto demands =
        map::plan_membership_demands(indexed, records.witness_order(), map::membership_prepare_limits{}.bytes);
    const auto& plan = std::get<map::membership_demands>(demands);
    REQUIRE(plan.patches.size() != 0);
    const auto& [read, patch] = *plan.patches.begin();
    const auto& input = scene.view.reads[read];
    const auto* surface = scene.view.surface(input.key.surface_id);
    REQUIRE(surface != nullptr);
    REQUIRE(surface->pose);
    REQUIRE(input.payload != nullptr);
    const auto validated = map::validate_ground(surface->ground, *input.payload);
    const auto& descriptor = std::get<map::validated_ground>(validated);
    const auto compiled = map::compile_ground(descriptor, {.cells = patch.cells, .table = false});
    const auto& shape = std::get<map::ground_shape>(compiled);
    namespace charge = map::membership_byte_sizes;
    const auto used = counts.header.bytes + plan.retained_bytes() + plan.cells * charge::cell_product +
                      plan.patches.size() * charge::rank + charge::patch_product + shape.storage_bytes();
    return {used, used + shape.data().exact.size() * (sizeof(map::exact_point) + sizeof(map::float3))};
}

} // namespace

TEST_CASE("measure uncovered prism fragments" * doctest::test_suite("map_prism_coverage_probe")) {
    const map_space_tests::prepared_roof_fixture fixture(6, "concave-room");
    const map::roof_scene scene{fixture.spaces.view, fixture.intent(), {}, true, false};
    const auto start = std::chrono::steady_clock::now();
    const auto result = map::roof_evaluation_buffer::prepare(scene, true);
    const auto elapsed =
        std::chrono::duration_cast<std::chrono::microseconds>(std::chrono::steady_clock::now() - start).count();
    REQUIRE(result.counts);
    const auto& counts = map::filled(result.counts);
    std::printf("fragment_steps=%zu peak_fragments=%zu candidate_peak=%zu elapsed_us=%" PRId64 "\n",
                counts.validation_fragment_steps, counts.peak_validation_uncovered, counts.peak_validation_candidates,
                static_cast<std::int64_t>(elapsed));
}

TEST_SUITE("map_roofs") {
    TEST_CASE("strict uncovered fragments follow the C# work receipt") {
        for (const auto& row : read_rows("fixtures/map/prism-fragment-work.tsv")) {
            CAPTURE(row);
            check_fragment_work(row);
        }
    }

    TEST_CASE("strict and occupied water cuts follow the C# clipping work receipts") {
        for (const auto& row : read_rows("fixtures/map/prism-intersection-work.tsv"))
            check_clip_work(row, false);
        for (const auto& row : read_rows("fixtures/map/prism-difference-work.tsv"))
            check_clip_work(row, true);
    }

    TEST_CASE("strict peer candidates follow the C# receipt before skipping equal owners") {
        const map::map_effective_view view{};
        const map::membership_space_index spaces(view, {});
        map::membership_byte_refusal capacity;
        map::prism_coverage::workspace memory(std::size_t{1} << 20U, capacity);
        map::prism_coverage::peer_ancestors ancestry(view, spaces, memory);
        for (const auto& row : read_rows("fixtures/map/prism-peer-work.tsv")) {
            const auto columns = work_receipt(row);
            auto steps = number<std::size_t>(columns[0]);
            std::optional<map::refusal> refused;
            try {
                const bool compared = ancestry.compare_candidate(0, 0, steps);
                CHECK_FALSE(compared);
            } catch (const map::refusal_error& failure) {
                refused = failure.detail;
            }
            check_work_receipt(columns, steps, refused);
        }
    }

    TEST_CASE("strict peer ancestry resolves the second owner before the first") {
        const map_space_tests::prepared_roof_fixture fixture(6);
        const auto& view = fixture.spaces.view;
        auto& cave = map_space_tests::edit_record<map::space_record>(view, "a-cave");
        auto& room = map_space_tests::edit_record<map::space_record>(view, "d-room");
        const auto anchor = map::filled(room.parent).anchor;
        cave.parent = map::record_ref{"missing-first", anchor};
        room.parent = map::record_ref{"missing-second", anchor};
        std::vector<const map::topology_record*> records;
        for (const auto& row : view.records)
            if (const auto found = view.record(row.reference); found.record)
                records.push_back(found.record);
        const map::membership_space_index spaces(view, records);
        map::membership_byte_refusal capacity;
        map::prism_coverage::workspace memory(std::size_t{1} << 20U, capacity);
        map::prism_coverage::peer_ancestors ancestry(view, spaces, memory);
        std::optional<map::space_refusal> refused;
        try {
            static_cast<void>(ancestry.related(spaces.find("a-cave"), spaces.find("d-room")));
        } catch (const map::membership_cold_failure& failure) {
            refused = failure.reason();
        }
        REQUIRE(refused);
        const auto& finding = map::filled(refused);
        CHECK(finding.detail.reason == map::refusal_reason::patch_unavailable);
        CHECK(finding.detail.record_id().view() == "missing-second");
        CHECK(finding.expected_record_type == "MapSpaceDoc");
    }

    TEST_CASE("scene roofs compare managed admission and all four channels" * doctest::test_suite("map_roof_seeds")) {
        constexpr int seeds = 24;
        const khaoz::fp::FpScope fp;
        const auto inputs = read_rows("fixtures/map/roof-scenes.tsv");
        REQUIRE(inputs.size() > static_cast<std::size_t>(seeds + 1));
        std::vector<std::string> readable{"scenario\tkind\tresult"};
        std::vector<std::string> compared;
        map_ground_tests::group groups;
        map_ground_tests::words words;
        for (std::size_t line = 1; line < inputs.size(); ++line) {
            std::array<std::string, 18> fields;
            std::istringstream columns(inputs[line]);
            for (auto& field : fields)
                REQUIRE(std::getline(columns, field, '\t'));
            const auto index = number<int>(fields[0]);
            CAPTURE(index);
            const auto& fault = fields[3];
            map_space_tests::prepared_roof_fixture fixture(number<int>(fields[1]), fields[2], fault);
            auto& view = fixture.spaces.view;
            scope_from(view, fields);
            strict_limits(view.scope.limits, fault);
            map::roof_scene scene{view,
                                  fixture.intent(),
                                  {number<std::uint64_t>(fields[4]), number<std::uint64_t>(fields[5])},
                                  fields[6] == "1",
                                  fields[7] == "1"};
            const auto add = [&](const std::string& row) {
                words.clear();
                words.text(row);
                groups.add(words.digest());
                if (index < 2 || index >= seeds)
                    readable.push_back(row);
                compared.push_back(row);
            };
            const bool transform_limit = fault == "transformed-bytes-below";
            const auto bytes = transform_limit ? bytes_before_transform(scene) : transformed_budget{};
            if (transform_limit)
                scene.limits.prepared_bytes = bytes.requested - 1;
            std::optional<map::scene_acquisition_admission> shared;
            if (fault.starts_with("complete-policy-shared-")) {
                map::scene_acquisition_limits limits;
                limits.prepared_faces = static_cast<std::int32_t>(scene.limits.prepared_faces);
                shared.emplace(limits);
                if (fault == "complete-policy-shared-prior") {
                    auto prior = shared->begin();
                    prior.reserve_compilation(7, 0);
                }
                scene.shared = &*shared;
            }
            const auto result = map::roof_evaluation_buffer::prepare(scene, fault.starts_with("complete-policy"));
            if (transform_limit) {
                CHECK(result.status() == map::roof_prepare_status::capacity_exceeded);
                REQUIRE(result.capacity);
                const auto& refused = map::filled(result.capacity);
                CHECK(refused.used == bytes.used);
                CHECK(refused.demand == bytes.requested);
                CHECK(refused.allowance == bytes.requested - 1);
            }
            add(preparation_row(index, result, transform_limit));
            if (fault == "complete-policy")
                CHECK(result.status() == map::roof_prepare_status::complete_for_scope);
            if (fault.starts_with("complete-policy") && result.counts) {
                const auto& validation = map::filled(result.counts);
                std::ostringstream row;
                row << index << "\tvalidation\t" << validation.validation_raw_pieces << ','
                    << validation.validation_vertices << ',' << validation.peak_validation_candidates << ','
                    << validation.peak_validation_uncovered;
                add(row.str());
            }
            if (shared || (fault.starts_with("complete-policy-faces-") && result.capacity)) {
                const auto used = shared ? shared->counts().prepared_faces : map::filled(result.capacity).used;
                if (shared && result.capacity)
                    CHECK(map::filled(result.capacity).used == used);
                add(std::to_string(index) + "\tadmitted-faces\t" + std::to_string(used));
            }
            if (fault == "complete-policy-refinement-faces" || fault == "complete-policy-context-faces" ||
                fault == "complete-policy-source-faces" || fault == "complete-policy-depth" ||
                fault == "complete-policy-cycle" || fault == "complete-policy-opening" ||
                fault == "complete-policy-pairs-1" || fault == "complete-policy-parent-order") {
                CHECK(result.status() == map::roof_prepare_status::invalid);
                if (result.reason())
                    add(finding_row(index, map::filled(result.reason())));
            }
            if (fault == "complete-policy-peers" || fault == "complete-policy-outside" ||
                fault == "complete-policy-separation") {
                REQUIRE(result.reason());
                const auto& reason = map::filled(result.reason());
                std::ostringstream row;
                const auto& detail = reason.detail;
                row << index << "\trefusal\t" << static_cast<int>(detail.reason) << ','
                    << (detail.has(map::refusal_field::record_id) ? detail.record_id().view() : "-") << ','
                    << reason.space_id.value_or("-") << ',' << reason.related_record_id.value_or("-");
                add(row.str());
            }
            if (fault == "faces-at" || fault == "compile-below") {
                REQUIRE(result.counts);
                REQUIRE(result.capacity);
                const auto& planned = map::filled(result.counts).plan;
                const auto raised = planned.span_faces + planned.chart_faces;
                const auto used = fault == "faces-at" ? raised : raised + planned.physical_faces;
                CHECK(map::filled(result.capacity).used == used);
            }
            if (result.buffer) {
                map::roof_evaluation_scratch scratch(*result.buffer);
                int place = 0;
                for (const auto point : fixture.points())
                    for (const auto mode : roof_modes)
                        add(observation_row(index, place++, result.buffer->evaluate(point, mode, scratch)));
            }
            if (fault == "incomplete" || fault == "whole-world" || fault == "threshold-first") {
                const auto answer = evaluate_roof_policy(scene, fixture.points().front(), map::roof_mode::automatic);
                add(observation_row(index, 18, borrow(answer)));
            }
            if (fault == "query-failure" || fault == "whole-world") {
                const map::roof_resources resources{"effective", fixture.intent()};
                const map::roof_acquisition acquired{view, "effective"};
                CHECK_THROWS_AS(static_cast<void>(evaluate_roof_policy(resources, acquired, fixture.points()[3],
                                                                       map::roof_mode::automatic)),
                                std::invalid_argument);
                const auto answer =
                    evaluate_roof_policy(resources, acquired, fixture.points().front(), map::roof_mode::automatic);
                add(observation_row(index, 19, borrow(answer)));
            }
            if (fault == "nan" || fault == "positive-infinity" || fault == "negative-infinity" ||
                fault == "cold-overflow" || fault == "cold-reference-first") {
                const map::roof_resources resources{"effective", fixture.intent()};
                const map::roof_acquisition acquired{view, "effective"};
                const auto observe = [&] {
                    return evaluate_roof_policy(resources, acquired, fixture.points().front(),
                                                map::roof_mode::automatic);
                };
                if (fault == "cold-overflow")
                    CHECK_THROWS_AS(static_cast<void>(observe()), std::overflow_error);
                else if (fault == "cold-reference-first")
                    CHECK_THROWS_AS(static_cast<void>(observe()), std::out_of_range);
                else
                    CHECK_THROWS_AS(static_cast<void>(observe()), std::invalid_argument);
            }
        }
        if (const auto directory = map_trace::environment("KE_MAP_SPACES_DUMP")) {
            std::ofstream dump(std::filesystem::path(*directory) / "roof.native.tsv", std::ios::binary);
            for (const auto& row : compared)
                dump << row << '\n';
        }
        const auto expected = read_rows("fixtures/map/roof-cases.tsv");
        REQUIRE(readable.size() == expected.size());
        for (std::size_t i = 0; i < expected.size(); ++i)
            CHECK(readable[i] == expected[i]);
        const auto digests = read_rows("fixtures/map/roof-groups.tsv");
        REQUIRE(digests.size() == 2);
        CHECK(groups.row("roof", static_cast<long long>(inputs.size() - 1)) == digests[1]);
    }

    TEST_CASE("prism boundaries retain exact peer, shared height and partial upper checks") {
        namespace prism = map::prism_coverage;
        const auto number = [](std::int64_t n) {
            map::exact_value value;
            REQUIRE(map::exact_value::make(n, 1, value) == map::exact_status::ok);
            return value;
        };
        const auto point = [&](std::int64_t x, std::int64_t y, std::int64_t z) -> map::exact_point {
            return {number(x), number(y), number(z)};
        };
        std::pmr::monotonic_buffer_resource memory;
        prism::arithmetic math(memory);
        const map::cell_polygon cell{
            {{number(0), number(0)}, {number(2), number(0)}, {number(2), number(2)}, {number(0), number(2)}}};
        prism::polygon box(&memory);
        for (const auto corner : cell)
            box.push_back(map::wide_xz::from(corner));
        const auto extent = map::paint::polygon_bounds(math, box);
        const prism::occupied_piece above{0, box, extent, {number(0), prism::height(number(2))}};
        const prism::occupied_piece below{1, box, extent, {number(-1), prism::height(number(0))}};
        CHECK_FALSE(prism::overlaps_height(above, below));
        CHECK_FALSE(prism::overlaps_height(below, above));

        const std::array lower{map::surface_triangle{point(0, 0, 0), point(2, 0, 0), point(2, 0, 2)},
                               map::surface_triangle{point(0, 0, 0), point(2, 0, 2), point(0, 0, 2)}};
        const std::array<map::surface_triangle, 1> upper{
            map::surface_triangle{point(0, 2, 0), point(2, 2, 0), point(2, 2, 2)}};
        const auto refined = prism::refine(math, {cell, lower, upper}, {}, memory);
        CHECK(refined.complete_lower);
        CHECK_FALSE(refined.complete_upper);

        const map_space_tests::prepared_roof_fixture nested(6, "nested-room"), equal(6, "nested-equal-room");
        const auto shape = [](const auto& fixture) {
            const map::roof_scene scene{fixture.spaces.view, fixture.intent(), {}, true, false};
            return map::roof_evaluation_buffer::prepare(scene, true);
        };
        const auto clipped = shape(nested);
        const auto coincident = shape(equal);
        REQUIRE(clipped.counts);
        REQUIRE(coincident.counts);
        CHECK(clipped.status() == map::roof_prepare_status::complete_for_scope);
        CHECK(coincident.status() == map::roof_prepare_status::complete_for_scope);
        CHECK(map::filled(clipped.counts).validation_raw_pieces ==
              map::filled(coincident.counts).validation_raw_pieces);

        const auto& view = nested.spaces.view;
        std::vector<const map::topology_record*> records;
        for (const auto& witnessed : view.records) {
            const auto found = view.record(witnessed.reference);
            REQUIRE(found.record != nullptr);
            records.push_back(found.record);
        }
        const map::membership_space_index spaces(view, records);
        const auto parent = spaces.find("d-room"), child = spaces.find("e-room");
        REQUIRE(parent < spaces.spaces().size());
        REQUIRE(child < spaces.spaces().size());
        map::membership_byte_refusal cap;
        prism::workspace workspace(std::size_t{1} << 20U, cap);
        prism::peer_ancestors ancestry(view, spaces, workspace);
        CHECK(ancestry.related(parent, child));
        CHECK(ancestry.related(child, parent));
    }

    TEST_CASE("covered flat room floors retain occupied pieces by sharing the parent polygon") {
        const map_space_tests::prepared_roof_fixture fixture(6, "equal-floor");
        auto& footprint = map_space_tests::edit_record<map::space_footprint>(fixture.spaces.view, "footprint");
        footprint.upper = {map::bound_kind::open_top, {}, {}};
        const map::roof_scene scene{fixture.spaces.view, fixture.intent(), {}, true, false};
        const auto result = map::roof_evaluation_buffer::prepare(scene, true);
        REQUIRE(result.status() == map::roof_prepare_status::complete_for_scope);
        REQUIRE(result.counts);
        const auto& counts = map::filled(result.counts);
        CHECK(counts.validation_shared_floors == 2);
        CHECK(counts.validation_raw_pieces == 4);
    }

    TEST_CASE("a room above a flat parent with a ceiling has no vertical overlap") {
        const map_space_tests::prepared_roof_fixture fixture(6, "equal-floor");
        auto& room = map_space_tests::edit_record<map::prism_domain>(fixture.spaces.view, "room-prism");
        room.lower_y = 4.F;
        room.upper_y = 5.F;
        const map::roof_scene scene{fixture.spaces.view, fixture.intent(), {}, true, false};
        const auto result = map::roof_evaluation_buffer::prepare(scene, true);
        CHECK(result.status() == map::roof_prepare_status::invalid);
        REQUIRE(result.reason());
        const auto& finding = map::filled(result.reason());
        CHECK(finding.detail.reason == map::refusal_reason::space_prism_parent_separation_invalid);
        CHECK(finding.detail.record_id().view() == "room-prism");
    }

    TEST_CASE("the footprint cell cache releases optional rows before a required byte reservation") {
        namespace prism = map::prism_coverage;
        const map_space_tests::prepared_roof_fixture fixture(6);
        const auto& footprint = map_space_tests::edit_record<map::space_footprint>(fixture.spaces.view, "footprint");
        map::membership_byte_refusal refusal;
        constexpr std::size_t limit = 1024;
        prism::workspace memory(limit, refusal);
        prism::footprint_cells cells(memory);
        cells.remember(footprint, footprint.slot_cells.front(), {0, 2, 10, 2});
        const auto shared = cells.find(footprint, footprint.slot_cells.front());
        REQUIRE(shared);
        CHECK(map::filled(shared).last == 2);
        auto other = footprint;
        other.upper = {map::bound_kind::open_top, {}, {}};
        CHECK_FALSE(cells.find(other, footprint.slot_cells.front()));
        prism::workspace::charge required(memory);
        required.reserve(limit);
        CHECK_FALSE(cells.find(footprint, footprint.slot_cells.front()));
        CHECK_FALSE(static_cast<bool>(refusal));
        CHECK(memory.peak() == limit);
    }

    TEST_CASE("a reused footprint overlaps its kernel reservation with retained pieces") {
        namespace prism = map::prism_coverage;
        const khaoz::fp::FpScope scope;
        const map_space_tests::prepared_roof_fixture fixture(6, "equal-floor");
        auto view = fixture.spaces.view;
        view.scope.minimum = {-1e6F, -1e6F};
        view.scope.maximum = {1e6F, 1e6F};
        const auto* witness = view.record_witness("footprint");
        REQUIRE(witness != nullptr);
        const auto* row = view.record(witness->reference).record;
        REQUIRE(row != nullptr);
        const map::topology_record second{"second-footprint", row->value};
        const map::topology_record third{"third-footprint", row->value};
        const std::array footprints{row, &second, &third};
        std::vector<const map::topology_record*> records;
        for (const auto& read : view.records)
            if (const auto found = view.record(read.reference); found.record)
                records.push_back(found.record);
        const map::membership_space_index spaces(view, records);
        map::membership_rect extent{};
        REQUIRE(map::scope_rectangle(view.scope, extent) == map::exact_status::ok);
        const auto measure = [&](std::span<const map::topology_record* const> cells) {
            map::membership_byte_refusal bytes;
            prism::workspace memory(std::size_t{1} << 20U, bytes);
            map::roof_preparation_counts counts{};
            map::membership_face_allowance faces(262'144);
            std::size_t work = 0;
            prism::occupied_clip_work clips(work);
            prism::partition partition(scope, view, spaces, memory, counts, faces, clips);
            partition.build({cells, {}, extent});
            return std::pair{partition.pieces().size(), memory.peak()};
        };
        const auto [two_pieces, two_peak] = measure(std::span(footprints).first(2));
        const auto [three_pieces, three_peak] = measure(footprints);
        REQUIRE(two_pieces != 0);
        CHECK(three_pieces * 2 == two_pieces * 3);
        CHECK(three_peak > two_peak);
    }

    TEST_CASE("prism ring refusals keep the verified phase and authored piece") {
        namespace prism = map::prism_coverage;
        constexpr std::array rects{map::water_rect{0, 0, 2, 2}};
        constexpr std::array addresses{map::lattice_address{0, 0, 1}, map::lattice_address{3, 2, 1},
                                       map::lattice_address{0, 2, 1}, map::lattice_address{2, 0, 1}};
        const std::array rings{map::water_ring(addresses)};
        const map::lattice_frame frame{{1, 1}, {1, 100}, map::row_direction::positive_z};
        const map::topology_record record{"prism", map::prism_domain{{}, {}, {}, {}, {frame, rects, rings}, 0, 1}};
        const std::array witnessed{
            map::space_record_read{{"prism", {"floor", 0, 0}}, map::space_pose{0, 0, 0, 0, 1e-9}}};
        map::map_effective_view view{};
        view.records = witnessed;
        std::pmr::monotonic_buffer_resource memory;
        prism::arithmetic math(memory);
        const khaoz::fp::FpScope scope;
        prism::room_domain room{&record, &std::get<map::prism_domain>(record.value), 0, 0, 0, {}, {}};
        try {
            prism::compile_domain(scope, view, room, math, memory);
            FAIL("the authored ring crosses itself");
        } catch (const map::refusal_error& failure) {
            CHECK(failure.detail.reason == map::refusal_reason::water_domain_self_intersects);
            CHECK(failure.detail.field_path().view() == "Rings[0]");
            CHECK(failure.detail.subject_kind().view() == "ring");
            CHECK(failure.detail.has(map::refusal_field::index));
            CHECK(failure.detail.index() == 0);
        }

        const auto exact = [](std::int64_t n) {
            map::exact_value value;
            REQUIRE(map::exact_value::make(n, 1, value) == map::exact_status::ok);
            return value;
        };
        prism::polygon clockwise(&memory);
        for (const auto point : {map::exact_xz{exact(0), exact(0)}, map::exact_xz{exact(0), exact(1)},
                                 map::exact_xz{exact(1), exact(1)}, map::exact_xz{exact(1), exact(0)}})
            clockwise.push_back(map::wide_xz::from(point));
        map::membership_byte_refusal refusal;
        prism::workspace space(32'768, refusal);
        prism::workspace::charge charge(space);
        prism::pair_budget work(32);
        try {
            (void)prism::convex_parts(math, clockwise, work, charge, room, 1);
            FAIL("the triangulator cannot emit a counter-clockwise ear");
        } catch (const map::refusal_error& failure) {
            CHECK(failure.detail.reason == map::refusal_reason::water_domain_triangulation_failed);
            CHECK(failure.detail.field_path().view() == "Rings[0]");
            CHECK(failure.detail.subject_kind().view() == "ring");
            CHECK(failure.detail.has(map::refusal_field::index));
            CHECK(failure.detail.index() == 0);
        }
    }

    TEST_CASE("a prepared roof buffer keeps two workers' rows independent") {
        map_space_tests::prepared_roof_fixture fixture(6);
        fixture.spaces.view.scope.minimum = {-1e6F, -1e6F};
        fixture.spaces.view.scope.maximum = {1e6F, 1e6F};
        const map::roof_scene scene{fixture.spaces.view, fixture.intent(), {}, true, false};
        const auto result = map::roof_evaluation_buffer::prepare(scene);
        REQUIRE(result.buffer);
        const auto& buffer = map::filled(result.buffer);
        std::array<map::roof_observation, 2> answers{};
        map::roof_evaluation_scratch first(buffer), second(buffer);
        std::barrier start(2);
        const auto point = fixture.points()[0];
        {
            const std::jthread worker_a([&] {
                start.arrive_and_wait();
                answers[0] = buffer.evaluate(point, map::roof_mode::always_hidden, first);
            });
            const std::jthread worker_b([&] {
                start.arrive_and_wait();
                answers[1] = buffer.evaluate(point, map::roof_mode::always_visible, second);
            });
        }
        REQUIRE(answers[0].status == map::membership_status::resolved);
        REQUIRE(answers[1].status == map::membership_status::resolved);
        REQUIRE_FALSE(answers[0].rows.empty());
        REQUIRE(answers[0].rows.size() == answers[1].rows.size());
        CHECK(answers[0].rows.data() != answers[1].rows.data());
        for (std::size_t i = 0; i < answers[0].rows.size(); ++i) {
            CHECK_FALSE(answers[0].rows[i].colour_visible);
            CHECK(answers[1].rows[i].colour_visible);
        }
        CHECK_THROWS_AS(static_cast<void>(buffer.evaluate(point, static_cast<map::roof_mode>(9), first)),
                        std::invalid_argument);
        const map::roof_resources resources{"other", fixture.intent()};
        const map::roof_acquisition acquired{fixture.spaces.view, "effective"};
        CHECK_THROWS_AS(static_cast<void>(evaluate_roof_policy(resources, acquired, point, map::roof_mode::automatic)),
                        std::invalid_argument);
    }

    TEST_CASE("scratch stays with its original geometry after replacing a prepared result in place") {
        const map_space_tests::prepared_roof_fixture fixture(6);
        const map::roof_scene scene{fixture.spaces.view, fixture.intent(), {}, true, false};
        auto result = map::roof_evaluation_buffer::prepare(scene);
        auto replacement = map::roof_evaluation_buffer::prepare(scene);
        REQUIRE(result.buffer);
        REQUIRE(replacement.buffer);
        map::roof_evaluation_scratch scratch(map::filled(result.buffer));
        const auto original = map::filled(result.buffer);
        const auto point = fixture.points().front();
        CHECK_THROWS_AS(
            static_cast<void>(map::filled(replacement.buffer).evaluate(point, map::roof_mode::automatic, scratch)),
            std::invalid_argument);
        result = std::move(replacement);
        CHECK_THROWS_AS(
            static_cast<void>(map::filled(result.buffer).evaluate(point, map::roof_mode::automatic, scratch)),
            std::invalid_argument);
        CHECK(original.evaluate(point, map::roof_mode::automatic, scratch).rows.size() ==
              fixture.intent().roofs.size());
    }

    TEST_CASE("a roof scene with one declared floor and no reads prepares its header") {
        const map_space_tests::prepared_fixture fixture(2);
        auto view = fixture.view;
        view.surfaces = view.surfaces.subspan(1, 1);
        view.reads = {};
        view.records = {};
        const auto built = map::roof_evaluation_buffer::prepare({view, {}, {}, true, false});
        CHECK(built.status() == map::roof_prepare_status::complete_for_scope);
        REQUIRE(built.buffer);
        REQUIRE(built.counts);
        CHECK(map::filled(built.counts).header.records == 0);
        CHECK(map::filled(built.counts).header.cells == 0);
    }

    TEST_CASE("scene roof preparation spends the remaining native byte allowance") {
        const map_space_tests::prepared_roof_fixture fixture(6);
        const auto& view = fixture.spaces.view;
        const map::roof_scene scene{view, fixture.intent(), {}, true, false};
        const auto baseline = map::roof_evaluation_buffer::prepare(scene);
        REQUIRE(baseline.buffer);
        REQUIRE(baseline.counts);
        const auto& baseline_counts = map::filled(baseline.counts);
        const auto header = baseline_counts.header.bytes;
        namespace charge = map::membership_byte_sizes;
        const auto rooms = baseline_counts.header.footprints * charge::bound_demand;
        REQUIRE(rooms > 1);
        const auto faces = scene.limits.prepared_faces;
        for (const auto limits : {map::roof_scene_limits{header, faces}, map::roof_scene_limits{header, 0},
                                  map::roof_scene_limits{header + rooms - 1, faces}}) {
            const auto limited = map::roof_evaluation_buffer::prepare({view, scene.intent, limits, true, false});
            REQUIRE(limited.status() == map::roof_prepare_status::capacity_exceeded);
            REQUIRE(limited.capacity);
            const auto& capacity = map::filled(limited.capacity);
            CHECK(capacity.limit == map::roof_capacity_limit::prepared_bytes);
            CHECK(capacity.used == header);
            CHECK(capacity.demand == header + rooms);
            CHECK(capacity.allowance == limits.prepared_bytes);
        }
        const auto& plan = baseline_counts.plan;
        const auto plan_bytes =
            rooms + map::membership_patch_demands::table_bytes + 2 * map::membership_patch_demands::row_bytes +
            baseline_counts.header.prisms * charge::id + plan.bound_associations * charge::cell_demand;
        const auto cell_bytes = plan.unique_target_slots * charge::cell_product;
        const map::roof_scene limited_scene{
            view, scene.intent, {header + plan_bytes + cell_bytes - 1, faces}, true, false};
        const auto limited = map::roof_evaluation_buffer::prepare(limited_scene);
        REQUIRE(limited.status() == map::roof_prepare_status::capacity_exceeded);
        REQUIRE(limited.counts);
        REQUIRE(limited.capacity);
        const auto& capacity = map::filled(limited.capacity);
        CHECK(capacity.limit == map::roof_capacity_limit::prepared_bytes);
        CHECK(capacity.used == header + plan_bytes);
        CHECK(capacity.demand == capacity.used + cell_bytes);
        CHECK(capacity.allowance == limited_scene.limits.prepared_bytes);
        CHECK(map::filled(limited.counts).plan.unique_target_slots == plan.unique_target_slots);
        const auto policy =
            map::evaluate_roof_policy(limited_scene, fixture.points().front(), map::roof_mode::always_hidden);
        CHECK(policy.status() == map::membership_status::capacity_exceeded);
        CHECK(policy.preparation_failure == map::roof_prepare_status::capacity_exceeded);
        CHECK(policy.rows.empty());
    }

    TEST_CASE("prepared byte boundaries have stable refusal details") {
        const auto rows = read_rows("fixtures/map/roof-byte-limits.tsv");
        REQUIRE(rows.size() > 1);
        for (const auto& line : std::span{rows}.subspan(1)) {
            std::array<std::string, 6> fields;
            std::istringstream columns(line);
            for (auto& field : fields)
                REQUIRE(std::getline(columns, field, '\t'));
            const auto seed = number<int>(fields[0]);
            const auto header = number<std::uint64_t>(fields[3]);
            const auto boundary = number<std::uint64_t>(fields[4]);
            const auto managed = number<std::uint64_t>(fields[5]);
            CAPTURE(line);
            const map_space_tests::roof_byte_fixture fixture(seed, fields[1], number<std::size_t>(fields[2]));
            auto scene = fixture.scene();
            scene.limits.prepared_bytes = managed;
            const auto at_managed = map::roof_evaluation_buffer::prepare(scene);
            CHECK(at_managed.buffer.has_value());
            CHECK(boundary <= managed);
            scene.limits.prepared_bytes = header - 1;
            const auto early = map::roof_evaluation_buffer::prepare(scene);
            REQUIRE(early.capacity);
            CHECK(map::filled(early.capacity).limit == map::roof_capacity_limit::prepared_bytes);
            CHECK(map::filled(early.capacity).demand == header);
            scene.limits.prepared_bytes = boundary - 1;
            const auto below = map::roof_evaluation_buffer::prepare(scene);
            REQUIRE(below.capacity);
            CHECK(below.status() == map::roof_prepare_status::capacity_exceeded);
            CHECK(map::filled(below.capacity).limit == map::roof_capacity_limit::prepared_bytes);
            CHECK(map::filled(below.capacity).demand == boundary);
            CHECK(map::filled(below.capacity).allowance == boundary - 1);
            scene.limits.prepared_bytes = boundary;
            CHECK(map::roof_evaluation_buffer::prepare(scene).buffer);
        }
    }

    TEST_CASE("only captured scene intent determines roof preflight") {
        map_space_tests::prepared_roof_fixture fixture(6);
        const std::array<std::string_view, 2> duplicated{"roof", "roof"};
        fixture.spaces.view.building.roof_ids = duplicated;
        const auto room = map::membership_prepared_view::build(fixture.spaces.view);
        CHECK(std::get<map::membership_prepare_failure>(room).status() == map::membership_prepare_status::invalid);
        const auto roof =
            map::roof_evaluation_buffer::prepare({fixture.spaces.view, fixture.intent(), {}, true, false});
        CHECK(roof.buffer.has_value());
    }

    TEST_CASE("a transformed legacy fallback slot reserves both affine charts") {
        const map_space_tests::prepared_fixture fixture(0, "indoor-inside");
        auto view = fixture.view;
        std::vector<map::effective_surface> surfaces(view.surfaces.begin(), view.surfaces.end());
        const auto floor =
            std::ranges::find_if(surfaces, [](const auto& surface) { return surface.ground.id == "floor"; });
        REQUIRE(floor != surfaces.end());
        floor->indoor = map::space_indoor_span{"inside", {}, 0, 1, {}};
        view.surfaces = surfaces;
        map::membership_demand_counts counts;
        const auto limits = map::membership_prepare_limits{};
        REQUIRE(std::holds_alternative<map::membership_demands>(
            map::plan_membership_demands(view, {}, limits.bytes, &counts)));
        REQUIRE(counts.indoor_target_slots == 1);
        CHECK(counts.chart_faces == 0);
        floor->pose = map::space_pose{0, 0, 0, 0, 1};
        REQUIRE(std::holds_alternative<map::membership_demands>(
            map::plan_membership_demands(view, {}, limits.bytes, &counts)));
        CHECK(counts.chart_faces == 4);
    }
}
