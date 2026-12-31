#include "map_plant_clearance_case.hpp"
#include "map_plant_ground_case.hpp"
#include "map_plant_instance_case.hpp"
#include "map_plant_reviewed_case.hpp"
#include "map_plant_scan_case.hpp"
#include "map_prepared_space_fixture.hpp"
#include "map_trace_environment.hpp"
#include "worlddata/map/plant_instances.hpp"
#include "worlddata/map/plant_space.hpp"

#include "common/fp_scope.hpp"
#include "map_ground_trace.hpp"

#include <doctest/doctest.h>

#include <array>
#include <atomic>
#include <barrier>
#include <bit>
#include <charconv>
#include <filesystem>
#include <fstream>
#include <map>
#include <optional>
#include <ostream>
#include <span>
#include <sstream>
#include <string>
#include <string_view>
#include <thread>
#include <tuple>
#include <variant>
#include <vector>

namespace {

namespace map = khaoz::worlddata::map;

constexpr int scan_cases = 150;
constexpr int ground_cases = 160;
constexpr int clearance_cases = 120;

/// The acquisition scope of a case, which the managed driver computes from its patches.
void load_scope(std::ifstream& file, map::space_scope& scope) {
    static constexpr std::array roles{map::surface_role::support_floor, map::surface_role::ceiling,
                                      map::surface_role::paint_override};
    scope.roles = roles;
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

constexpr std::string_view cell_columns =
    "theme\tconstant\troom\tother-lattice\tfootprint\tfaces\theight\tscope\texact-result";

bool cache_cells() { return map_trace::environment("KE_MAP_PLANTS_NO_CELLS").value_or("") != "1"; }

bool cache_clearance() { return map_trace::environment("KE_MAP_PLANTS_EXACT_CLEARANCE").value_or("") != "1"; }

std::string cell_row(std::string_view theme, const map::plant_cell_metrics& metrics) {
    std::string result(theme);
    for (std::size_t i = 1; i < metrics.checks.size(); ++i)
        result += "\t" + std::to_string(metrics.checks[i]);
    return result;
}

void compare_rows(std::istream& file, const std::vector<std::string>& rows) {
    std::string expected;
    for (const auto& row : rows) {
        REQUIRE(std::getline(file, expected));
        if (expected.ends_with('\r'))
            expected.pop_back();
        CHECK(row == expected);
    }
}

void compare(std::string_view name, const std::vector<std::string>& rows) {
    std::ifstream file("fixtures/map/" + std::string(name), std::ios::binary);
    REQUIRE(file.is_open());
    compare_rows(file, rows);
    CHECK(file.peek() == std::char_traits<char>::eof());
}

void matrix(map_ground_tests::words& into, const khaoz::worlddata::tiles::world_matrix& value) {
    for (const auto& row : value.rows)
        for (const auto element : row)
            into.add(element);
}

void decision(map_ground_tests::words& into, const map::foliage::layer& layer, const map::plant_decision& of) {
    into.add(of.x);
    into.add(of.z);
    into.add(static_cast<int>(of.reason));
    into.add(of.distribution.kind);
    into.add(of.point ? 1 : 0);
    if (of.point)
        point(into, *of.point);
    if (of.instance) {
        text(into, layer.models[of.distribution.model_index].asset_id);
        into.add(of.distribution.scale);
        into.add(of.distribution.yaw);
        into.add(of.instance->position);
        matrix(into, of.instance->transform);
        into.add(of.instance->rank);
    }
}

void batch(map_ground_tests::words& into, const map::plant_batch& of) {
    into.add(static_cast<int>(of.status));
    into.add(of.instances.size());
    into.add(of.models.size());
    for (const auto& model : of.models)
        text(into, model);
    into.add(of.supports.size());
    for (const auto& support : of.supports)
        text(into, support);
    for (const auto& plant : of.instances) {
        into.add(plant.x);
        into.add(plant.z);
        text(into, of.supports[static_cast<std::size_t>(plant.support)]);
        into.add(plant.model);
        into.add(plant.position);
        matrix(into, plant.transform);
        into.add(plant.rank);
    }
}

std::variant<map::plant_clearance, map::plant_failure>
prepare_clearing(const khaoz::fp::FpScope& scope, const std::variant<map::plant_ground, map::plant_failure>& prepared) {
    if (const auto* ground = std::get_if<map::plant_ground>(&prepared))
        return map::plant_clearance::prepare(scope, *ground, {.cache_answers = cache_clearance()});
    return std::get<map::plant_failure>(prepared);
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

    TEST_CASE("candidates of a chunk match the managed scan" * doctest::test_suite("map_plant_seeds")) {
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

    TEST_CASE("support points of a chunk match the managed support" * doctest::test_suite("map_plant_seeds")) {
        const khaoz::fp::FpScope scope;
        std::ifstream scopes("fixtures/map/plant-ground-scopes.tsv", std::ios::binary);
        REQUIRE(scopes.is_open());
        std::string header;
        REQUIRE(std::getline(scopes, header));
        std::vector<std::string> rows{"theme\tcase\tstatus\tpoints\tsha256"};
        std::vector<std::string> groups{"group\tcount\titems\tkinds\tsha256"};
        auto dump = details("ground.native.tsv");
        const bool use_cache = cache_cells();
        std::vector<std::string> cell_rows{std::string(cell_columns)};
        // Each step of the freeze follows the posed theme.
        const auto ground_themes = map_plant_tests::ground_theme_names.size() + map_plant_tests::freeze_names.size();
        for (std::size_t theme = 0; theme <= ground_themes; ++theme) {
            const bool posed_paint = theme == ground_themes;
            const auto step = posed_paint || theme <= map_plant_tests::ground_theme_names.size()
                                  ? std::size_t{0}
                                  : theme - map_plant_tests::ground_theme_names.size();
            const auto frozen = static_cast<map_plant_tests::plant_freeze>(step);
            const bool freeze = step != 0;
            const bool posed = posed_paint || theme == map_plant_tests::ground_theme_names.size();
            const auto name = posed_paint ? std::string_view{"posed-with-paint"}
                              : freeze    ? map_plant_tests::freeze_names[step]
                              : posed     ? std::string_view{"posed-legacy"}
                                          : map_plant_tests::ground_theme_names[theme];
            map_ground_tests::group group;
            map::plant_cell_metrics metrics;
            long long points = 0;
            for (int index = freeze ? 1 : 0; index < (freeze ? 2 : posed ? 32 : ground_cases); ++index) {
                const auto theme_kind = frozen == map_plant_tests::plant_freeze::shared
                                            ? map_plant_tests::ground_theme::spaces
                                        : freeze      ? map_plant_tests::ground_theme::plain
                                        : posed_paint ? map_plant_tests::ground_theme::paint
                                        : posed       ? map_plant_tests::ground_theme::legacy
                                                      : static_cast<map_plant_tests::ground_theme>(theme);
                map_plant_tests::ground_case made(theme_kind, index, posed, frozen);
                load_scope(scopes, made.effective.scope);
                INFO(name, " case ", index);
                const auto prepared = map::plant_ground::prepare(scope, made.view, use_cache);
                map::plant_worker worker;
                worker.cell_metrics = &metrics;
                const auto* refused = std::get_if<map::plant_failure>(&prepared);
                const auto status = refused ? static_cast<int>(refused->status) : 0;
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
                        one.add(answer.space && std::get<bool>(ground.indoor(*answer.space)) ? 1 : 0);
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
            cell_rows.push_back(cell_row(name, metrics));
            groups.push_back(group.row(name, points));
        }
        compare("plant-ground-cases.tsv", rows);
        compare("plant-ground-groups.tsv", groups);
        if (use_cache)
            compare("plant-cell-ground.tsv", cell_rows);
    }

    TEST_CASE("clearing of a chunk matches the managed clearing" * doctest::test_suite("map_plant_seeds")) {
        const khaoz::fp::FpScope scope;
        std::vector<std::string> rows{"theme\tcase\tstatus\tpoints\tsha256"};
        std::vector<std::string> groups{"group\tcount\titems\tkinds\tsha256"};
        std::ifstream scopes("fixtures/map/plant-clearance-scopes.tsv", std::ios::binary);
        REQUIRE(scopes.is_open());
        std::string header;
        REQUIRE(std::getline(scopes, header));
        auto dump = details("clearance.native.tsv");
        const bool use_cache = cache_cells();
        std::vector<std::string> cell_rows{std::string(cell_columns)};
        for (std::size_t theme = 0; theme < map_plant_tests::clearance_themes.size(); ++theme) {
            const auto name = map_plant_tests::clearance_themes[theme].name;
            map_ground_tests::group group;
            map::plant_cell_metrics metrics;
            long long points = 0;
            for (int index = 0; index < (map_plant_tests::clearance_themes[theme].posed ? 32 : clearance_cases);
                 ++index) {
                map_plant_tests::clearance_case made(static_cast<int>(theme), index);
                load_scope(scopes, made.ground.effective.scope);
                const auto& view = made.ground.view;
                INFO(name, " case ", index);
                const auto prepared = map::plant_ground::prepare(scope, view, use_cache);
                const auto cleared = prepare_clearing(scope, prepared);
                const auto* refusal = std::get_if<map::plant_failure>(&cleared);
                const auto status = refusal ? static_cast<int>(refusal->status) : 0;
                map_ground_tests::words words;
                words.add(status);
                long long asked = 0;
                if (status != 0) {
                    group.tally(100 + status);
                } else {
                    const auto& ground = std::get<map::plant_ground>(prepared);
                    const auto& clearing = std::get<map::plant_clearance>(cleared);
                    map::plant_worker worker;
                    worker.cell_metrics = &metrics;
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
            cell_rows.push_back(cell_row(name, metrics));
            groups.push_back(group.row(name, points));
        }
        compare("plant-clearance-cases.tsv", rows);
        compare("plant-clearance-groups.tsv", groups);
        if (use_cache && cache_clearance())
            compare("plant-cell-clearance.tsv", cell_rows);
    }

    TEST_CASE("plants of a chunk match the managed instances" * doctest::test_suite("map_plant_seeds")) {
        const khaoz::fp::FpScope scope;
        std::vector<std::string> rows{"theme\tcase\tstatus\ttied\tdecisions\tinstances\tsha256"};
        std::vector<std::string> groups{"group\tcount\titems\tkinds\tsha256"};
        std::ifstream scopes("fixtures/map/plant-clearance-scopes.tsv", std::ios::binary);
        REQUIRE(scopes.is_open());
        std::string header;
        REQUIRE(std::getline(scopes, header));
        auto dump = details("instances.native.tsv");
        const bool use_cache = cache_cells();
        std::vector<std::string> cell_rows{std::string(cell_columns)};
        map::space_scope plain{}, posed{};
        for (std::size_t theme = 0; theme < map_plant_tests::clearance_themes.size(); ++theme) {
            const auto name = map_plant_tests::clearance_themes[theme].name;
            map_ground_tests::group group;
            map::plant_cell_metrics metrics;
            const map::plant_instance_options options{
                .cache_cells = use_cache, .cell_metrics = &metrics, .cache_clearance = cache_clearance()};
            long long decisions = 0;
            for (int index = 0; index < (map_plant_tests::clearance_themes[theme].posed ? 32 : clearance_cases);
                 ++index) {
                map_plant_tests::instance_case made(static_cast<int>(theme), index);
                load_scope(scopes, made.cleared.ground.effective.scope);
                if (index == 6 && (name == "plain" || name == "posed-plain"))
                    (name == "plain" ? plain : posed) = made.cleared.ground.effective.scope;
                const auto& view = made.cleared.ground.view;
                INFO(name, " case ", index);
                std::optional<std::pair<std::int32_t, std::int32_t>> accepted;
                if (made.tied) {
                    static_cast<void>(map::plant_instances(
                        scope, view,
                        [&](const map::plant_decision& of) {
                            if (!accepted && of.instance)
                                accepted.emplace(of.x, of.z);
                        },
                        options));
                    if (accepted)
                        made.tie(accepted->first, accepted->second);
                }
                map_ground_tests::words words;
                long long asked = 0;
                const auto plants = map::plant_instances(
                    scope, view,
                    [&](const map::plant_decision& of) {
                        map_ground_tests::words one;
                        decision(one, *view.layer, of);
                        const auto digest = one.digest();
                        words.text(digest);
                        group.tally(static_cast<int>(of.reason));
                        ++asked;
                        if (dump.is_open())
                            dump << name << '\t' << index << '\t' << of.x << '\t' << of.z << '\t'
                                 << static_cast<int>(of.reason) << '\t' << static_cast<unsigned>(of.distribution.kind)
                                 << '\n';
                    },
                    options);
                batch(words, plants);
                if (plants.status != map::plant_status::complete)
                    group.tally(100 + static_cast<int>(plants.status));
                const auto digest = words.digest();
                group.add(digest);
                decisions += asked;
                rows.push_back(std::string(name) + "\t" + std::to_string(index) + "\t" +
                               std::to_string(static_cast<int>(plants.status)) + "\t" + (accepted ? "1" : "0") + "\t" +
                               std::to_string(asked) + "\t" + std::to_string(plants.instances.size()) + "\t" + digest);
            }
            cell_rows.push_back(cell_row(name, metrics));
            groups.push_back(group.row(name, decisions));
        }
        std::ifstream instances("fixtures/map/plant-instance-cases.tsv", std::ios::binary);
        REQUIRE(instances.is_open());
        compare_rows(instances, rows);
        map_plant_tests::check_instance_boundaries(instances, scope, plain, posed);
        compare("plant-instance-groups.tsv", groups);
        if (use_cache && cache_clearance())
            compare("plant-cell-instance.tsv", cell_rows);
    }

    TEST_CASE("plant preparation refuses a chunk view with inconsistent counts") {
        const khaoz::fp::FpScope scope;
        map_plant_tests::reviewed_case made("plain");
        auto& view = made.view;
        SUBCASE("the density table misses an advertised chunk") {
            view.densities = view.densities.first(view.densities.size() - 1);
            const auto refused = map::plant_ground::prepare(scope, view);
            REQUIRE(std::holds_alternative<map::plant_failure>(refused));
            CHECK(std::get<map::plant_failure>(refused).status == map::plant_status::invalid);
        }
        SUBCASE("the placement query reports fewer hits than placements") {
            view.blocker_candidates = 0;
            auto prepared = map::plant_ground::prepare(scope, view);
            REQUIRE(std::holds_alternative<map::plant_ground>(prepared));
            const auto refused = map::plant_clearance::prepare(scope, std::get<map::plant_ground>(prepared));
            REQUIRE(std::holds_alternative<map::plant_failure>(refused));
            CHECK(std::get<map::plant_failure>(refused).status == map::plant_status::invalid);
        }
        SUBCASE("a mask has no entry in the captured owner table") {
            auto layer = *view.layer;
            layer.masks.emplace_back();
            view.layer = &layer;
            auto prepared = map::plant_ground::prepare(scope, view);
            REQUIRE(std::holds_alternative<map::plant_ground>(prepared));
            const auto refused = map::plant_clearance::prepare(scope, std::get<map::plant_ground>(prepared));
            REQUIRE(std::holds_alternative<map::plant_failure>(refused));
            CHECK(std::get<map::plant_failure>(refused).status == map::plant_status::invalid);
        }
    }

    TEST_CASE("a mask whose owner is outside the captured window is skipped") {
        const khaoz::fp::FpScope scope;
        map_plant_tests::reviewed_case made("plain");
        auto layer = *made.view.layer;
        layer.origin_x = layer.origin_z = 0.0F;
        layer.rules.clear();
        layer.masks.push_back({"remote",
                               {},
                               {map::foliage::support_kind::surface, "floor"},
                               map::foliage::clearance_kind::solid,
                               {-1.0F, -1.0F, 1.0F, 1.0F}});
        const std::array<std::optional<map::plant_owner>, 1> owners{};
        made.view.layer = &layer;
        made.view.mask_owners = owners;
        made.effective.scope.minimum = {-4.0F, -4.0F};
        auto prepared = map::plant_ground::prepare(scope, made.view);
        REQUIRE(std::holds_alternative<map::plant_ground>(prepared));
        auto& ground = std::get<map::plant_ground>(prepared);
        auto cleared = map::plant_clearance::prepare(scope, ground);
        REQUIRE(std::holds_alternative<map::plant_clearance>(cleared));
        map::plant_worker worker;
        const auto point = ground.sample(scope, 0.25F, 0.25F, worker);
        CHECK(std::get<map::plant_clearance>(cleared).evaluate(scope, point, 0.25F, 0.25F, worker).reason ==
              map::plant_reason::accepted);
    }

    TEST_CASE("reviewed scenes clear as the managed chunk") {
        const khaoz::fp::FpScope scope;
        std::vector<std::string> rows{"scene\tstatus\ttally\tsha256"};
        for (const auto name : map_plant_tests::reviewed_scenes) {
            const map_plant_tests::reviewed_case made(name);
            if (name.starts_with("band-")) {
                const auto batch = map::plant_instances(scope, made.view, {}, {.cache_clearance = cache_clearance()});
                map_ground_tests::words words;
                words.add(static_cast<int>(batch.instances.size()));
                rows.push_back(std::string(name) + "\t" + std::to_string(static_cast<int>(batch.status)) + "\t-\t" +
                               words.digest());
                continue;
            }
            const auto prepared = map::plant_ground::prepare(scope, made.view);
            const auto cleared = prepare_clearing(scope, prepared);
            const auto* refusal = std::get_if<map::plant_failure>(&cleared);
            const auto status = refusal ? static_cast<int>(refusal->status) : 0;
            map_ground_tests::words words;
            words.add(status);
            std::map<std::tuple<int, int, int>, int> tally;
            if (status == 0) {
                const auto& ground = std::get<map::plant_ground>(prepared);
                const auto& clearing = std::get<map::plant_clearance>(cleared);
                map::plant_worker worker;
                for (const auto& [x, z] : made.points) {
                    const auto answer = clearing.evaluate(scope, ground.sample(scope, x, z, worker), x, z, worker);
                    map_ground_tests::words one;
                    point(one, answer);
                    const auto digest = one.digest();
                    words.text(digest);
                    ++tally[{static_cast<int>(answer.status), static_cast<int>(answer.reason), answer.material}];
                }
            }
            std::string counts;
            for (const auto& [key, count] : tally) {
                const auto [of, reason, material] = key;
                counts += (counts.empty() ? "" : " ") + std::to_string(of) + "/" + std::to_string(reason) + "/" +
                          std::to_string(material) + "=" + std::to_string(count);
            }
            rows.push_back(std::string(name) + "\t" + std::to_string(status) + "\t" + (counts.empty() ? "-" : counts) +
                           "\t" + words.digest());
        }
        compare("plant-reviewed-cases.tsv", rows);
    }

    TEST_CASE("mask target selections grow with cells and masks") {
        const khaoz::fp::FpScope scope;
        map_plant_tests::reviewed_case made("plain");
        auto layer = *made.view.layer;
        layer.rules.clear();
        const std::array<std::string_view, 8> ids{"m-a", "m-b", "m-c", "m-d", "m-e", "m-f", "m-g", "m-h"};
        std::array<std::optional<map::plant_owner>, ids.size()> owners;
        owners.fill(made.view.blockers.front().owner);
        for (const auto id : ids)
            layer.masks.push_back({id,
                                   {},
                                   {map::foliage::support_kind::surface, "z-floor"},
                                   map::foliage::clearance_kind::solid,
                                   {-2.0F, -2.0F, 0.0F, -1.0F}});
        made.view.layer = &layer;
        made.view.mask_owners = owners;
        made.view.masks_inspected = static_cast<std::int64_t>(ids.size());

        auto prepared = map::plant_ground::prepare(scope, made.view);
        REQUIRE(std::holds_alternative<map::plant_ground>(prepared));
        const auto& ground = std::get<map::plant_ground>(prepared);
        const std::array<map::float_xz, 8> points{{{4.25F, 4.25F},
                                                   {5.25F, 4.25F},
                                                   {4.75F, 4.25F},
                                                   {5.75F, 4.25F},
                                                   {4.25F, 4.75F},
                                                   {5.25F, 4.75F},
                                                   {4.75F, 4.75F},
                                                   {5.75F, 4.75F}}};
        const auto evaluate = [&](bool cached, std::size_t questions) {
            std::atomic_size_t selections{0};
            const auto cleared = map::plant_clearance::prepare(
                scope, ground, {.cache_answers = cached, .target_questions = &selections});
            REQUIRE(std::holds_alternative<map::plant_clearance>(cleared));
            const auto& clearance = std::get<map::plant_clearance>(cleared);
            map::plant_worker worker;
            map_ground_tests::words answers;
            for (const auto [x, z] : points) {
                const auto sample = ground.sample(scope, x, z, worker);
                const auto answer = clearance.evaluate(scope, sample, x, z, worker);
                CHECK(answer.status == map::plant_status::complete);
                CHECK(answer.reason == map::plant_reason::accepted);
                point(answers, answer);
            }
            CHECK(selections.load() == questions);
            return answers.digest();
        };
        const auto exact = evaluate(false, points.size() * ids.size());
        const auto cached = evaluate(true, 2 * ids.size());
        CHECK(cached == exact);
    }

    TEST_CASE("a cell clearance answer uses the occupied space of the sample") {
        const khaoz::fp::FpScope scope;
        map_plant_tests::reviewed_case made("cell-room");
        auto layer = *made.view.layer;
        layer.rules.clear();
        layer.masks.push_back({"mask",
                               {},
                               {map::foliage::support_kind::surface, "z-floor"},
                               map::foliage::clearance_kind::solid,
                               {-2.0F, -2.0F, -1.0F, -1.0F}});
        const std::array<std::optional<map::plant_owner>, 1> owners{made.view.blockers.front().owner};
        made.view.layer = &layer;
        made.view.mask_owners = owners;
        made.view.masks_inspected = 1;
        const auto prepared = map::plant_ground::prepare(scope, made.view);
        REQUIRE(std::holds_alternative<map::plant_ground>(prepared));
        const auto& ground = std::get<map::plant_ground>(prepared);
        const auto cleared = map::plant_clearance::prepare(scope, ground);
        REQUIRE(std::holds_alternative<map::plant_clearance>(cleared));
        const auto& clearance = std::get<map::plant_clearance>(cleared);

        map::plant_worker worker;
        const auto inside = ground.sample(scope, 4.25F, 4.25F, worker);
        const auto outside = ground.sample(scope, 4.75F, 4.75F, worker);
        REQUIRE(inside.reason == map::plant_reason::accepted);
        REQUIRE(outside.reason == map::plant_reason::accepted);
        REQUIRE(inside.owner == outside.owner);
        REQUIRE(inside.space != outside.space);
        CHECK(clearance.evaluate(scope, inside, 4.25F, 4.25F, worker).reason == map::plant_reason::indoor);
        CHECK(clearance.evaluate(scope, outside, 4.75F, 4.75F, worker).reason == map::plant_reason::accepted);
    }

    TEST_CASE("two floors in one space keep separate cell clearance answers") {
        const khaoz::fp::FpScope scope;
        const map_plant_tests::reviewed_case fixture("two-floors");
        const auto prepared = map::plant_ground::prepare(scope, fixture.view);
        REQUIRE(std::holds_alternative<map::plant_ground>(prepared));
        const auto& ground = std::get<map::plant_ground>(prepared);
        constexpr float first_x = 4.25F, second_x = 5.25F, z = 4.25F;
        map::plant_worker worker;
        const auto first = ground.sample(scope, first_x, z, worker);
        const auto second = ground.sample(scope, second_x, z, worker);
        REQUIRE(first.reason == map::plant_reason::accepted);
        REQUIRE(second.reason == map::plant_reason::accepted);
        REQUIRE(first.owner == "floor");
        REQUIRE(second.owner == "z-floor");
        REQUIRE(first.space == "outside");
        REQUIRE(second.space == first.space);

        const auto evaluate = [&](bool shared) {
            const auto cleared = map::plant_clearance::prepare(scope, ground, {.cache_answers = shared});
            REQUIRE(std::holds_alternative<map::plant_clearance>(cleared));
            const auto& clearance = std::get<map::plant_clearance>(cleared);
            const auto masked = clearance.evaluate(scope, first, first_x, z, worker);
            const auto open = clearance.evaluate(scope, second, second_x, z, worker);
            CHECK(masked.status == map::plant_status::complete);
            CHECK(masked.reason == map::plant_reason::solid);
            CHECK(open.status == map::plant_status::complete);
            CHECK(open.reason == map::plant_reason::accepted);
            map_ground_tests::words answers;
            point(answers, masked);
            point(answers, open);
            return answers.digest();
        };
        const auto exact = evaluate(false);
        CHECK(evaluate(true) == exact);
    }

    TEST_CASE("distant rule doors do not reach candidate evaluation") {
        const khaoz::fp::FpScope scope;
        map_plant_tests::reviewed_case fixture("plain");
        auto layer = *fixture.view.layer;
        layer.door_clearance = 0.75F;
        layer.rules = {{"door", "house", {}, map::foliage::clearance_kind::door, {-128, -128, 128, 128}}};
        constexpr std::size_t doors = 64, candidates = 8;
        std::array<map::plant_blocker, doors> blockers;
        blockers.fill(fixture.view.blockers.front());
        for (std::size_t i = 0; i < blockers.size(); ++i)
            blockers[i].owner.pose.x = 68.0 + static_cast<double>(i) / 8.0;
        fixture.view.layer = &layer;
        fixture.view.blockers = blockers;
        fixture.view.blocker_candidates = static_cast<std::int64_t>(blockers.size());
        const auto prepared = map::plant_ground::prepare(scope, fixture.view);
        REQUIRE(std::holds_alternative<map::plant_ground>(prepared));
        const auto& ground = std::get<map::plant_ground>(prepared);
        map::plant_worker worker;
        const auto origin = ground.sample(scope, 4.25F, 4.25F, worker);
        REQUIRE(origin.reason == map::plant_reason::accepted);

        const auto evaluate = [&](bool indexed, std::size_t expected) {
            std::atomic_size_t inspected{0};
            const auto prepared_doors =
                map::plant_clearance::prepare(scope, ground, {.cache_answers = indexed, .door_candidates = &inspected});
            REQUIRE(std::holds_alternative<map::plant_clearance>(prepared_doors));
            const auto& clearance = std::get<map::plant_clearance>(prepared_doors);
            map_ground_tests::words answers;
            for (std::size_t i = 0; i < candidates; ++i) {
                const auto answer =
                    clearance.evaluate(scope, origin, 4.25F + static_cast<float>(i) / 32, 4.25F, worker);
                CHECK(answer.reason == map::plant_reason::accepted);
                point(answers, answer);
            }
            CHECK(inspected.load() == expected);
            return answers.digest();
        };
        const auto exact = evaluate(false, doors * candidates);
        CHECK(exact == evaluate(true, 0));
    }

    TEST_CASE("repeated door bindings share only the answer at the current point") {
        const khaoz::fp::FpScope scope;
        map_plant_tests::reviewed_case fixture("plain");
        auto layer = *fixture.view.layer;
        layer.door_clearance = 0.75F;
        layer.rules.clear();
        constexpr std::array<std::string_view, 8> ids{"a", "b", "c", "d", "e", "f", "g", "h"};
        std::array<std::optional<map::plant_owner>, ids.size()> owners;
        for (std::size_t i = 0; i < ids.size(); ++i) {
            auto owner = fixture.view.blockers.front().owner;
            owner.pose.x = 8.25 + static_cast<double>(i);
            owner.pose.z = 4.25;
            owners[i] = owner;
            layer.masks.push_back({ids[i],
                                   {},
                                   {map::foliage::support_kind::surface, owner.seat},
                                   map::foliage::clearance_kind::door,
                                   {-32, -32, 32, 32}});
        }
        fixture.view.layer = &layer;
        fixture.view.mask_owners = owners;
        fixture.view.masks_inspected = static_cast<std::int64_t>(ids.size());
        const auto prepared = map::plant_ground::prepare(scope, fixture.view);
        REQUIRE(std::holds_alternative<map::plant_ground>(prepared));
        const auto& ground = std::get<map::plant_ground>(prepared);
        map::plant_worker worker;
        const auto sample = ground.sample(scope, 4.25F, 4.25F, worker);
        REQUIRE(sample.reason == map::plant_reason::accepted);

        const auto evaluate = [&](bool keep, std::size_t expected) {
            std::atomic_size_t questions{0};
            const auto doors =
                map::plant_clearance::prepare(scope, ground, {.cache_answers = keep, .target_questions = &questions});
            REQUIRE(std::holds_alternative<map::plant_clearance>(doors));
            const auto& clearance = std::get<map::plant_clearance>(doors);
            map_ground_tests::words answers;
            for (float x : {4.25F, 4.375F}) {
                const auto answer = clearance.evaluate(scope, sample, x, 4.25F, worker);
                CHECK(answer.status == map::plant_status::complete);
                CHECK(answer.reason == map::plant_reason::accepted);
                point(answers, answer);
            }
            CHECK(questions.load() == expected);
            return answers.digest();
        };
        const auto cold = evaluate(false, 2 * ids.size());
        CHECK(evaluate(true, 2) == cold);
    }

    TEST_CASE("door targets with different upward reaches resolve separately") {
        const khaoz::fp::FpScope scope;
        map_plant_tests::reviewed_case fixture("two-floors");
        auto layer = *fixture.view.layer;
        layer.rules.clear();
        layer.door_clearance = 0.75F;
        const map::foliage::rect footprint{-1, -1, 1, 1};
        layer.masks = {{"below",
                        {},
                        {map::foliage::support_kind::space, "outside", 0, 0, 0},
                        map::foliage::clearance_kind::door,
                        footprint},
                       {"reaches",
                        {},
                        {map::foliage::support_kind::space, "outside", 0, 0, 2},
                        map::foliage::clearance_kind::door,
                        footprint}};
        const map::plant_owner owner{{4.25, 0, 4.25, 0, 1}, "floor"};
        const std::array<std::optional<map::plant_owner>, 2> owners{owner, owner};
        fixture.view.layer = &layer;
        fixture.view.mask_owners = owners;
        fixture.view.masks_inspected = 2;
        const auto prepared = map::plant_ground::prepare(scope, fixture.view);
        REQUIRE(std::holds_alternative<map::plant_ground>(prepared));
        const auto& ground = std::get<map::plant_ground>(prepared);
        map::plant_worker worker;
        const auto sample = ground.sample(scope, 4.25F, 4.25F, worker);
        REQUIRE(sample.reason == map::plant_reason::accepted);
        for (const bool keep : {false, true}) {
            CAPTURE(keep);
            const auto doors = map::plant_clearance::prepare(scope, ground, {.cache_answers = keep});
            REQUIRE(std::holds_alternative<map::plant_clearance>(doors));
            const auto answer = std::get<map::plant_clearance>(doors).evaluate(scope, sample, 4.25F, 4.25F, worker);
            CHECK(answer.status == map::plant_status::complete);
            CHECK(answer.reason == map::plant_reason::door);
        }
    }

    TEST_CASE("a door target can refuse outside its radius before a nearer rule door") {
        const khaoz::fp::FpScope scope;
        map_plant_tests::reviewed_case fixture("plain");
        auto layer = *fixture.view.layer;
        layer.door_clearance = 0.75F;
        layer.rules = {{"door", "house", {}, map::foliage::clearance_kind::door, {-128, -128, 128, 128}}};
        layer.masks = {{"target",
                        {},
                        {map::foliage::support_kind::space, "absent", 1, 1, 1},
                        map::foliage::clearance_kind::door,
                        {-32, -32, 32, 32}}};
        const auto original = fixture.view.blockers.front().owner;
        auto wide = fixture.view.blockers.front();
        wide.owner.pose.x = wide.owner.pose.z = 4.25;
        auto target = original;
        target.pose.x = 8.25;
        target.pose.z = 4.25;
        const std::array<std::optional<map::plant_owner>, 1> owners{target};
        fixture.view.layer = &layer;
        fixture.view.blockers = {&wide, 1};
        fixture.view.masks_inspected = 1;
        fixture.view.mask_owners = owners;
        const auto prepared = map::plant_ground::prepare(scope, fixture.view);
        REQUIRE(std::holds_alternative<map::plant_ground>(prepared));
        const auto& ground = std::get<map::plant_ground>(prepared);
        map::plant_worker worker;
        const auto origin = ground.sample(scope, 4.25F, 4.25F, worker);
        REQUIRE(origin.reason == map::plant_reason::accepted);
        for (const bool indexed : {false, true}) {
            CAPTURE(indexed);
            const auto prepared_doors = map::plant_clearance::prepare(scope, ground, {.cache_answers = indexed});
            REQUIRE(std::holds_alternative<map::plant_clearance>(prepared_doors));
            const auto answer =
                std::get<map::plant_clearance>(prepared_doors).evaluate(scope, origin, 4.25F, 4.25F, worker);
            CHECK(answer.status == map::plant_status::unavailable);
            CHECK(answer.reason == map::plant_reason::refused);
        }
    }

    TEST_CASE("sparse floor discovery reads the presence words in the window") {
        const khaoz::fp::FpScope scope;
        map_plant_tests::reviewed_case fixture("two-floors");
        std::size_t visited = 0;
        fixture.view.grid_discovery_steps = &visited;
        const auto evaluate = [&](bool sparse) {
            visited = 0;
            const auto prepared = map::plant_ground::prepare(scope, fixture.view, sparse);
            REQUIRE(std::holds_alternative<map::plant_ground>(prepared));
            const auto& ground = std::get<map::plant_ground>(prepared);
            map::plant_worker worker;
            const auto first = ground.sample(scope, 4.25F, 4.25F, worker);
            const auto second = ground.sample(scope, 5.25F, 4.25F, worker);
            REQUIRE(first.reason == map::plant_reason::accepted);
            REQUIRE(second.reason == map::plant_reason::accepted);
            map_ground_tests::words answers;
            point(answers, first);
            point(answers, second);
            return answers.digest();
        };
        const auto exact = evaluate(false);
        CHECK(visited == 128);
        CHECK(evaluate(true) == exact);
        CHECK(visited == 16);
    }

    TEST_CASE("a sparse floor over the area limit refuses before discovery") {
        const khaoz::fp::FpScope scope;
        map_plant_tests::reviewed_case fixture("two-floors");
        auto layer = *fixture.view.layer;
        layer.cell_size = 1.0F;
        fixture.view.layer = &layer;
        fixture.view.limits.faces = 1;
        std::size_t visited = 0;
        fixture.view.grid_discovery_steps = &visited;
        for (const bool sparse : {false, true}) {
            const auto prepared = map::plant_ground::prepare(scope, fixture.view, sparse);
            REQUIRE(std::holds_alternative<map::plant_failure>(prepared));
            CHECK(std::get<map::plant_failure>(prepared).status == map::plant_status::capacity_exceeded);
            CHECK(visited == 0);
        }
    }

    TEST_CASE("sparse discovery retains an explicit failed patch before floor compilation") {
        const khaoz::fp::FpScope scope;
        for (const bool over_faces : {false, true}) {
            map_plant_tests::reviewed_case fixture(over_faces ? "floor-face-limit" : "plain");
            auto layer = *fixture.view.layer;
            layer.cell_size = 2.0F;
            fixture.view.layer = &layer;
            fixture.effective.scope.minimum = {-64, -64};
            fixture.effective.scope.maximum = {192, 192};
            fixture.view.limits.faces = 2048;
            const auto reads = fixture.effective.reads;
            const std::array<map::space_patch_read, 2> captured{
                reads.front(), map::space_patch_read{{"floor", 1, 0}, map::surface_patch_status::missing, nullptr, {}}};
            for (const bool sparse : {false, true}) {
                CAPTURE(over_faces);
                CAPTURE(sparse);
                fixture.effective.reads = reads;
                const auto control = map::plant_ground::prepare(scope, fixture.view, sparse);
                if (over_faces) {
                    REQUIRE(std::holds_alternative<map::plant_failure>(control));
                    CHECK(std::get<map::plant_failure>(control).status == map::plant_status::capacity_exceeded);
                } else {
                    REQUIRE(std::holds_alternative<map::plant_ground>(control));
                }
                fixture.effective.reads = captured;
                const auto prepared = map::plant_ground::prepare(scope, fixture.view, sparse);
                REQUIRE(std::holds_alternative<map::plant_failure>(prepared));
                CHECK(std::get<map::plant_failure>(prepared).status == map::plant_status::unavailable);
            }
        }
    }

    TEST_CASE("rule masks without targets share their centre answer within a cell") {
        const khaoz::fp::FpScope scope;
        map_plant_tests::reviewed_case fixture("plain");
        constexpr std::size_t masks = 64, candidates = 8;
        std::array<map::plant_blocker, masks> blockers;
        blockers.fill(fixture.view.blockers.front());
        fixture.view.blockers = blockers;
        fixture.view.blocker_candidates = static_cast<std::int64_t>(masks);
        const auto prepared = map::plant_ground::prepare(scope, fixture.view);
        REQUIRE(std::holds_alternative<map::plant_ground>(prepared));
        const auto& ground = std::get<map::plant_ground>(prepared);
        map::plant_worker worker;
        const auto sample = ground.sample(scope, 4.25F, 4.25F, worker);
        REQUIRE(sample.reason == map::plant_reason::accepted);

        const auto evaluate = [&](bool share, std::size_t expected) {
            std::atomic_size_t visited{0};
            const auto prepared_masks =
                map::plant_clearance::prepare(scope, ground, {.cache_answers = share, .mask_candidates = &visited});
            REQUIRE(std::holds_alternative<map::plant_clearance>(prepared_masks));
            const auto& clearance = std::get<map::plant_clearance>(prepared_masks);
            map_ground_tests::words answers;
            for (std::size_t i = 0; i < candidates; ++i) {
                const auto answer =
                    clearance.evaluate(scope, sample, 4.25F + static_cast<float>(i) / 32, 4.25F, worker);
                REQUIRE(answer.reason == map::plant_reason::accepted);
                point(answers, answer);
            }
            CHECK(visited.load() == expected);
            return answers.digest();
        };
        const auto exact = evaluate(false, masks * candidates);
        CHECK(evaluate(true, masks) == exact);
    }

    TEST_CASE("unrelated material and paint rows leave bounded search work") {
        const khaoz::fp::FpScope scope;
        map_plant_tests::reviewed_case fixture("plain");
        constexpr float x = 4.25F, z = 4.375F;
        map::plant_worker worker;
        const auto base = map::plant_ground::prepare(scope, fixture.view);
        REQUIRE(std::holds_alternative<map::plant_ground>(base));
        const auto sample = std::get<map::plant_ground>(base).sample(scope, x, z, worker);
        if (!sample.face) {
            FAIL("The growth fixture has no selected face");
            return;
        }
        const auto face = *sample.face;
        const auto exact = [](std::int64_t value) {
            map::exact_value result;
            REQUIRE(map::exact_value::make(value, 1, result) == map::exact_status::ok);
            return result;
        };
        const auto low = exact(4), high = exact(5);
        const std::array<map::exact_xz, 4> polygon{{{low, low}, {high, low}, {high, high}, {low, high}}};
        auto layer = *fixture.view.layer;
        constexpr std::uint16_t many = 2048;
        // Far from both ends of the published and of the sorted list, and the only one that refuses.
        constexpr std::uint16_t chosen = 1025;
        layer.materials.clear();
        for (std::uint16_t id = many; id > 0; --id)
            layer.materials.push_back(
                {id, "g", id == chosen ? map::foliage::material_kind::water : map::foliage::material_kind::ordinary});
        for (std::uint16_t id = 1; id <= many; ++id)
            layer.allowed_materials.push_back(id);

        std::vector<map::plant_paint_region> regions;
        for (std::uint16_t cell = 0; cell < many; ++cell)
            if (cell != face.slot_cell)
                regions.push_back(
                    {"floor", face.patch, cell, face.parent, face.child, 0, {1, 0, false, false}, polygon});
        regions.push_back(
            {"floor", face.patch, face.slot_cell, face.parent, face.child, 0, {chosen, 0, false, false}, polygon});
        regions.push_back(
            {"floor", face.patch, face.slot_cell, face.parent, face.child, 0, {1, 0, false, false}, polygon});
        fixture.view.layer = &layer;
        fixture.view.paint_regions = regions;
        const auto prepared = map::plant_ground::prepare(scope, fixture.view);
        REQUIRE(std::holds_alternative<map::plant_ground>(prepared));
        map::plant_material_work work;
        worker.material_work = &work;
        const auto point = std::get<map::plant_ground>(prepared).sample(scope, x, z, worker);
        CHECK(point.reason == map::plant_reason::water_material);
        CHECK(point.material == chosen);
        CHECK(work.allowed > 0);
        CHECK(work.allowed <= 16);
        CHECK(work.kinds > 0);
        CHECK(work.kinds <= 16);
        CHECK(work.regions > 0);
        CHECK(work.regions <= 32);
    }

    TEST_CASE("two workers publish one cell proof and project their own points") {
        const khaoz::fp::FpScope scope;
        const map_plant_tests::reviewed_case fixture("plain");
        const auto prepared = map::plant_ground::prepare(scope, fixture.view);
        const auto exact = map::plant_ground::prepare(scope, fixture.view, false);
        REQUIRE(std::holds_alternative<map::plant_ground>(prepared));
        REQUIRE(std::holds_alternative<map::plant_ground>(exact));
        const auto& ground = std::get<map::plant_ground>(prepared);
        const auto& reference = std::get<map::plant_ground>(exact);
        const std::array xs{4.25F, 4.75F};
        constexpr float z = 4.625F;
        std::array<map::plant_surface_point, 2> actual;
        std::array<map::plant_cell_metrics, 2> counters;
        std::barrier ready(2);
        const auto work = [&](std::size_t index) {
            const khaoz::fp::FpScope worker_scope;
            map::plant_worker worker;
            worker.cell_metrics = &counters[index];
            ready.arrive_and_wait();
            actual[index] = ground.sample(worker_scope, xs[index], z, worker);
        };
        std::jthread first(work, 0);
        work(1);
        first.join();
        constexpr auto constant = static_cast<std::size_t>(map::plant_cell_check::constant);
        CHECK(counters[0].checks[constant] + counters[1].checks[constant] == 1);
        map::plant_worker worker;
        for (std::size_t index = 0; index < xs.size(); ++index) {
            const auto expected = reference.sample(scope, xs[index], z, worker);
            map_ground_tests::words a, b;
            point(a, actual[index]);
            point(b, expected);
            CHECK(a.digest() == b.digest());
        }
    }

    TEST_CASE("a chunk works out the bands that two portals share once each") {
        const khaoz::fp::FpScope fp;
        const map_space_tests::prepared_fixture fixture(2, "reused-bands");
        map::foliage::layer layer{};
        layer.support = {map::foliage::support_kind::surface, "floor"};
        map::plant_chunk_view chunk{{.blockers = 0, .masks = 0}};
        chunk.effective = &fixture.view;
        chunk.layer = &layer;
        const auto planted =
            map::plant_space::prepare(fp, chunk, fixture.portal_points.front(), fixture.portal_points.front(), 4096);
        REQUIRE(std::holds_alternative<map::plant_space>(planted));
        CHECK(std::get<map::plant_space>(planted).resolved_bands() == 2);
    }

} // TEST_SUITE
