#include "map_plant_clearance_case.hpp"
#include "map_plant_ground_case.hpp"
#include "map_plant_scan_case.hpp"
#include "map_trace_environment.hpp"
#include "worlddata/map/plant_clearance.hpp"

#include "common/fp_scope.hpp"
#include "map_ground_trace.hpp"

#include <doctest/doctest.h>

#include <array>
#include <bit>
#include <charconv>
#include <filesystem>
#include <fstream>
#include <optional>
#include <ostream>
#include <span>
#include <sstream>
#include <string>
#include <string_view>
#include <variant>
#include <vector>

namespace {

namespace map = khaoz::worlddata::map;

constexpr int scan_cases = 150;
constexpr int ground_cases = 160;
constexpr int clearance_cases = 120;

/// The acquisition scope of a case, which the managed driver computes from its patches.
void load_scope(std::ifstream& file, map::space_scope& scope) {
    std::string row;
    REQUIRE(std::getline(file, row));
    if (row.ends_with('\r'))
        row.pop_back();
    std::istringstream columns(row);
    std::array<std::string, 8> fields;
    for (auto& field : fields)
        REQUIRE(std::getline(columns, field, '\t'));
    const auto number = [&](std::size_t field, auto value) {
        const auto& text = fields[field];
        REQUIRE(std::from_chars(text.data(), text.data() + text.size(), value).ec == std::errc{});
        return value;
    };
    scope.frame = {number(2, std::int16_t{}), number(3, std::int16_t{})};
    std::array<float, 4> bounds{};
    for (std::size_t i = 0; i < bounds.size(); ++i)
        bounds[i] = std::bit_cast<float>(number(i + 4, std::uint32_t{}));
    scope.minimum = {bounds[0], bounds[1]};
    scope.maximum = {bounds[2], bounds[3]};
}

void text(map_ground_tests::words& into, std::string_view value) {
    into.add(value.size());
    into.text(value);
}

void point(map_ground_tests::words& into, const map::plant_surface_point& answer) {
    into.add(static_cast<int>(answer.status));
    into.add(static_cast<int>(answer.reason));
    text(into, answer.owner.value_or("-"));
    into.add(answer.face ? 1 : 0);
    if (answer.face) {
        text(into, answer.face->patch.surface_id);
        into.add(answer.face->patch.slot_x);
        into.add(answer.face->patch.slot_z);
        into.add(answer.face->slot_cell);
        into.add(answer.face->parent);
        into.add(answer.face->child);
    }
    into.add(answer.height);
    into.add(answer.normal);
    into.add(answer.density);
    into.add(answer.material);
    text(into, answer.space.value_or("-"));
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

/// Every differing row can be found by comparing this file with the one of the managed driver.
std::ofstream details(std::string_view name) {
    std::ofstream file;
    if (const auto dump = map_trace::environment("KE_MAP_PLANTS_DUMP"))
        file.open(std::filesystem::path(*dump) / name, std::ios::binary);
    return file;
}

} // namespace

TEST_SUITE("map_plants") {

    TEST_CASE("candidates of a chunk match the managed scan") {
        const khaoz::fp::FpScope scope;
        std::vector<std::string> rows{"theme\tcase\tstatus\tclipped\toff\ton\tunavailable\tsha256"};
        std::vector<std::string> groups{"group\tcount\titems\tkinds\tsha256"};
        auto dump = details("scan.native.tsv");
        for (std::size_t theme = 0; theme < map_plant_tests::scan_theme_names.size(); ++theme) {
            const auto name = map_plant_tests::scan_theme_names[theme];
            map_ground_tests::group group;
            long long candidates = 0;
            for (int index = 0; index < scan_cases; ++index) {
                const map_plant_tests::scan_case made(static_cast<map_plant_tests::scan_theme>(theme), index);
                map_ground_tests::words words;
                std::array<int, 4> counts{};
                auto begun = map::plant_scan::of(scope, made.view, made.area);
                const auto* refused = std::get_if<map::plant_status>(&begun);
                const auto status = refused ? static_cast<int>(*refused) : 0;
                words.add(status);
                group.tally(10 + status);
                if (auto* scan = std::get_if<map::plant_scan>(&begun)) {
                    map::plant_candidate candidate{};
                    while (scan->next(scope, candidate)) {
                        const auto at = candidate.at;
                        const auto place = static_cast<int>(candidate.place);
                        std::int64_t density = -1;
                        if (candidate.place == map::plant_candidate_place::on_raster) {
                            const auto value = map::plant_raster_density(scope, made.view, at.world_x, at.world_z);
                            if (value)
                                density = std::bit_cast<std::uint32_t>(*value);
                            else
                                ++counts[3];
                        }
                        ++counts[static_cast<std::size_t>(place)];
                        group.tally(place);
                        words.add(at.x);
                        words.add(at.z);
                        words.add(at.world_x);
                        words.add(at.world_z);
                        words.add(place);
                        words.add(density);
                        ++candidates;
                        if (dump.is_open())
                            dump << name << '\t' << index << '\t' << at.x << '\t' << at.z << '\t'
                                 << std::bit_cast<std::uint32_t>(at.world_x) << '\t'
                                 << std::bit_cast<std::uint32_t>(at.world_z) << '\t' << place << '\t' << density
                                 << '\n';
                    }
                }
                const auto digest = words.digest();
                group.add(digest);
                auto row = std::string(name) + "\t" + std::to_string(index) + "\t" + std::to_string(status);
                for (const auto count : counts)
                    row.append("\t").append(std::to_string(count));
                rows.push_back(row.append("\t").append(digest));
            }
            groups.push_back(group.row(name, candidates));
        }
        compare("plant-scan-cases.tsv", rows);
        compare("plant-scan-groups.tsv", groups);
    }

    TEST_CASE("support points of a chunk match the managed support") {
        const khaoz::fp::FpScope scope;
        std::ifstream scopes("fixtures/map/plant-ground-scopes.tsv", std::ios::binary);
        REQUIRE(scopes.is_open());
        std::string header;
        REQUIRE(std::getline(scopes, header));
        std::vector<std::string> rows{"theme\tcase\tstatus\tpoints\tsha256"};
        std::vector<std::string> groups{"group\tcount\titems\tkinds\tsha256"};
        auto dump = details("ground.native.tsv");
        for (std::size_t theme = 0; theme < map_plant_tests::ground_theme_names.size(); ++theme) {
            const auto name = map_plant_tests::ground_theme_names[theme];
            map_ground_tests::group group;
            long long points = 0;
            for (int index = 0; index < ground_cases; ++index) {
                map_plant_tests::ground_case made(static_cast<map_plant_tests::ground_theme>(theme), index);
                load_scope(scopes, made.effective.scope);
                INFO(name, " case ", index);
                const auto prepared = map::plant_ground::prepare(scope, made.view);
                map::plant_worker worker;
                const auto* refused = std::get_if<map::plant_status>(&prepared);
                const auto status = refused ? static_cast<int>(*refused) : 0;
                map_ground_tests::words words;
                words.add(status);
                long long asked = 0;
                if (refused) {
                    group.tally(100 + status);
                } else {
                    auto begun = map::plant_scan::of(scope, made.view);
                    REQUIRE(std::holds_alternative<map::plant_scan>(begun));
                    auto& scan = std::get<map::plant_scan>(begun);
                    map::plant_candidate candidate{};
                    while (scan.next(scope, candidate)) {
                        if (candidate.place != map::plant_candidate_place::on_raster)
                            continue;
                        const auto x = candidate.at.world_x, z = candidate.at.world_z;
                        const auto& ground = std::get<map::plant_ground>(prepared);
                        const auto answer = ground.sample(scope, x, z, worker);
                        group.tally(answer.status == map::plant_status::complete
                                        ? static_cast<int>(answer.reason)
                                        : 100 + static_cast<int>(answer.status));
                        map_ground_tests::words one;
                        one.add(x);
                        one.add(z);
                        point(one, answer);
                        one.add(answer.space && ground.indoor(*answer.space) ? 1 : 0);
                        const auto digest = one.digest();
                        words.text(digest);
                        ++asked;
                        if (dump.is_open())
                            dump << name << '\t' << index << '\t' << std::bit_cast<std::uint32_t>(x) << '\t'
                                 << std::bit_cast<std::uint32_t>(z) << '\t' << static_cast<int>(answer.status) << '\t'
                                 << static_cast<int>(answer.reason) << '\t' << answer.owner.value_or("-") << '\t'
                                 << (answer.face ? int{answer.face->slot_cell} : -1) << '\t'
                                 << std::bit_cast<std::uint32_t>(answer.height) << '\t'
                                 << std::bit_cast<std::uint32_t>(answer.normal.x) << '\t'
                                 << std::bit_cast<std::uint32_t>(answer.density) << '\t' << answer.material << '\n';
                    }
                }
                const auto digest = words.digest();
                group.add(digest);
                points += asked;
                rows.push_back(std::string(name) + "\t" + std::to_string(index) + "\t" + std::to_string(status) + "\t" +
                               std::to_string(asked) + "\t" + digest);
            }
            groups.push_back(group.row(name, points));
        }
        compare("plant-ground-cases.tsv", rows);
        compare("plant-ground-groups.tsv", groups);
    }

    TEST_CASE("clearing of a chunk matches the managed clearing") {
        const khaoz::fp::FpScope scope;
        std::vector<std::string> rows{"theme\tcase\tstatus\tpoints\tsha256"};
        std::vector<std::string> groups{"group\tcount\titems\tkinds\tsha256"};
        std::ifstream scopes("fixtures/map/plant-clearance-scopes.tsv", std::ios::binary);
        REQUIRE(scopes.is_open());
        std::string header;
        REQUIRE(std::getline(scopes, header));
        auto dump = details("clearance.native.tsv");
        for (std::size_t theme = 0; theme < map_plant_tests::clearance_themes.size(); ++theme) {
            const auto name = map_plant_tests::clearance_themes[theme].name;
            map_ground_tests::group group;
            long long points = 0;
            for (int index = 0; index < clearance_cases; ++index) {
                map_plant_tests::clearance_case made(static_cast<int>(theme), index);
                load_scope(scopes, made.ground.effective.scope);
                const auto& view = made.ground.view;
                INFO(name, " case ", index);
                const auto prepared = map::plant_ground::prepare(scope, view);
                auto status = std::holds_alternative<map::plant_status>(prepared)
                                  ? static_cast<int>(std::get<map::plant_status>(prepared))
                                  : 0;
                std::optional<std::variant<map::plant_clearance, map::plant_status>> cleared;
                if (status == 0) {
                    cleared.emplace(map::plant_clearance::prepare(scope, view, std::get<map::plant_ground>(prepared)));
                    if (const auto* refused = std::get_if<map::plant_status>(&*cleared))
                        status = static_cast<int>(*refused);
                }
                map_ground_tests::words words;
                words.add(status);
                long long asked = 0;
                if (status != 0) {
                    group.tally(100 + status);
                } else {
                    const auto& ground = std::get<map::plant_ground>(prepared);
                    const auto& clearing = std::get<map::plant_clearance>(*cleared);
                    map::plant_worker worker;
                    auto begun = map::plant_scan::of(scope, view);
                    REQUIRE(std::holds_alternative<map::plant_scan>(begun));
                    auto& scan = std::get<map::plant_scan>(begun);
                    map::plant_candidate candidate{};
                    while (scan.next(scope, candidate)) {
                        if (candidate.place != map::plant_candidate_place::on_raster)
                            continue;
                        const auto x = candidate.at.world_x, z = candidate.at.world_z;
                        const auto sampled = ground.sample(scope, x, z, worker);
                        const auto answer = clearing.evaluate(scope, sampled, x, z, worker);
                        group.tally(answer.status == map::plant_status::complete
                                        ? static_cast<int>(answer.reason)
                                        : 100 + static_cast<int>(answer.status));
                        map_ground_tests::words one;
                        one.add(x);
                        one.add(z);
                        point(one, answer);
                        const auto digest = one.digest();
                        words.text(digest);
                        ++asked;
                        if (dump.is_open())
                            dump << name << '\t' << index << '\t' << std::bit_cast<std::uint32_t>(x) << '\t'
                                 << std::bit_cast<std::uint32_t>(z) << '\t' << static_cast<int>(answer.status) << '\t'
                                 << static_cast<int>(answer.reason) << '\t'
                                 << std::bit_cast<std::uint32_t>(answer.density) << '\n';
                    }
                }
                const auto digest = words.digest();
                group.add(digest);
                points += asked;
                rows.push_back(std::string(name) + "\t" + std::to_string(index) + "\t" + std::to_string(status) + "\t" +
                               std::to_string(asked) + "\t" + digest);
            }
            groups.push_back(group.row(name, points));
        }
        compare("plant-clearance-cases.tsv", rows);
        compare("plant-clearance-groups.tsv", groups);
    }

    TEST_CASE("a posed floor has no support yet") {
        const khaoz::fp::FpScope scope;
        map_plant_tests::ground_case made(map_plant_tests::ground_theme::plain, 0);
        std::vector<map::effective_surface> posed(made.effective.surfaces.begin(), made.effective.surfaces.end());
        for (auto& surface : posed)
            surface.pose = map::space_pose{0, 0, 0, 0, 1};
        made.effective.surfaces = posed;
        const auto prepared = map::plant_ground::prepare(scope, made.view);
        REQUIRE(std::holds_alternative<map::plant_status>(prepared));
        CHECK(std::get<map::plant_status>(prepared) == map::plant_status::not_built);
    }

} // TEST_SUITE
