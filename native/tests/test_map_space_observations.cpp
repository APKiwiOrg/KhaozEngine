#include "map_prepared_space_fixture.hpp"
#include "map_trace_environment.hpp"

#include "map_ground_trace.hpp"
#include "worlddata/map/membership_observer.hpp"

#include <doctest/doctest.h>

#include <array>
#include <bit>
#include <charconv>
#include <cmath>
#include <filesystem>
#include <fstream>
#include <limits>
#include <optional>
#include <ostream>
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
        for (int scenario = 0; scenario < seeds + 9; ++scenario) {
            const auto seed = scenario < seeds ? scenario : extra_seeds[static_cast<std::size_t>(scenario - seeds)];
            const std::string_view fault =
                scenario < seeds ? "" : extra_faults[static_cast<std::size_t>(scenario - seeds)];
            std::optional<map::space_query_limits> limits;
            if (scenario >= 67 && scenario <= 70)
                limits.emplace();
            switch (scenario) {
            case 67:
                limits->candidate_patches = 0;
                break;
            case 68:
                limits->inspected_faces = 0;
                break;
            case 69:
                limits->record_reads = 0;
                break;
            case 70:
                limits->inspected_faces = 3;
                break;
            default:
                break;
            }
            map_space_tests::prepared_fixture fixture(seed, fault, limits);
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
        groups.push_back(group.row("observer", seeds + 9));
        compare("space-observation-cases.tsv", rows);
        compare("space-observation-groups.tsv", groups);
    }

} // TEST_SUITE
