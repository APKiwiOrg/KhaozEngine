#include "map_window_oracle.hpp"
#include "map_window_oracle_content.hpp"
#include "map_window_oracle_findings.hpp"
#include "map_window_oracle_fixture.hpp"
#include "map_window_oracle_hosted.hpp"
#include "map_window_oracle_maps.hpp"
#include "map_window_oracle_mix.hpp"
#include "map_window_oracle_raw.hpp"
#include "map_window_oracle_records.hpp"
#include "map_window_oracle_sweep.hpp"
#include "map_window_oracle_unread_wall.hpp"
#include "map_window_oracle_windows.hpp"
#include "worlddata/map/root_surfaces.hpp"

#include "map_open_folder.hpp"
#include "map_prefab_inventory_trace.hpp"
#include "map_trace_environment.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <charconv>
#include <chrono>
#include <cmath>
#include <cstdint>
#include <filesystem>
#include <fstream>
#include <limits>
#include <map>
#include <memory>
#include <optional>
#include <ostream>
#include <ranges>
#include <set>
#include <span>
#include <sstream>
#include <string>
#include <string_view>
#include <tuple>
#include <utility>
#include <variant>
#include <vector>

namespace {

using namespace map_window_oracle;

bool calibrate_base() { return map_trace::environment("KE_MAP_WINDOW_ORACLE_CALIBRATE") == "78025f287b"; }

bool allow_rim_only() {
    return calibrate_base() || map_trace::environment("KE_MAP_WINDOW_ORACLE_ALLOW_RIM_ONLY") == "1";
}

bool known_base_difference(std::string_view name, const comparison& answer) {
    if (!calibrate_base() || answer.result != outcome::difference)
        return false;
    const std::string_view text = answer.description;
    const auto missing = [&](std::string_view surface) {
        return text.find(" status narrow=Corrupt reason=46 ") != std::string_view::npos &&
               text.find(surface) != std::string_view::npos && text.ends_with("whole=Complete");
    };
    if (name == "fine-ring")
        return text.find(
                   " held record[0] narrow(8)=outside-map@fine/300000001/0 whole(10)=distant-ring@fine/300000001/0") !=
               std::string_view::npos;
    if (name == "rim-wall")
        return text.find(" held record[0] narrow(8)=world@far/20/0 whole(11)=rim-wall@far/20/0") !=
               std::string_view::npos;
    if (name == "far-wall")
        return text.find(" held record[0] narrow(2)=outdoor@far/") != std::string_view::npos &&
               text.find(" whole(5)=lower@far/") != std::string_view::npos;
    if (name == "rim-chain")
        return missing(" surface=far-ledge record=");
    if (name == "rim-seat")
        return missing(" surface=wall record=");
    return (name == "far-chain" || name == "seat" || name == "paint" || name == "paint-gap") &&
           missing(" surface=ledge record=");
}

void check_map(const open_map& map, std::string_view assets, const window_case& window) {
    const auto answer =
        compare_window(map, capture_fixture(map, assets), window, {.narrow = narrow_scene, .whole = whole_scene});
    report_compared(window.map, answer.compared);
    if (answer.cut.measured)
        MESSAGE(window.map << " drawn cut narrow=" << answer.cut.narrow_triangles
                           << " whole=" << answer.cut.whole_triangles);
    if (answer.result == outcome::paint_outside || (answer.result == outcome::rim_only && allow_rim_only()) ||
        known_base_difference(window.map, answer))
        MESSAGE(answer.description);
    else
        CHECK_MESSAGE(answer.result == outcome::equal, answer.description);
}

void compare_map(const std::filesystem::path& file, std::string_view assets, const window_case& window) {
    const auto map = map_trace::opened(open_map::from_file(file.string()));
    check_map(*map, assets, window);
}

void compare_trace_map(std::string_view scene, std::string_view name, const scene_scope& scope) {
    std::ifstream table("fixtures/map/scene-windows-far-record.tsv");
    REQUIRE(table.good());
    std::string document;
    std::string line;
    while (std::getline(table, line)) {
        if (line.starts_with("M\t")) {
            const auto row = map_prefab_inventory_trace::columns<3>(line, '\t');
            document = row[2];
        } else if (line.starts_with("W\t")) {
            const auto row = map_prefab_inventory_trace::columns<4>(line, '\t');
            if (row[1] == scene && row[2] == name) {
                const auto map = map_trace::opened(open_map::from_memory(document));
                check_map(*map, scene, {name, 0, scope});
                return;
            }
        }
    }
    FAIL("Missing fixture " << scene << '/' << name);
}

std::uint32_t number_from_environment(const char* name, std::uint32_t fallback) {
    const auto text = map_trace::environment(name);
    if (!text)
        return fallback;
    std::uint32_t number = 0;
    const auto [end, status] = std::from_chars(text->data(), text->data() + text->size(), number);
    REQUIRE_MESSAGE((status == std::errc{} && end == text->data() + text->size()), name);
    return number;
}

auto accepted_documents() {
    std::set<std::string, std::less<>> accepted;
    if (const auto receipt = map_trace::environment("KE_MAP_WINDOW_ORACLE_RECEIPT")) {
        std::ifstream input(*receipt);
        REQUIRE_MESSAGE(input.good(), *receipt);
        std::string digest;
        while (input >> digest)
            accepted.insert(digest);
        REQUIRE(input.eof());
    }
    return accepted;
}

// Together they compare every family, and one of them a window over a placed building and crossed floors without paint.
constexpr std::array<std::uint32_t, 5> ordinary_mixes{58, 67, 94, 169, 233};

auto all_ingredient_pairs() {
    constexpr auto kinds = static_cast<std::size_t>(map_kind::count);
    std::vector<std::pair<map_kind, map_kind>> result;
    for (std::size_t first = 0; first < kinds; ++first)
        for (std::size_t second = first + 1; second < kinds; ++second)
            result.emplace_back(static_cast<map_kind>(first), static_cast<map_kind>(second));
    return result;
}

void check_seed(std::uint32_t seed, const generated_map& generated, sweep_counts& counts, finding_groups& groups,
                std::chrono::steady_clock::time_point start) {
    ++counts.maps;
    CAPTURE(seed);
    CAPTURE(kind_name(generated.kind));
    save_sample("seed-" + std::to_string(seed) + ".json", generated.document);
    if (export_only())
        return;
    const auto map = map_trace::opened(open_map::from_memory(generated.document));
    const auto generation = capture_fixture(*map, generated.assets);
    hosted_seed_report hosted;
    const auto check = [&](const scene_scope& scope) {
        window_case window{kind_name(generated.kind), seed, scope};
        window.allow_unread_wall = generated.kind == map_kind::crossed_floors;
        const auto answer = compare_window(*map, generation, window, {.narrow = narrow_scene, .whole = whole_scene});
        hosted.observe(answer, scope);
        if (known_base_difference(kind_name(generated.kind), answer)) {
            ++counts.windows;
            if (counts.calibration_differences++ == 0)
                MESSAGE("calibrated at map "
                        << counts.maps << " seconds="
                        << std::chrono::duration<double>(std::chrono::steady_clock::now() - start).count() << " "
                        << answer.description);
        } else {
            count_window(answer, scope, counts, start);
            groups.observe(seed, answer, scope);
        }
    };
    probe_windows(seed, generated.kind, generated.borders, check);
    hosted.report(seed);
}

void compare_solid_cases(std::string_view group) {
    const std::filesystem::path cases("fixtures/map/window-oracle/solid");
    std::ifstream windows(cases / "windows.tsv");
    REQUIRE(windows.good());
    std::string line;
    std::size_t checked = 0;
    std::size_t unequal = 0;
    while (std::getline(windows, line)) {
        const auto fields = map_prefab_inventory_trace::columns<10>(line, '\t');
        if (fields[0] != group)
            continue;
        ++checked;
        const auto coordinates = [&](std::size_t column) { return std::stof(std::string(fields[column])); };
        const auto scope = scope_for(coordinates(3), coordinates(4), coordinates(5), coordinates(6));
        const auto path = cases / fields[1];
        const auto map = map_trace::opened(open_map::from_file(path.string()));
        std::vector<std::string_view> expected;
        for (const auto part : std::views::split(fields[9], ','))
            expected.emplace_back(part.begin(), part.end());
        const window_case window{.map = fields[1], .seed = 0, .scope = scope, .expected_records = expected};
        CAPTURE(fields[1]);
        const auto generation = capture_fixture(*map, fields[2]);
        const auto answer = compare_window(*map, generation, window, {.narrow = narrow_scene, .whole = whole_scene});
        report_compared(window.map, answer.compared);
        CHECK_MESSAGE(answer.result == outcome::equal, answer.description);
        if (answer.result != outcome::equal) {
            ++unequal;
            continue;
        }
        const auto minimum = [&](std::size_t column) { return std::stoull(std::string(fields[column])); };
        CHECK(answer.compared[compared_kind::walls] >= minimum(7));
        CHECK(answer.compared[compared_kind::links] >= minimum(8));
    }
    CHECK(checked > 0);
    MESSAGE(group << " windows=" << checked << " unequal=" << unequal);
}

} // namespace

TEST_CASE("a slanted soft outline agrees across patch joins" * doctest::test_suite("map_window_oracle_soft_outline")) {
    for (const bool turned : {false, true}) {
        const auto document = make_slanted_soft_map(turned);
        const std::string_view name = turned ? "seed-soft-outline-turned.json" : "seed-soft-outline-straight.json";
        save_sample(name, document);
        if (export_only())
            continue;
        const auto map = map_trace::opened(open_map::from_memory(document));
        const auto generation = capture_fixture(*map, "");
        constexpr std::array windows{std::array{7.5F, 24.5F}, std::array{7.75F, 8.25F}, std::array{15.75F, 16.25F},
                                     std::array{23.75F, 24.25F}};
        for (std::size_t i = 0; i < windows.size(); ++i) {
            CAPTURE(turned);
            CAPTURE(windows[i][0]);
            const window_case window{name, 0, slanted_outline_window(windows[i], turned)};
            const auto answer =
                compare_window(*map, generation, window, {.narrow = narrow_scene, .whole = whole_scene});
            const std::size_t min_patches = i == 0 ? 3 : 1;
            MESSAGE(name << " soft patches narrow=" << answer.cut.narrow_soft_patches
                         << " whole=" << answer.cut.whole_soft_patches);
            CHECK_MESSAGE(answer.result == outcome::equal, answer.description);
            CHECK(answer.cut.narrow_soft_patches >= min_patches);
            CHECK(answer.cut.whole_soft_patches >= min_patches);
        }
    }
}

TEST_CASE("a translated chain brings a wall stored in a read patch" *
          doctest::test_suite("map_window_oracle_moved_walls")) {
    compare_solid_cases("read-chain");
}

TEST_CASE("a translated wall crosses a window whose patches hold neither chain" *
          doctest::test_suite("map_window_oracle_moved_walls")) {
    compare_solid_cases("unread-chains");
}

TEST_CASE("ground of the floor of its lines brings a wall that is stored far away" *
          doctest::test_suite("map_window_oracle_moved_walls")) {
    compare_solid_cases("ground-of-lines");
}

TEST_CASE("a window may lack only what has no ground of the floor of its lines" *
          doctest::test_suite("map_window_oracle_moved_walls")) {
    constexpr std::array maps{std::tuple{"seed-unread-moved-wall.json", "wall-2-0", wall_ground::none},
                              std::tuple{"wall-beside-ground.json", "wall-2-0", wall_ground::other_floor},
                              std::tuple{"wall-over-other-floor.json", "wall-2-0", wall_ground::other_floor},
                              std::tuple{"wall-over-storing-floor.json", "wall-2-0", wall_ground::other_floor},
                              std::tuple{"wall-over-floor-of-lines.json", "wall-2-0", wall_ground::floor_of_its_lines},
                              std::tuple{"stairs-over-other-floor.json", "stair-2-0", wall_ground::other_floor}};
    for (const auto& [file, id, expected] : maps) {
        CAPTURE(file);
        const auto map = map_trace::opened(
            open_map::from_file((std::filesystem::path("fixtures/map/window-oracle/solid") / file).string()));
        const auto product = whole_product(capture_fixture(*map, "mixed"), whole_query(), false);
        const authored_topology raw(product->context().source(), {});
        CHECK(ground_at_record(raw.view(), id) == expected);
    }
}

// One fixture holds a wall over no ground.
TEST_CASE("a wall or stairs cross a window that reads no patch of their record" *
          doctest::test_suite("map_window_oracle_unread_walls")) {
    compare_solid_cases("unread-wall");
}

TEST_CASE("an aside patch reached through a wall line still supplies its own wall" *
          doctest::test_suite("map_window_oracle")) {
    compare_solid_cases("through-line-wall");
}

TEST_CASE("an aside ceiling bound still supplies its own wall" * doctest::test_suite("map_window_oracle")) {
    compare_solid_cases("through-line-ceiling-bound");
}

TEST_CASE("a small window holds the wall and its stairs between the ends" *
          doctest::test_suite("map_window_oracle_long_stairs")) {
    compare_solid_cases("long-stair");
}

TEST_CASE("a window over a porch and the building floor holds the porch records" *
          doctest::test_suite("map_window_oracle_porches")) {
    compare_solid_cases("porch-and-floor");
}

TEST_CASE("a window over only the porch holds the porch records" * doctest::test_suite("map_window_oracle_porches")) {
    compare_solid_cases("porch-only");
}

TEST_CASE("the far storage patch supplies a room ring at its own location" * doctest::test_suite("map_window_oracle")) {
    compare_map("fixtures/map/window-oracle/fine-ring.json", "shore",
                {"fine-ring", 0, scope_for(.25F, -.9F, 82, -.1F, scene_channels::water)});
}

TEST_CASE("ground with cells of five nanometres is drawn whole" * doctest::test_suite("map_window_oracle")) {
    constexpr std::uint32_t row = 3;
    constexpr float place = 600;
    const auto sample = make_long_fraction_map(row).map;
    save_sample("seed-fine-ground.json", sample.document);
    const auto map = map_trace::opened(open_map::from_memory(sample.document));
    check_map(*map, sample.assets,
              {"fine-ground", row, scope_for(place - 1, -1, place + 1, 1, scene_channels::terrain)});
}

TEST_CASE("a limit that only the window meets is a fault up to 200 m in both directions" *
          doctest::test_suite("map_window_oracle")) {
    const comparison limit{outcome::narrow_limit, {}};
    const auto found = [&](float width, float depth) { return finding_of(limit, scope_for(0, 0, width, depth)); };
    CHECK(found(200, 200) == finding::short_limit);
    CHECK(found(200.5F, 1) == finding::long_limit);
    CHECK(found(1, 200.5F) == finding::long_limit);
    CHECK_FALSE(accepted(finding::short_limit));
    CHECK(accepted(finding::long_limit));
}

TEST_CASE("a window reports its own page limit" * doctest::test_suite("map_window_oracle")) {
    const auto sample = make_map(0);
    const auto map = map_trace::opened(open_map::from_memory(sample.document));
    auto scope = scope_for(-.25F, -.25F, 1.25F, 1.25F, scene_channels::terrain);
    constexpr std::int32_t page_limit = 1;
    scope.surfaces.limits.page_reads = page_limit;
    const auto actual = narrow_scene(*map, capture_fixture(*map, sample.assets), scope);
    REQUIRE(actual.status == scoped_scene_status::capacity_exceeded);
    if (!actual.capacity) {
        FAIL("Missing page limit detail");
        return;
    }
    CHECK(actual.capacity->budget().view() == "MaxPageReads");
    CHECK(actual.capacity->limit() == page_limit);
}

TEST_CASE("the scene gives the wall half a cell past the window" * doctest::test_suite("map_window_oracle")) {
    compare_map("fixtures/map/window-oracle/rim-wall.json", "shore",
                {"rim-wall", 0, scope_for(1, -1.5F, 1279.5F, -.25F)});
}

TEST_CASE("a floor seen only at the window rim supplies its chain's other floor" *
          doctest::test_suite("map_window_oracle")) {
    compare_map("fixtures/map/window-oracle/rim-chain.json", "shore", {"rim-chain", 0, scope_for(0, -2, 1279.5F, 1)});
}

TEST_CASE("a diagonal floor supplies its chain's other floor" * doctest::test_suite("map_window_oracle")) {
    compare_map("fixtures/map/window-oracle/rim-chain-turned.json", "shore",
                {"rim-chain-turned", 0, scope_for(0, -1000, 84, 1)});
}

TEST_CASE("a placed tree can find its seat beside a patch boundary" * doctest::test_suite("map_window_oracle")) {
    compare_map("fixtures/map/window-oracle/rim-seat.json", "shore",
                {"rim-seat", 0, scope_for(63.25F, -.75F, 63.75F, -.25F)});
}

TEST_CASE("a previously unknown floor answers in the one-cell rim" * doctest::test_suite("map_window_oracle")) {
    compare_map("fixtures/map/window-oracle/rim-ground.json", "",
                {"rim-ground", 0, scope_for(-74.5F, -69, -64.5F, -59)});
}

TEST_CASE("near plants prepare when their exterior is stored with a distant chain" *
          doctest::test_suite("map_window_oracle")) {
    compare_trace_map("yard", "ChainOfOtherGround", scope_for(-2, -2, 4, 4, scene_channels::foliage));
}

TEST_CASE("both chains are available when the lower chain comes from a neighbouring window" *
          doctest::test_suite("map_window_oracle")) {
    compare_trace_map("shore", "StripOfTwoWindows", scope_for(-2, -2, 100, 4));
}

TEST_CASE("a ring over a gap has the same room membership" * doctest::test_suite("map_window_oracle")) {
    compare_trace_map("shore", "RingOverNoGround", scope_for(-2, -2, 100, 4));
}

TEST_CASE("a footprint read early does not cut off the patch beyond it" * doctest::test_suite("map_window_oracle")) {
    compare_trace_map("shore", "LineBesideTheWindow", scope_for(-2, -2, 255.5F, 4));
}

TEST_CASE("paint on two buildings does not lose ground in their gap" * doctest::test_suite("map_window_oracle")) {
    auto scope = scope_for(1, -4, 4, -1, scene_channels::placements);
    scope.draw = {-2, -64, -8, 268, 64, 1};
    compare_map("fixtures/map/window-oracle/paint-gap.json", "paint-gap", {"paint-gap", 0, scope});
}

TEST_CASE("a mask with a far record owner leaves the near plants unchanged" *
          doctest::test_suite("map_window_oracle_far_mask")) {
    compare_map("fixtures/map/window-oracle/far-mask.json", "shore",
                {"far-mask", 0, scope_for(-.25F, -.25F, 1.25F, 1.25F, scene_channels::foliage), true});
}

TEST_CASE("windows sharing a chunk agree on plants over a distant paint partition" *
          doctest::test_suite("map_window_oracle_painted_plants")) {
    constexpr auto fixture = "fixtures/map/window-oracle/paint-plant-gap.json";
    compare_map(fixture, "paint-gap",
                {"paint-plant-west", 0, scope_for(-9.5F, -7, .5F, 3, scene_channels::foliage), false, true});
    compare_map(fixture, "paint-gap",
                {"paint-plant-east", 0, scope_for(.5F, -7, 6, 3, scene_channels::foliage), false, true});
}

TEST_CASE("paint inside the window participates in the comparison" *
          doctest::test_suite("map_window_oracle_paint_inside")) {
    compare_map("fixtures/map/window-oracle/paint-plant-gap.json", "paint-gap",
                {"inside-paint", 0, scope_for(.75F, -4, 4.75F, -.25F, scene_channels::terrain)});
}

TEST_CASE("a difference outside requires a proof that only external building paint was omitted" *
          doctest::test_suite("map_window_oracle_paint_outside")) {
    const auto map = map_trace::opened(open_map::from_file("fixtures/map/window-oracle/paint-rounded-cut.json"));
    const auto generation = capture_fixture(*map, "mixed");
    for (const float edge : {.5F, 1.5F}) {
        const auto answer = compare_window(*map, generation,
                                           {"outside-paint", 0, scope_for(-9.5F, -7, edge, 3, scene_channels::terrain)},
                                           {.narrow = narrow_scene, .whole = whole_scene});
        CAPTURE(edge);
        CHECK_MESSAGE(answer.result == outcome::paint_outside, answer.description);
        if (edge == 1.5F) {
            CHECK(answer.paint.cut > 0);
            CHECK(answer.paint.rounded_plain > 0);
            CHECK(answer.paint.used.height > 0);
            MESSAGE("rounded control position limit=" << answer.paint.used.position
                                                      << " m height limit=" << answer.paint.used.height << " m");
        }
    }
}

TEST_CASE("a building inside the draw box is a placement answer even beyond the physical rectangle" *
          doctest::test_suite("map_window_oracle_paint_building")) {
    auto scope = scope_for(-9.5F, -7, .5F, 3, scene_channels::placements);
    scope.draw.max_x = 6;
    compare_map("fixtures/map/window-oracle/paint-plant-gap.json", "paint-gap", {"draw-building", 0, scope});
}

TEST_CASE("outside paint does not excuse missing detail on the other side of an edge" *
          doctest::test_suite("map_window_oracle_paint_edge")) {
    compare_map("fixtures/map/window-oracle/paint-edge-gap.json", "paint-gap",
                {"paint-edge", 0, scope_for(-9.5F, 0, .5F, 3, scene_channels::terrain)});
}

TEST_CASE("a saved map can be replayed from outside the fixture tree" *
          doctest::test_suite("map_window_oracle_replay")) {
    const auto file = map_trace::environment("KE_MAP_WINDOW_ORACLE_FILE");
    REQUIRE(file);
    auto scope = scope_for(10, 30, 191.5F, 34, scene_channels::terrain);
    if (const auto window = map_trace::environment("KE_MAP_WINDOW_ORACLE_WINDOW")) {
        std::istringstream text(*window);
        std::array<float, 4> box{};
        REQUIRE(static_cast<bool>(text >> box[0] >> box[1] >> box[2] >> box[3]));
        scope = scope_for(box[0], box[1], box[2], box[3]);
    }
    if (const auto draw = map_trace::environment("KE_MAP_WINDOW_ORACLE_DRAW")) {
        std::istringstream text(*draw);
        auto& box = scope.draw;
        REQUIRE(static_cast<bool>(text >> box.min_x >> box.min_y >> box.min_z >> box.max_x >> box.max_y >> box.max_z));
    }
    if (const auto heights = map_trace::environment("KE_MAP_WINDOW_ORACLE_HEIGHTS")) {
        std::istringstream text(*heights);
        for (auto* height : {&scope.surfaces.min_y, &scope.surfaces.max_y}) {
            std::string token;
            REQUIRE(static_cast<bool>(text >> token));
            if (token != "null") {
                std::istringstream value(token);
                float metres{};
                REQUIRE(static_cast<bool>(value >> metres));
                *height = metres;
            }
        }
    }
    const auto mask =
        number_from_environment("KE_MAP_WINDOW_ORACLE_CHANNELS", static_cast<std::uint32_t>(scope.channels));
    REQUIRE(mask <= static_cast<std::uint32_t>(scene_channels::all));
    scope.channels = static_cast<scene_channels>(mask);
    const auto assets = map_trace::environment("KE_MAP_WINDOW_ORACLE_ASSETS").value_or("river");
    compare_map(file.value_or(""), assets, {"saved-map", 0, scope});
}

TEST_CASE("generated map windows equal the whole map at patch boundaries" *
          doctest::test_suite("map_window_oracle_seeds")) {
    const auto first = number_from_environment("KE_MAP_WINDOW_ORACLE_FIRST_SEED", 0);
    const auto count =
        number_from_environment("KE_MAP_WINDOW_ORACLE_SEEDS", static_cast<std::uint32_t>(map_kind::count));
    REQUIRE(count > 0);
    constexpr auto kinds = static_cast<std::uint32_t>(map_kind::count);
    const auto selector = map_trace::environment("KE_MAP_WINDOW_ORACLE_KIND");
    const bool indexed = map_trace::environment("KE_MAP_WINDOW_ORACLE_FAMILY_INDEXED") == "1";
    std::uint32_t ordinal = 0;
    if (indexed) {
        const auto wanted = selector.value_or("");
        while (ordinal < kinds && wanted != kind_name(static_cast<map_kind>(ordinal)))
            ++ordinal;
        REQUIRE(ordinal < kinds);
    }
    const auto stride = indexed ? kinds : 1;
    const auto start_seed = static_cast<std::uint64_t>(first) * stride + ordinal;
    REQUIRE(start_seed + static_cast<std::uint64_t>(count - 1) * stride <= std::numeric_limits<std::uint32_t>::max());
    const bool full_sweep = !selector && first == 0 && count >= kinds;
    std::array<sweep_counts, kinds> all_counts;
    finding_groups groups;
    const auto start = std::chrono::steady_clock::now();
    for (std::uint32_t i = 0; i < count; ++i) {
        const auto seed = static_cast<std::uint32_t>(start_seed + static_cast<std::uint64_t>(i) * stride);
        const auto kind = static_cast<map_kind>(seed % kinds);
        if (!selector || *selector == kind_name(kind))
            check_seed(seed, make_map(seed), all_counts[static_cast<std::size_t>(kind)], groups, start);
    }
    std::size_t tested = 0;
    std::size_t compared_windows = 0;
    compared_content total;
    paint_roundoff maximum_roundoff;
    for (std::uint32_t i = 0; i < kinds; ++i) {
        const auto& counts = all_counts[i];
        tested += counts.maps;
        compared_windows += counts.compared_windows;
        add_compared(total, counts.compared);
        maximum_roundoff.position = std::max(maximum_roundoff.position, counts.maximum_roundoff.position);
        maximum_roundoff.height = std::max(maximum_roundoff.height, counts.maximum_roundoff.height);
        const auto kind = static_cast<map_kind>(i);
        if (counts.maps != 0 && !export_only())
            report_family(kind, counts.compared, full_sweep || kind == map_kind::crossed_floors);
        if (hosted_sweep() && !export_only() && (!selector || *selector == kind_name(kind)))
            CHECK_MESSAGE(std::ranges::any_of(counts.compared.rows, [](auto amount) { return amount != 0; }),
                          kind_name(kind) << " compared nothing");
        MESSAGE(kind_name(static_cast<map_kind>(i))
                << " maps=" << counts.maps << " windows=" << counts.windows << " equal=" << counts.equal
                << " compared=" << counts.compared_windows << " refused=" << counts.refused_windows
                << " partly-compared=" << counts.partly_compared_windows << " narrow-limit=" << counts.limited
                << " rim-only=" << counts.rim_only << " unread-walls=" << counts.unread_walls
                << " paint-outside=" << counts.paint_outside << " paint-cut=" << counts.paint_pieces.cut
                << " paint-touched=" << counts.paint_pieces.touch << " paint-held-without-triangles="
                << counts.paint_pieces.held_without_triangles << " paint-unpacked=" << counts.paint_pieces.unpacked
                << " paint-disjoint=" << counts.paint_pieces.separated << " paint-rounded-plain-windows="
                << counts.paint_pieces.rounded_plain << " known=" << counts.calibration_differences);
        if (kind == map_kind::grid && !export_only() && !allow_rim_only()) {
            CHECK(counts.compared_windows == counts.windows);
            CHECK(counts.refused_windows == 0);
        }
        if (kind == map_kind::crossed_floors)
            MESSAGE("crossed floor windows compared="
                    << counts.compared_windows << " with walls or stairs=" << counts.wall_or_stair_windows
                    << " corrupt references=" << counts.corrupt_references << " unread walls=" << counts.unread_walls);
        if (counts.maximum_roundoff.position > 0 || counts.maximum_roundoff.height > 0)
            MESSAGE("largest used roundoff in metres position=" << counts.maximum_roundoff.position
                                                                << " height=" << counts.maximum_roundoff.height);
        if (counts.cut_windows != 0)
            MESSAGE("terrain cuts checked=" << counts.cut_windows << " nonempty=" << counts.nonempty_cuts);
        report_sweep_refusals(kind_name(static_cast<map_kind>(i)), counts);
        if (counts.limited != 0)
            MESSAGE(counts.first_limit);
        CHECK_MESSAGE(counts.short_limits == 0, counts.first_short_limit);
        if (!allow_rim_only())
            CHECK_MESSAGE(counts.rim_only == 0, counts.first_rim_only);
        else if (counts.rim_only != 0)
            MESSAGE(counts.first_rim_only);
        if (counts.paint_outside != 0)
            MESSAGE(counts.first_paint_outside);
        CHECK_MESSAGE(counts.first_difference.empty(), "first difference at map "
                                                           << counts.first_difference_map
                                                           << " seconds=" << counts.first_difference_time.count() << " "
                                                           << counts.first_difference);
    }
    CHECK(tested > 0);
    if (!export_only()) {
        groups.report();
        if (const auto minimum = number_from_environment("KE_MAP_WINDOW_ORACLE_MIN_COMPARED_WINDOWS", 0); minimum != 0)
            CHECK(compared_windows >= minimum);
        report_compared("single-family sweep", total, full_sweep);
        MESSAGE("largest used roundoff in metres position=" << maximum_roundoff.position
                                                            << " height=" << maximum_roundoff.height);
    }
}

TEST_CASE("a turned building paint and plants agree two kilometres from the origin" *
          doctest::test_suite("map_window_oracle_mixed")) {
    const std::filesystem::path file = "fixtures/map/window-oracle/paint-distant-plants.json";
    const auto document = map_prefab_inventory_trace::file(file);
    constexpr std::string_view sample = "seed-mix-distant-paint.json";
    save_sample(sample, document);
    if (export_only())
        return;
    if (hosted_sweep() || map_trace::environment("KE_MAP_WINDOW_ORACLE_REQUIRE_PAIR_COVERAGE") == "1")
        REQUIRE(accepted_documents().contains(document_digest(document)));
    const auto map = map_trace::opened(open_map::from_memory(document));
    const window_case window{sample, 0, scope_for(2046, -7, 2054, 3)};
    const auto answer = compare_window(*map, capture_fixture(*map, "paint-gap"), window,
                                       {.narrow = narrow_scene, .whole = whole_scene});
    report_compared(sample, answer.compared);
    CHECK_MESSAGE((answer.result == outcome::equal || answer.result == outcome::paint_outside), answer.description);
    CHECK(answer.compared[compared_kind::plants] > 0);
    CHECK(answer.cut.narrow_triangles > 0);
    CHECK(answer.cut.whole_triangles > 0);
}

TEST_CASE("random combinations exercise the borders of several ingredients in one map" *
          doctest::test_suite("map_window_oracle_mixed")) {
    constexpr auto kinds = static_cast<std::size_t>(map_kind::count);
    const auto first = number_from_environment("KE_MAP_WINDOW_ORACLE_FIRST_SEED", 0);
    const auto count = number_from_environment("KE_MAP_WINDOW_ORACLE_MIX_SEEDS", 1);
    REQUIRE(count > 0);
    REQUIRE(count - 1 <= std::numeric_limits<std::uint32_t>::max() - first);
    const bool export_samples = export_only();
    const bool require_coverage = map_trace::environment("KE_MAP_WINDOW_ORACLE_REQUIRE_PAIR_COVERAGE") == "1";
    const bool paired = require_coverage || map_trace::environment("KE_MAP_WINDOW_ORACLE_PAIR_MATRIX") == "1";
    const bool has_receipt = map_trace::environment("KE_MAP_WINDOW_ORACLE_RECEIPT").has_value();
    const bool ordinary = !paired && !map_trace::environment("KE_MAP_WINDOW_ORACLE_FIRST_SEED") &&
                          !map_trace::environment("KE_MAP_WINDOW_ORACLE_MIX_SEEDS");
    std::vector<std::uint32_t> seeds(ordinary_mixes.begin(), ordinary_mixes.end());
    if (!ordinary) {
        seeds.resize(count);
        std::ranges::generate(seeds, [next = first]() mutable { return next++; });
    }
    if ((hosted_sweep() || require_coverage) && !export_samples)
        REQUIRE_MESSAGE(has_receipt, "The comparison needs the C# open/save/reopen receipt");
    const auto accepted = accepted_documents();
    const auto matrix = all_ingredient_pairs();
    std::size_t verified = 0;
    std::size_t rejected = 0;
    std::size_t separated = 0;
    bool house_over_crossed_floors = false;
    std::array<sweep_counts, kinds> results;
    finding_groups groups;
    std::array<std::array<std::size_t, kinds>, kinds> pairs{};
    const auto start = std::chrono::steady_clock::now();
    for (const auto seed : seeds) {
        CAPTURE(seed);
        const auto pair = paired && seed < matrix.size() ? std::optional(matrix[seed]) : std::nullopt;
        const auto generated = make_mixed_map(seed, pair);
        save_sample("seed-mix-" + std::to_string(seed) + ".json", generated.document);
        separated += generated.separated_water;
        std::string families;
        for (const auto& ingredient : generated.ingredients)
            families.append(" ").append(kind_name(ingredient.kind));
        MESSAGE("mix " << seed << " families:" << families);
        if (export_samples)
            continue;
        const bool verified_here = has_receipt && accepted.contains(document_digest(generated.document));
        verified += verified_here;
        if (has_receipt && !verified_here) {
            ++rejected;
            MESSAGE("map seed-mix-" << seed << " has no C# acceptance");
            continue;
        }
        const auto map = map_trace::opened(open_map::from_memory(generated.document));
        const auto generation = capture_fixture(*map, "mixed");
        hosted_seed_report hosted;
        const auto holds = [&](map_kind kind) {
            return std::ranges::find(generated.ingredients, kind, &ingredient_borders::kind) !=
                   generated.ingredients.end();
        };
        const auto crossed = holds(map_kind::crossed_floors);
        const auto painted = holds(map_kind::paint);
        const auto touch = [&](map_kind a, map_kind b) {
            const auto [left, right] = std::minmax({a, b});
            if (verified_here)
                ++pairs[static_cast<std::size_t>(left)][static_cast<std::size_t>(right)];
            house_over_crossed_floors |= !painted && left == map_kind::buildings && right == map_kind::crossed_floors;
        };
        const auto compare = [&](map_kind kind, const scene_scope& scope) {
            auto& counts = results[static_cast<std::size_t>(kind)];
            const std::string name = std::string("mix-") + std::string(kind_name(kind));
            window_case window{name, seed, scope};
            window.allow_unread_wall = crossed;
            const auto answer =
                compare_window(*map, generation, window, {.narrow = narrow_scene, .whole = whole_scene});
            hosted.observe(answer, scope);
            count_window(answer, scope, counts, start);
            groups.observe(seed, answer, scope);
            return answer.result == outcome::equal || answer.result == outcome::paint_outside ||
                   (answer.result != outcome::narrow_limit && answer.whole_problem.empty());
        };
        for (const auto& ingredient : generated.ingredients) {
            ++results[static_cast<std::size_t>(ingredient.kind)].maps;
            probe_windows(seed, ingredient.kind, ingredient.borders, [&](const scene_scope& scope) {
                if (!compare(ingredient.kind, scope))
                    return;
                const auto near = [&](const map_border& border) {
                    return scope.draw.min_x - border.cell <= border.x && border.x <= scope.draw.max_x + border.cell &&
                           scope.draw.min_z - border.cell <= border.z && border.z <= scope.draw.max_z + border.cell;
                };
                for (const auto& other : generated.ingredients) {
                    if (other.kind == ingredient.kind || !std::ranges::any_of(other.borders, near))
                        continue;
                    touch(ingredient.kind, other.kind);
                }
            });
        }
        for (std::size_t left_group = 0; left_group < generated.ingredients.size(); ++left_group)
            for (std::size_t right_group = left_group + 1; right_group < generated.ingredients.size(); ++right_group) {
                const auto& a = generated.ingredients[left_group];
                const auto& b = generated.ingredients[right_group];
                const auto left = static_cast<std::size_t>(std::min(a.kind, b.kind));
                const auto right = static_cast<std::size_t>(std::max(a.kind, b.kind));
                if (pairs[left][right] != 0)
                    continue;
                const auto closest = [](std::span<const map_border> sites, map_border toward) {
                    return *std::ranges::min_element(sites, {}, [&](const map_border& border) {
                        return std::abs(border.x - toward.x) + std::abs(border.z - toward.z);
                    });
                };
                const auto previous = closest(a.borders, b.borders.front());
                const auto next = closest(b.borders, previous);
                const auto margin = std::max({previous.cell, next.cell, 1.0F});
                if (std::abs(previous.x - next.x) > 256 || std::abs(previous.z - next.z) > 256)
                    continue;
                const auto window =
                    scope_for(std::min(previous.x, next.x) - margin, std::min(previous.z, next.z) - margin,
                              std::max(previous.x, next.x) + margin, std::max(previous.z, next.z) + margin);
                if (compare(a.kind, window))
                    touch(a.kind, b.kind);
            }
        hosted.report(seed);
    }
    MESSAGE("mixed maps=" << seeds.size() << " C# accepted=" << verified << " without C# acceptance=" << rejected
                          << " separated plant and water maps=" << separated);
    if (export_samples)
        return;
    groups.report();
    std::string missing_ingredients;
    std::string missing_pairs;
    compared_content total;
    paint_roundoff maximum_roundoff;
    for (std::size_t left = 0; left < kinds; ++left) {
        const auto a = kind_name(static_cast<map_kind>(left));
        for (std::size_t right = left + 1; right < kinds; ++right) {
            const auto b = kind_name(static_cast<map_kind>(right));
            MESSAGE(a << "/" << b << " compared-windows=" << pairs[left][right]);
            if (pairs[left][right] == 0)
                missing_pairs.append(" ").append(a).append("/").append(b);
        }
        const auto& counts = results[left];
        add_compared(total, counts.compared);
        maximum_roundoff.position = std::max(maximum_roundoff.position, counts.maximum_roundoff.position);
        maximum_roundoff.height = std::max(maximum_roundoff.height, counts.maximum_roundoff.height);
        if (counts.maps != 0) {
            if (hosted_sweep())
                CHECK_MESSAGE(counts.compared_windows != 0, a << " compared no windows");
            if (static_cast<map_kind>(left) == map_kind::crossed_floors)
                report_family(map_kind::crossed_floors, counts.compared, true);
            else
                report_compared(a, counts.compared);
        }
        if (counts.maps == 0 || (ordinary && counts.compared_windows == 0))
            missing_ingredients.append(" ").append(a);
        MESSAGE(a << " maps=" << counts.maps << " windows=" << counts.windows << " equal=" << counts.equal
                  << " compared=" << counts.compared_windows << " refused=" << counts.refused_windows
                  << " partly-compared=" << counts.partly_compared_windows << " narrow-limit=" << counts.limited
                  << " rim-only=" << counts.rim_only << " unread-walls=" << counts.unread_walls
                  << " paint-outside=" << counts.paint_outside << " paint-cut=" << counts.paint_pieces.cut
                  << " paint-touched=" << counts.paint_pieces.touch << " paint-held-without-triangles="
                  << counts.paint_pieces.held_without_triangles << " paint-unpacked=" << counts.paint_pieces.unpacked
                  << " paint-disjoint=" << counts.paint_pieces.separated
                  << " paint-rounded-plain-windows=" << counts.paint_pieces.rounded_plain);
        if (counts.maximum_roundoff.position > 0 || counts.maximum_roundoff.height > 0)
            MESSAGE("largest used roundoff in metres position=" << counts.maximum_roundoff.position
                                                                << " height=" << counts.maximum_roundoff.height);
        if (counts.cut_windows != 0)
            MESSAGE("terrain cuts checked=" << counts.cut_windows << " nonempty=" << counts.nonempty_cuts);
        report_sweep_refusals(a, counts);
        if (counts.limited != 0)
            MESSAGE(counts.first_limit);
        CHECK_MESSAGE(counts.short_limits == 0, counts.first_short_limit);
        if (!allow_rim_only())
            CHECK_MESSAGE(counts.rim_only == 0, counts.first_rim_only);
        if (counts.paint_outside != 0)
            MESSAGE(counts.first_paint_outside);
        CHECK_MESSAGE(counts.first_difference.empty(), "first difference at map "
                                                           << counts.first_difference_map
                                                           << " seconds=" << counts.first_difference_time.count() << " "
                                                           << counts.first_difference);
    }
    report_compared("mixed sweep", total, require_coverage);
    MESSAGE("largest used roundoff in metres position=" << maximum_roundoff.position
                                                        << " height=" << maximum_roundoff.height);
    MESSAGE("unseen ingredients:" << (missing_ingredients.empty() ? " none" : missing_ingredients));
    MESSAGE("unseen ingredient pairs:" << (missing_pairs.empty() ? " none" : missing_pairs));
    if (ordinary) {
        CHECK_MESSAGE(missing_ingredients.empty(), "The ordinary mixes compare no" << missing_ingredients);
        CHECK_MESSAGE(house_over_crossed_floors, "No ordinary mix has a window over a building and crossed floors");
    }
    if (hosted_sweep() || require_coverage)
        CHECK_MESSAGE(rejected == 0, "Some generated maps have no C# acceptance");
    if (require_coverage) {
        CHECK_MESSAGE(missing_ingredients.empty(), missing_ingredients);
        CHECK_MESSAGE(missing_pairs.empty(), missing_pairs);
    }
}
