#include "common/fp_scope.hpp"
#include "map_prepared_space_fixture.hpp"
#include "map_trace_environment.hpp"
#include "worlddata/map/space_geometry.hpp"
#include "worlddata/math/portable_math.hpp"

#include "map_ground_trace.hpp"
#include "worlddata/map/membership_cold_geometry.hpp"
#include "worlddata/map/membership_observer.hpp"
#include "worlddata/map/support_selection.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <bit>
#include <charconv>
#include <cmath>
#include <filesystem>
#include <fstream>
#include <limits>
#include <memory>
#include <optional>
#include <ostream>
#include <set>
#include <sstream>
#include <string>
#include <string_view>
#include <vector>

namespace {

namespace map = khaoz::worlddata::map;

constexpr int seeds = 64;

template <class T> T number(std::string_view text) {
    T result{};
    const auto parsed = std::from_chars(text.data(), text.data() + text.size(), result);
    REQUIRE(parsed.ec == std::errc{});
    REQUIRE(parsed.ptr == text.data() + text.size());
    return result;
}

std::string ratio(map::exact_value value) {
    return std::to_string(value.numerator()) + "/" + std::to_string(value.denominator());
}

std::string witness(const map::space_read_witness& value) {
    return std::string(value.snapshot_id) + "," + std::string(value.scoped_digest) + "," +
           std::to_string(value.frame.x) + "," + std::to_string(value.frame.z) + "," +
           std::to_string(value.query_policy_version) + "," + (value.complete ? "1" : "0");
}

std::array<std::string, 11> load_scope(std::ifstream& source) {
    std::string row;
    REQUIRE(std::getline(source, row));
    if (row.ends_with('\r'))
        row.pop_back();
    std::istringstream columns(row);
    std::array<std::string, 11> fields;
    for (auto& field : fields)
        REQUIRE(std::getline(columns, field, '\t'));
    std::string extra;
    REQUIRE(!std::getline(columns, extra, '\t'));
    return fields;
}

void take_scope(map::map_effective_view& view, const std::array<std::string, 11>& fields) {
    view.scope.frame = {number<std::int16_t>(fields[1]), number<std::int16_t>(fields[2])};
    const auto from_bits = [](const std::string& text) { return std::bit_cast<float>(number<std::uint32_t>(text)); };
    view.scope.minimum = {from_bits(fields[3]), from_bits(fields[4])};
    view.scope.maximum = {from_bits(fields[5]), from_bits(fields[6])};
    view.witness = {fields[7], fields[8], view.scope.frame, number<std::int32_t>(fields[9]), fields[10] == "1"};
}

std::vector<map::membership_frame_point> points(const map_space_tests::prepared_fixture& fixture) {
    const khaoz::fp::FpScope scope;
    std::vector<map::membership_frame_point> result;
    result.reserve(93);
    const auto plus = std::numeric_limits<float>::infinity(), minus = -plus;
    const auto emit = [&](map::exact_xz p) {
        const auto x = p.x.to_single(), z = p.z.to_single();
        const map::membership_frame frame{static_cast<std::int16_t>(std::nearbyint(x / 128.0F)),
                                          static_cast<std::int16_t>(std::nearbyint(z / 128.0F))};
        const auto local_x = x - static_cast<float>(frame.x) * 128.0F;
        const auto local_z = z - static_cast<float>(frame.z) * 128.0F;
        for (const auto y :
             {-1.0F, 0.0F, 0.25F, 0.5F, 1.0F, std::nextafter(2.0F, minus), 2.0F, 2.125F, 2.25F, 3.25F, 5.0F})
            result.push_back({frame, local_x, y, local_z});
        result.push_back({frame, local_x, 0.5F, std::nextafter(local_z, plus)});
        result.push_back({frame, std::nextafter(local_x, minus), 0.5F, local_z});
    };
    for (const auto point : fixture.portal_points)
        emit(point);
    for (const auto point : fixture.centres)
        emit(point);
    const auto& volume = fixture.view.scope;
    result.push_back({volume.frame, volume.minimum.x - 2.0F, 0, volume.minimum.z});
    result.push_back({{}, 0x1p-63F, 0, 0});
    return result;
}

void compare(std::string_view name, const std::vector<std::string>& rows) {
    std::ifstream file("fixtures/map/" + std::string(name), std::ios::binary);
    REQUIRE(file.is_open());
    std::string expected;
    for (const auto& row : rows) {
        REQUIRE(std::getline(file, expected));
        if (expected.ends_with('\r'))
            expected.pop_back();
        CHECK(row == expected);
    }
    CHECK(!std::getline(file, expected));
}

} // namespace

TEST_SUITE("map_spaces") {

    TEST_CASE("prepared observer batches match managed scratch") {
        std::ifstream scopes("fixtures/map/space-observation-scopes.tsv", std::ios::binary);
        REQUIRE(scopes.is_open());
        std::string header;
        REQUIRE(std::getline(scopes, header));
        std::vector<std::string> rows{"scenario\tplace\tstatus\tspace\texact\twitness"};
        std::vector<std::string> groups{"group\tcount\titems\tkinds\tsha256"};
        map_ground_tests::group group;
        map_ground_tests::words words;
        const auto dump = map_trace::environment("KE_MAP_SPACES_DUMP");
        std::ofstream details;
        if (dump)
            details.open(std::filesystem::path(*dump) / "observation.native.tsv");
        constexpr std::array extra_seeds{2, 6, 1, 1, 1, 6, 6, 2, 1};
        constexpr std::array extra_faults{"alias-chain", "equal-floor", "floor-hole", "floor-hole", "", "", "",
                                          "competing",   "short-band"};
        constexpr std::array shape_seeds{2, 6, 6, 6, 6, 6, 6};
        constexpr std::array shape_faults{"wide-border",  "twin-rooms",  "alias-twins", "prism-cycle",
                                          "concave-room", "nested-room", "deep-rooms"};
        for (int scenario = 0; scenario < seeds + 21; ++scenario) {
            const auto at = static_cast<std::size_t>(scenario < seeds ? 0 : scenario - seeds);
            int seed = scenario;
            std::string_view fault;
            if (at >= 14) {
                seed = shape_seeds[at - 14];
                fault = shape_faults[at - 14];
            } else if (at >= 9) {
                seed = 1;
                fault = "ceiling-named-opening";
            } else if (scenario >= seeds) {
                seed = extra_seeds[at];
                fault = extra_faults[at];
            }
            const bool allowance = scenario >= seeds + 9 && scenario < seeds + 14;
            std::optional<map::space_query_limits> limits;
            if ((scenario >= 67 && scenario <= 70) || allowance || fault == "deep-rooms") {
                map::space_query_limits wanted;
                if (scenario == 67)
                    wanted.candidate_patches = 0;
                else if (scenario == 68)
                    wanted.inspected_faces = 0;
                else if (scenario == 69)
                    wanted.record_reads = 0;
                else if (scenario == 70)
                    wanted.inspected_faces = 3;
                else if (fault == "deep-rooms")
                    wanted.record_depth = 0;
                else
                    wanted.inspected_faces = 4 + 2 * (scenario - seeds - 9);
                limits = wanted;
            }
            map_space_tests::prepared_fixture fixture(seed, fault, limits, false, scenario == 69);
            const auto fields = load_scope(scopes);
            REQUIRE(number<int>(fields[0]) == scenario);
            take_scope(fixture.view, fields);
            const auto built = map::membership_prepared_view::build(fixture.view);
            INFO("scenario " << scenario);
            REQUIRE(std::holds_alternative<map::membership_prepared_view>(built));
            map::membership_observer reader(std::get<map::membership_prepared_view>(built));
            const auto queries = points(fixture);
            std::vector<map::membership_observation> answers(queries.size());
            reader.query(fixture.view, queries, answers);
            for (std::size_t i = 0; i < answers.size(); ++i) {
                const auto& a = answers[i];
                const auto status = static_cast<int>(a.status);
                auto row = std::to_string(scenario) + "\t" + std::to_string(i) + "\t" + std::to_string(status) + "\t" +
                           std::string(a.space.value_or("-")) + "\t" + ratio(a.point.x) + "," + ratio(a.point.y) + "," +
                           ratio(a.point.z) + "\t" + witness(a.witness);
                words.clear();
                words.text(row);
                group.add(words.digest());
                group.tally(status);
                if (details.is_open())
                    details << row << '\n';
                if (scenario < 2 || scenario >= seeds)
                    rows.push_back(std::move(row));
            }
        }
        groups.push_back(group.row("observer", seeds + 21));
        compare("space-observation-cases.tsv", rows);
        compare("space-observation-groups.tsv", groups);
    }

} // TEST_SUITE

namespace {

std::string part_text(const map::membership_occupied_part& part) {
    auto path = std::string{};
    for (const auto item : part.path)
        path.append(path.empty() ? "" : "/").append(item);
    const auto field = [](std::string_view value) { return std::string(value.empty() ? "-" : value); };
    return std::string(part.space) + "," + std::string(part.owner) + "," + ratio(part.lower) + "," +
           (part.upper ? ratio(*part.upper) : "-") + "," + std::string(part.floor.owner) + "," +
           std::string(part.ceiling.owner) + "," + field(part.floor.role) + "," + field(part.ceiling.role) + "," +
           field(part.floor.digest) + "," + field(part.ceiling.digest) + "," + field(map::occupied_fragment(part)) +
           "," + (part.portal ? "1" : "0") + "," + path;
}

std::string keys(std::span<const std::string_view> values) {
    std::string result;
    for (const auto key : values)
        result.append(result.empty() ? "" : ",").append(key);
    return result;
}

std::string cold_text(const map::membership_cold_observation& a, bool include_part) {
    const auto selected = a.selected ? &*a.selected : nullptr;
    return "member:" + std::to_string(static_cast<int>(a.status())) + ":" + std::string(a.space.value_or("-")) + ":" +
           keys(a.parents) + ":" + keys(a.domain_keys) + ":" + std::string(a.legacy ? a.legacy->policy : "-") + ":" +
           ratio(a.point.x) + "," + ratio(a.point.y) + "," + ratio(a.point.z) + ":" +
           (selected == nullptr ? std::string("-") : map::occupied_fragment(*selected)) + ":" +
           (include_part && selected != nullptr ? part_text(*selected) : "-") + ":" +
           std::string(a.witness.scoped_digest);
}

std::string float_bits(float value) { return std::to_string(std::bit_cast<std::uint32_t>(value)); }

std::string normal_text(const std::optional<map::float3>& normal) {
    return normal ? float_bits(normal->x) + "/" + float_bits(normal->y) + "/" + float_bits(normal->z) : "-";
}

std::string face_text(const std::optional<map::support_face_key>& face) {
    if (!face)
        return "-";
    return std::string(face->owner) + "/" + std::string(face->patch.surface_id) + "/" +
           std::to_string(face->patch.slot_x) + "/" + std::to_string(face->patch.slot_z) + "/" +
           std::to_string(face->cell) + "/" + std::to_string(face->parent) + "/" + std::to_string(face->child) + "/" +
           std::to_string(static_cast<int>(face->side));
}

std::string reference_text(const std::optional<map::record_ref>& ref) {
    return ref ? std::string(ref->id) + "/" + std::string(ref->anchor.surface_id) + "/" +
                     std::to_string(ref->anchor.slot_x) + "/" + std::to_string(ref->anchor.slot_z)
               : "-";
}

std::string support_text(const map::support_outcome& outcome) {
    const auto& a = outcome.result;
    auto result = std::to_string(static_cast<int>(a.status())) + "," + face_text(a.face) + "," + float_bits(a.world_y) +
                  "," + normal_text(a.normal) + "," + std::string(a.legacy ? a.legacy->policy : "-") + "," +
                  std::string(a.space.value_or("-")) + "," + reference_text(a.via) + "," +
                  std::string(a.witness.scoped_digest) + ":";
    bool first = true;
    for (const auto& row : outcome.candidates) {
        if (!first)
            result += '|';
        first = false;
        result += face_text(row.face) + "," + ratio(row.height) + "," + normal_text(row.normal) + "," +
                  std::string(row.space.value_or("-")) + "," + reference_text(row.via);
    }
    return result;
}

std::string_view take_refusal_field(std::string_view& row) {
    const auto split = row.find('|');
    const auto field = row.substr(0, split);
    row.remove_prefix(split == std::string_view::npos ? row.size() : split + 1);
    return field;
}

std::string refusal_text(const std::optional<map::space_refusal>& reason, std::span<const std::string_view> owners) {
    auto row = reason ? map_space_tests::refusal_row(*reason) : std::string("-");
    if (!owners.empty()) {
        std::string names;
        for (const auto id : owners)
            names.append(names.empty() ? "" : ", ").append(id);
        row += "|owners=" + map_ground_tests::hex(names);
    }
    return row;
}

void compare_text_refusal(std::string_view expected, std::string_view actual) {
    const auto category = take_refusal_field(expected);
    INFO(category);
    const auto reason = take_refusal_field(expected);
    if (reason == "-") {
        CHECK(actual == "-");
        return;
    }
    REQUIRE(take_refusal_field(actual) == "refused");
    CHECK(take_refusal_field(actual) == reason);
    while (!expected.empty()) {
        const auto field = take_refusal_field(expected);
        auto fields = actual;
        bool found = false;
        while (!fields.empty() && !found)
            found = take_refusal_field(fields) == field;
        INFO(field);
        CHECK(found);
    }
}

void compare_reasons(std::string_view file, const std::vector<std::string>& rows) {
    std::ifstream from("fixtures/map/" + std::string(file), std::ios::binary);
    REQUIRE(from.is_open());
    std::string expected;
    for (const auto& row : rows) {
        REQUIRE(std::getline(from, expected));
        if (expected.ends_with('\r'))
            expected.pop_back();
        const auto first = expected.rfind('\t') + 1;
        const auto coded = std::string_view(expected).substr(first);
        if (coded.starts_with("text/")) {
            const auto actual = std::string_view(row);
            const auto last = actual.rfind('\t') + 1;
            REQUIRE(actual.substr(0, last) == std::string_view(expected).substr(0, first));
            compare_text_refusal(coded, actual.substr(last));
        } else {
            CHECK(row == expected);
        }
    }
    CHECK(!std::getline(from, expected));
}

// Everything a caller can read from an answer.
std::string result_text(const map::membership_cold_result& a) {
    const auto& seen = a.observation;
    auto text = cold_text(seen, true) + ";at:" + std::to_string(seen.presentation.frame.x) + "," +
                std::to_string(seen.presentation.frame.z) + "," + float_bits(seen.presentation.x) + "," +
                float_bits(seen.presentation.y) + "," + float_bits(seen.presentation.z) +
                ";refusal:" + refusal_text(seen.reason(), seen.overlap_owners) +
                ";context:" + (a.context_available ? "1" : "0") + (a.prepared ? "1" : "0") + ";column:";
    for (const auto& part : a.column)
        text += part_text(part) + "," + reference_text(part.authored_parent) + "|";
    if (seen.selected)
        text += ";authored:" + reference_text(seen.selected->authored_parent);
    return text;
}

struct kept_scene {
    kept_scene(int seed, std::string_view fault, std::optional<map::space_query_limits> limits)
        : fixture(seed, fault, limits, false, fault == "tight-reads") {}

    map_space_tests::prepared_fixture fixture;
    std::array<std::string, 11> fields;
    std::vector<map::space_patch_read> reads;
    std::optional<map::membership_cold_view> cold;
};

// Asks a question again with one worker's memory and result, which live across every scene.
class warm_worker {
  public:
    void repeat(const map::membership_cold_view& view, const map::membership_cold_result& fresh,
                map::membership_frame_point at, std::optional<map::exact_point> exact,
                const map::membership_bound_context* shared, bool column, bool point_budget = false) {
        map::query_cold_membership(view, at, exact, {}, shared, column, point_budget, scratch_, result_);
        CHECK(result_text(result_) == result_text(fresh));
    }

    // The same question over the context that the worker's own last answer prepared.
    void follow(const map::membership_cold_view& view, const map::membership_cold_result& fresh,
                map::membership_frame_point at, std::optional<map::exact_point> exact) {
        if (result_.prepared)
            repeat(view, fresh, at, exact, &*result_.prepared, false);
    }

  private:
    map::membership_cold_scratch scratch_;
    map::membership_cold_result result_;
};

} // namespace

TEST_SUITE("map_support_seeds") {

    TEST_CASE("cold membership columns and support match C#") {
        constexpr int cold_seeds = 32;
        std::ifstream scopes("fixtures/map/space-cold-scopes.tsv", std::ios::binary);
        REQUIRE(scopes.is_open());
        std::string header;
        REQUIRE(std::getline(scopes, header));
        std::vector<std::string> rows{"scene\tplace\tanswer"};
        std::vector<std::string> groups{"group\tcount\titems\tkinds\tsha256"};
        map_ground_tests::group group;
        map_ground_tests::words words;
        const auto dump = map_trace::environment("KE_MAP_SPACES_DUMP");
        std::ofstream details;
        if (dump)
            details.open(std::filesystem::path(*dump) / "cold.native.tsv");
        constexpr std::array extra_seeds{2, 6, 1, 2, 1, 7, 2, 2, 2, 2, 2, 4, 4, 4, 6, 6, 6, 6, 6, 2,
                                         2, 2, 2, 2, 2, 2, 2, 6, 2, 1, 1, 2, 2, 2, 2, 2, 2, 6, 6, 6,
                                         6, 2, 2, 2, 2, 2, 2, 2, 1, 1, 1, 6, 2, 4, 6, 6, 7, 6, 6, 6};
        constexpr std::array extra_faults{"alias-chain",
                                          "equal-floor",
                                          "floor-hole",
                                          "competing",
                                          "short-band",
                                          "portal-over-face-miss",
                                          "seam-tie",
                                          "independent-tie",
                                          "",
                                          "",
                                          "",
                                          "",
                                          "",
                                          "",
                                          "concave-room",
                                          "room-hole",
                                          "nested-room",
                                          "nested-room",
                                          "self-cross-room",
                                          "parent-cycle",
                                          "broken-parent",
                                          "child-cave",
                                          "chain-mid",
                                          "chain-height",
                                          "chain-top-height",
                                          "chain-edge-unsourced",
                                          "chain-authored-sourced",
                                          "null-instance",
                                          "outside-scope",
                                          "ceiling-named-opening",
                                          "ceiling-unnamed-opening",
                                          "far-known-empty",
                                          "far-unloaded",
                                          "far-missing",
                                          "far-corrupt",
                                          "ceiling-corrupt",
                                          "wide-border",
                                          "twin-rooms",
                                          "alias-twins",
                                          "prism-cycle",
                                          "deep-rooms",
                                          "tight-2",
                                          "tight-4",
                                          "tight-6",
                                          "borders",
                                          "slope",
                                          "extra-demands",
                                          "scope-heights",
                                          "indoor-inside",
                                          "vertical-portal",
                                          "vertical-opening",
                                          "tight-reads",
                                          "known-empty-lower",
                                          "pose-legacy",
                                          "pose-room",
                                          "pose-surfaces",
                                          "pose-mixed",
                                          "pose-record-namespace",
                                          "pose-prism-world-order",
                                          "pose-prism-local-order"};
        const khaoz::fp::FpScope fp;
        warm_worker worker;
        // Every status each entry can give appears somewhere in these scenes.
        map_ground_tests::group singles, columns, supports;
        std::set<map::membership_status> single_kinds, column_kinds;
        std::set<map::support_status> support_kinds;
        std::vector<std::string> reasons{"scene\tplace\twhy"};
        std::vector<std::unique_ptr<kept_scene>> scenes;
        for (int scenario = 0; scenario < cold_seeds + static_cast<int>(extra_faults.size()); ++scenario) {
            const auto seed =
                scenario < cold_seeds ? scenario : extra_seeds[static_cast<std::size_t>(scenario - cold_seeds)];
            const std::string_view fault =
                scenario < cold_seeds ? "" : extra_faults[static_cast<std::size_t>(scenario - cold_seeds)];
            std::optional<map::space_query_limits> limits;
            if (fault == "deep-rooms") {
                map::space_query_limits wanted;
                wanted.record_depth = 0;
                limits = wanted;
            }
            if (fault.starts_with("tight-")) {
                map::space_query_limits wanted;
                if (fault == "tight-reads")
                    wanted.record_reads = 0;
                else
                    wanted.inspected_faces = fault.back() - '0';
                limits = wanted;
            }
            auto& scene = *scenes.emplace_back(std::make_unique<kept_scene>(seed, fault, limits));
            auto& fixture = scene.fixture;
            auto& fields = scene.fields;
            fields = load_scope(scopes);
            REQUIRE(number<int>(fields[0]) == scenario);
            take_scope(fixture.view, fields);
            auto& acquired_reads = scene.reads;
            acquired_reads.assign(fixture.view.reads.begin(), fixture.view.reads.end());
            if (scenario >= 40 && scenario <= 45) {
                constexpr std::array states{map::surface_patch_status::known_empty, map::surface_patch_status::unloaded,
                                            map::surface_patch_status::missing};
                auto& ceiling = acquired_reads.front();
                ceiling.status = states[static_cast<std::size_t>((scenario - 40) % 3)];
                ceiling.payload = nullptr;
                ceiling.digest = {};
                fixture.view.reads = acquired_reads;
                if (ceiling.status != map::surface_patch_status::known_empty)
                    fixture.view.status = map::space_acquire_status::incomplete;
            }
            if (scenario == 49)
                fixture.view.scope.limits.record_depth = 0;
            if (fault == "outside-scope")
                fixture.view.scope.min_y = 1e-25F;
            if (fault == "scope-heights") {
                fixture.view.scope.min_y = 0.0F;
                fixture.view.scope.max_y = 1.2F;
            }
            const auto& cold = scene.cold.emplace(fixture.view);
            std::size_t place = 0;
            const auto emit = [&](const std::string& answer, const std::optional<map::space_refusal>& why = {},
                                  std::span<const std::string_view> owners = {}) {
                reasons.push_back(std::to_string(scenario) + "\t" + std::to_string(place) + "\t" +
                                  refusal_text(why, owners));
                auto row = std::to_string(scenario) + "\t" + std::to_string(place++) + "\t" + answer;
                words.clear();
                words.text(row);
                group.add(words.digest());
                if (details.is_open())
                    details << row << '\n';
                if (scenario < 3 || scenario >= cold_seeds)
                    rows.push_back(std::move(row));
            };
            const auto single = [&](const map::membership_cold_observation& seen, std::string_view label,
                                    bool with_part = true) {
                singles.tally(static_cast<int>(seen.status()));
                single_kinds.insert(seen.status());
                emit(std::string(label) + cold_text(seen, with_part), seen.reason(), seen.overlap_owners);
            };
            const auto supported = [&](std::string_view label, const map::support_outcome& chosen) {
                supports.tally(static_cast<int>(chosen.result.status()));
                support_kinds.insert(chosen.result.status());
                emit(std::string(label) + support_text(chosen), chosen.result.reason(), chosen.result.overlap_owners);
            };
            map::exact_value height;
            REQUIRE(map::exact_value::make(3, 2, height) == map::exact_status::ok);
            for (const auto point : {fixture.portal_points[1], fixture.portal_points[2], fixture.portal_points[3],
                                     fixture.centres[0], fixture.centres[1]}) {
                const map::exact_point world{point.x, height, point.z};
                const auto frame = map::cold_presentation(fp, fixture.view.scope, world);
                const auto member = map::query_cold_membership(cold, frame, world);
                single(member.observation, "");
                const auto column = map::query_cold_membership(cold, frame, {}, {}, nullptr, true);
                worker.repeat(cold, member, frame, world, nullptr, false);
                worker.follow(cold, member, frame, world);
                worker.repeat(cold, column, frame, {}, nullptr, true);
                std::string canonical = "column:" + std::to_string(static_cast<int>(column.observation.status())) + ":";
                bool first = true;
                for (const auto& part : column.column) {
                    if (!first)
                        canonical += '|';
                    first = false;
                    canonical += part_text(part);
                }
                columns.tally(static_cast<int>(column.observation.status()));
                column_kinds.insert(column.observation.status());
                emit(canonical, column.observation.reason());
                if (member.prepared) {
                    const auto replay = map::query_cold_membership(cold, frame, world, {}, &*member.prepared);
                    emit("shared:" + cold_text(replay.observation, false), replay.observation.reason(),
                         replay.observation.overlap_owners);
                    worker.repeat(cold, replay, frame, world, &*member.prepared, false);
                    const auto counted =
                        map::query_cold_membership(cold, frame, world, {}, &*member.prepared, false, true);
                    worker.repeat(cold, counted, frame, world, &*member.prepared, false, true);
                } else {
                    emit("shared-refused:" + std::to_string(static_cast<int>(member.observation.status())),
                         member.observation.reason(), member.observation.overlap_owners);
                }
                map::support_request request{frame, {}, {}, {}, 2, 2, {}};
                if (fault == "seam-tie" || fault == "independent-tie") {
                    auto named_peer = request;
                    named_peer.surface = "peer-floor";
                    request.current = map::select_support(cold, named_peer, true, world).result.face;
                    request.space = "a-cave";
                }
                const auto support = map::select_support(cold, request);
                supported("support:", support);
                const auto buffer = map::copy_support_candidates(support, {});
                emit("buffer:" + std::to_string(static_cast<int>(buffer.status)) + ":" + std::to_string(buffer.count) +
                     ":" + std::to_string(buffer.required));
                auto named = request;
                named.surface = "floor";
                supported("named:", map::select_support(cold, named, true, world));
            }
            // Below the twins the part around them ends where the first of the two begins.
            if (fault == "twin-rooms" || fault == "alias-twins") {
                map::exact_value low;
                REQUIRE(map::exact_value::make(1, 2, low) == map::exact_status::ok);
                for (const auto centre : fixture.centres) {
                    const map::exact_point world{centre.x, low, centre.z};
                    const auto frame = map::cold_presentation(fp, fixture.view.scope, world);
                    const auto below = map::query_cold_membership(cold, frame, world);
                    single(below.observation, "low:");
                    worker.repeat(cold, below, frame, world, nullptr, false);
                }
            }
            const auto at = [&](std::size_t centre) {
                return map::exact_point{fixture.centres[centre].x, height, fixture.centres[centre].z};
            };
            const auto fraction = [](std::int64_t numerator, std::int64_t denominator) {
                map::exact_value value;
                REQUIRE(map::exact_value::make(numerator, denominator, value) == map::exact_status::ok);
                return value;
            };
            const auto raised = [](map::exact_point p, map::exact_value y) { return map::exact_point{p.x, y, p.z}; };
            const auto framed = [&](const map::exact_point& world) {
                return map::cold_presentation(fp, fixture.view.scope, world);
            };
            const auto ask = [&](const map::exact_point& world, std::string_view space) {
                return map::support_request{framed(world), {}, space, {}, 2, 2, {}};
            };
            const auto choose = [&](const map::support_request& asked, const map::exact_point& world,
                                    const map::membership_bound_context* context = nullptr) {
                return map::select_support(cold, asked, false, world, context);
            };
            if (fault == "borders") {
                const auto stack = map::query_cold_membership(cold, framed(at(0)), {}, {}, nullptr, true);
                const auto top =
                    std::ranges::find_if(stack.column, [](const auto& part) { return part.upper.has_value(); });
                REQUIRE(top != stack.column.end());
                const auto one = fraction(1, 1), step = fraction(1, 1048576);
                map::exact_value under_one, under_top;
                REQUIRE(one.subtract(step, under_one) == map::exact_status::ok);
                REQUIRE(top->upper->subtract(step, under_top) == map::exact_status::ok);
                for (const auto y : {under_one, one, under_top, *top->upper}) {
                    const auto world = raised(at(0), y);
                    single(map::query_cold_membership(cold, framed(world), world).observation, "edge-single:");
                }
                for (const float reach : {0.5F, std::nextafter(0.5F, 0.0F)}) {
                    const auto under = raised(at(0), fraction(1, 2)), over = raised(at(0), fraction(3, 2));
                    auto up = ask(under, "a-cave"), down = ask(over, "a-cave");
                    up.step_up = reach;
                    down.drop_down = reach;
                    supported("edge-up:", choose(up, under));
                    supported("edge-down:", choose(down, over));
                }
                for (const std::string_view surface : {"floor", "ceiling"}) {
                    auto filtered = ask(at(0), "a-cave");
                    filtered.surface = surface;
                    supported("edge-filter:", choose(filtered, at(0)));
                }
                // A cell beside the footprint holds no part, and a coordinate too fine for the exact numbers none
                // either.
                map::exact_value width, further;
                REQUIRE(at(1).x.subtract(at(0).x, width) == map::exact_status::ok);
                REQUIRE(at(1).x.add(width, further) == map::exact_status::ok);
                const map::membership_frame_point fine{fixture.view.scope.frame, std::ldexp(1.0F, -63), 0.5F, 0.0F};
                for (const auto where : {framed({further, height, at(1).z}), fine}) {
                    const auto column = map::query_cold_membership(cold, where, {}, {}, nullptr, true);
                    columns.tally(static_cast<int>(column.observation.status()));
                    column_kinds.insert(column.observation.status());
                    std::string listed =
                        "edge-column:" + std::to_string(static_cast<int>(column.observation.status())) + ":";
                    for (std::size_t i = 0; i < column.column.size(); ++i)
                        listed += (i == 0 ? "" : "|") + part_text(column.column[i]);
                    emit(listed, column.observation.reason());
                    worker.repeat(cold, column, where, {}, nullptr, true);
                }
                const auto tiny = map::query_cold_membership(cold, fine);
                single(tiny.observation, "edge-fine:");
                worker.repeat(cold, tiny, fine, {}, nullptr, false);
                supported("edge-fine:", map::select_support(cold, {fine, {}, {}, {}, 2, 2, {}}));
                const auto held = map::query_cold_membership(cold, framed(at(0)), at(0));
                REQUIRE(held.prepared);
                for (const auto world : {at(0), at(1)}) {
                    const auto chosen = choose(ask(world, "a-cave"), world, &*held.prepared);
                    if (chosen.result.status() == map::support_status::context_unprepared)
                        emit("edge-shared:unprepared");
                    else
                        supported("edge-shared:", chosen);
                }
            }
            if (fault == "slope") {
                auto asked = ask(at(0), "a-cave");
                const auto hit = choose(asked, at(0));
                supported("edge-slope:", hit);
                if (hit.result.normal) {
                    const float angle = khaoz::worlddata::math::acosf(std::clamp(hit.result.normal->y, -1.0F, 1.0F));
                    for (const float limit : {angle, std::nextafter(angle, 0.0F)}) {
                        asked.slope = limit;
                        supported("edge-slope:", choose(asked, at(0)));
                    }
                }
            }
            if (fault == "extra-demands") {
                const auto* floor = fixture.view.surface("floor");
                REQUIRE(floor != nullptr);
                map::lattice_cell cell{};
                REQUIRE(map::cell_under(floor->ground.frame, {at(1).x, at(1).z}, cell) == map::exact_status::ok);
                std::vector<map::membership_bound_request> more;
                for (const std::string_view id : {"floor", "ceiling"}) {
                    const auto read = std::ranges::find(fixture.view.reads, map::patch_for_cell(id, cell),
                                                        &map::space_patch_read::key);
                    REQUIRE(read != fixture.view.reads.end());
                    const auto index = static_cast<std::size_t>(read - fixture.view.reads.begin());
                    more.push_back({{index, map::slot_cell(cell.x, cell.z)}, {}});
                }
                const auto with = map::query_cold_membership(cold, framed(at(0)), at(0), more);
                single(with.observation, "edge-extra:", false);
                if (with.prepared) {
                    const auto there =
                        map::query_cold_membership(cold, framed(at(1)), at(1), {}, &*with.prepared).observation;
                    if (there.status() == map::membership_status::context_unprepared)
                        emit("edge-extra-at:unprepared");
                    else
                        single(there, "edge-extra-at:", false);
                }
            }
            const auto fine_step = fraction(1, 1048576);
            const auto less = [](map::exact_value from, map::exact_value by) {
                map::exact_value result;
                REQUIRE(from.subtract(by, result) == map::exact_status::ok);
                return result;
            };
            const auto more = [](map::exact_value from, map::exact_value by) {
                map::exact_value result;
                REQUIRE(from.add(by, result) == map::exact_status::ok);
                return result;
            };
            if (fault == "scope-heights") {
                auto where = framed(at(1));
                for (const float y : {-0.015625F, 0.0F, 1.2F, std::nextafter(1.2F, 2.0F)}) {
                    where.y = y;
                    const auto seen = map::query_cold_membership(cold, where);
                    single(seen.observation, "edge-heights:", false);
                    worker.repeat(cold, seen, where, {}, nullptr, false);
                    supported("edge-heights:", map::select_support(cold, {where, {}, "a-cave", {}, 2, 2, {}}));
                }
                const auto highest = fraction(10066330, 8388608);
                for (const auto y :
                     {less(fraction(0, 1), fine_step), fraction(0, 1), highest, more(highest, fine_step)}) {
                    const auto world = raised(at(1), y);
                    single(map::query_cold_membership(cold, framed(world), world).observation, "edge-heights-exact:");
                    supported("edge-heights-exact:", choose(ask(world, "a-cave"), world));
                }
            }
            // The span holds from three to nine height units over its floor, the lower end included.
            if (fault == "indoor-inside") {
                const auto listed = map::query_cold_membership(cold, framed(at(1)), {}, {}, nullptr, true);
                const auto floor =
                    std::ranges::find_if(listed.column, [](const auto& part) { return part.space == "a-cave"; });
                REQUIRE(floor != listed.column.end());
                const auto low = more(floor->lower, fraction(3, 100)), high = more(floor->lower, fraction(9, 100));
                for (const auto y : {less(low, fine_step), low, less(high, fine_step), high}) {
                    const auto world = raised(at(1), y);
                    single(map::query_cold_membership(cold, framed(world), world).observation, "edge-indoor:");
                }
            }
            if (fault == "vertical-portal" || fault == "vertical-opening")
                for (const auto point : {fixture.portal_points[1], fixture.portal_points[2], fixture.portal_points[3],
                                         fixture.centres[0], fixture.centres[1]}) {
                    const map::exact_point world{point.x, height, point.z};
                    supported("edge-link:", choose(ask(world, "f-upper"), world));
                }
            const auto first =
                map::query_cold_membership(cold, map::cold_presentation(fp, fixture.view.scope, at(0)), at(0));
            if (!first.prepared) {
                emit("crossed-none");
            } else {
                const auto other = map::query_cold_membership(
                    cold, map::cold_presentation(fp, fixture.view.scope, at(1)), at(1), {}, &*first.prepared);
                worker.repeat(cold, other, map::cold_presentation(fp, fixture.view.scope, at(1)), at(1),
                              &*first.prepared, false);
                if (other.observation.status() == map::membership_status::context_unprepared)
                    emit("crossed:unprepared");
                else
                    single(other.observation, "crossed:", false);
            }
        }
        // Scenes from both ends, single and column, inside and far outside.
        map::exact_value height, away;
        REQUIRE(map::exact_value::make(3, 2, height) == map::exact_status::ok);
        REQUIRE(map::exact_value::make(4096, 1, away) == map::exact_status::ok);
        for (std::size_t i = 0; i < 2 * scenes.size(); ++i) {
            const auto& scene = *scenes[i % 2 == 0 ? i / 2 : scenes.size() - 1 - i / 2];
            const auto centre = scene.fixture.centres[0];
            for (const auto x : {centre.x, away, centre.x}) {
                const map::exact_point world{x, height, centre.z};
                const auto frame = map::cold_presentation(fp, scene.fixture.view.scope, world);
                for (const bool column : {false, true}) {
                    const std::optional<map::exact_point> exact = column ? std::nullopt : std::optional{world};
                    const auto fresh = map::query_cold_membership(*scene.cold, frame, exact, {}, nullptr, column);
                    worker.repeat(*scene.cold, fresh, frame, exact, nullptr, column);
                }
            }
        }
        const auto scenes_count = cold_seeds + static_cast<int>(extra_faults.size());
        groups.push_back(group.row("cold-support", scenes_count));
        groups.push_back(singles.row("kinds-single", scenes_count));
        groups.push_back(columns.row("kinds-column", scenes_count));
        groups.push_back(supports.row("kinds-support", scenes_count));
        // A column lists every part, so no point of it can be ambiguous. The legacy fallback is a support status.
        CHECK(single_kinds.size() == 7);
        CHECK(column_kinds.size() == 6);
        CHECK(support_kinds.size() == 8);
        if (dump) {
            std::ofstream reason_dump(std::filesystem::path(*dump) / "cold.native-refusals.tsv");
            for (const auto& row : reasons)
                reason_dump << row << '\n';
        }
        compare_reasons("space-cold-refusals.tsv", reasons);
        compare("space-cold-cases.tsv", rows);
        compare("space-cold-groups.tsv", groups);
    }

} // TEST_SUITE
