#include "map_window_oracle.hpp"
#include "map_window_oracle_maps.hpp"

#include "map_open_folder.hpp"
#include "map_prefab_inventory_trace.hpp"
#include "map_trace_environment.hpp"

#include <doctest/doctest.h>

#include <array>
#include <charconv>
#include <chrono>
#include <cmath>
#include <cstdint>
#include <filesystem>
#include <fstream>
#include <limits>
#include <memory>
#include <string>
#include <string_view>
#include <variant>

namespace {

using namespace map_window_oracle;

constexpr std::array oracle_roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};

std::shared_ptr<const scene_generation> capture(const open_map& map, std::string_view assets) {
    const auto lease = map.lease();
    const auto& root = *lease.picture().root;
    const auto graph = assets == "paint-gap"
                           ? map_prefab_inventory_trace::document_graph(
                                 root,
                                 [](const asset_reference& reference) {
                                     return map_prefab_inventory_trace::file(
                                         std::filesystem::path("fixtures/map/window-oracle") / reference.path);
                                 })
                           : map_prefab_inventory_trace::source(root, assets);
    const auto assets_result = verify_assets(graph);
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(assets_result));
    const auto captured =
        scene_generation::capture(map, std::get<std::shared_ptr<const verified_assets>>(assets_result));
    REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(captured));
    return std::get<std::shared_ptr<const scene_generation>>(captured);
}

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
        compare_window(map, capture(map, assets), window, {.narrow = narrow_scene, .whole = whole_scene});
    if ((answer.result == outcome::rim_only && allow_rim_only()) || known_base_difference(window.map, answer))
        MESSAGE(answer.description);
    else
        CHECK_MESSAGE(answer.result == outcome::equal, answer.description);
}

void compare_map(const std::filesystem::path& file, std::string_view assets, const window_case& window) {
    const auto map = map_trace::opened(open_map::from_file(file.string()));
    check_map(*map, assets, window);
}

scene_scope scope_for(float left, float bottom, float right, float top, scene_channels channels = scene_channels::all) {
    return {{{}, {left, bottom}, {right, top}, {}, {}, oracle_roles, {}, {}},
            {left, -64, bottom, right, 32, top},
            channels};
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

std::array<float, 5> around(float edge, float cell) {
    return {edge - cell / 2, std::nextafter(edge, -std::numeric_limits<float>::infinity()), edge,
            std::nextafter(edge, std::numeric_limits<float>::infinity()), edge + cell / 2};
}

struct sweep_counts {
    std::size_t maps{};
    std::size_t windows{};
    std::size_t equal{};
    std::size_t limited{};
    std::size_t rim_only{};
    std::size_t calibration_differences{};
    std::size_t first_difference_map{};
    std::chrono::duration<double> first_difference_time{};
    std::string first_limit;
    std::string first_rim_only;
    std::string first_difference;
};

void count_window(const comparison& answer, sweep_counts& counts, std::chrono::steady_clock::time_point start) {
    ++counts.windows;
    switch (answer.result) {
    case outcome::equal:
        ++counts.equal;
        break;
    case outcome::narrow_limit:
        if (counts.limited++ == 0)
            counts.first_limit = answer.description;
        break;
    case outcome::rim_only:
        if (counts.rim_only++ == 0)
            counts.first_rim_only = answer.description;
        break;
    case outcome::difference:
        if (counts.first_difference.empty()) {
            counts.first_difference_map = counts.maps;
            counts.first_difference_time = std::chrono::steady_clock::now() - start;
            counts.first_difference = answer.description;
            MESSAGE("first difference at map " << counts.first_difference_map << " seconds="
                                               << counts.first_difference_time.count() << " " << answer.description);
        }
        break;
    }
}

void check_seed(std::uint32_t seed, const generated_map& generated, sweep_counts& counts,
                std::chrono::steady_clock::time_point start) {
    ++counts.maps;
    CAPTURE(seed);
    CAPTURE(kind_name(generated.kind));
    if (const auto folder = map_trace::environment("KE_MAP_WINDOW_ORACLE_SAVE")) {
        const auto path = std::filesystem::path(*folder) / ("seed-" + std::to_string(seed) + ".json");
        map_trace::write_bytes(path, generated.document);
    }
    const auto map = map_trace::opened(open_map::from_memory(generated.document));
    const auto generation = capture(*map, generated.assets);
    const auto border = generated.borders[seed % generated.borders.size()];
    const auto width = std::array{10.0F, border.cell * 64, border.cell * 256}[seed % 3];
    const auto depth = std::array{10.0F, border.cell * 64, border.cell * 192}[seed % 3];
    const auto x_edges = around(border.x, border.cell);
    const auto z_edges = around(border.z, border.cell);
    constexpr std::array channels{scene_channels::all,        scene_channels::terrain, scene_channels::rooms,
                                  scene_channels::placements, scene_channels::water,   scene_channels::foliage,
                                  scene_channels::annotations};
    const auto channel = channels[(seed / static_cast<std::uint32_t>(map_kind::count)) % channels.size()];
    const auto check = [&](const scene_scope& scope) {
        const auto answer = compare_window(*map, generation, {kind_name(generated.kind), seed, scope},
                                           {.narrow = narrow_scene, .whole = whole_scene});
        if (known_base_difference(kind_name(generated.kind), answer)) {
            ++counts.windows;
            if (counts.calibration_differences++ == 0)
                MESSAGE("calibrated at map "
                        << counts.maps << " seconds="
                        << std::chrono::duration<double>(std::chrono::steady_clock::now() - start).count() << " "
                        << answer.description);
        } else {
            count_window(answer, counts, start);
        }
    };
    if (generated.kind == map_kind::seat) {
        for (const auto x : around(border.x, .25F))
            check(scope_for(x - .25F, border.z - .25F, x + .25F, border.z + .25F, scene_channels::placements));
        return;
    }
    if (generated.kind == map_kind::paint) {
        for (const auto x : x_edges) {
            auto scope = scope_for(1, -4, 4, -1, scene_channels::placements);
            scope.draw = {-2, -64, -8, x + 10, 64, 1};
            check(scope);
            scope.channels = static_cast<scene_channels>(static_cast<unsigned>(scene_channels::terrain) |
                                                         static_cast<unsigned>(scene_channels::placements));
            check(scope);
        }
        return;
    }
    if (generated.kind == map_kind::filled) {
        for (const auto x : x_edges)
            check(scope_for(border.x - 118, 0, x, 4, scene_channels::terrain));
        return;
    }
    if (generated.kind == map_kind::far_ring) {
        for (const auto x : x_edges)
            check(scope_for(.25F, .1F, x + 3, .9F, scene_channels::rooms));
        return;
    }
    if (generated.kind == map_kind::far_wall || generated.kind == map_kind::far_chain ||
        generated.kind == map_kind::far_strip) {
        for (const auto x : x_edges)
            check(scope_for(.25F, .1F, x, .9F, channel));
        return;
    }
    for (std::size_t edge = 0; edge < x_edges.size(); ++edge) {
        const auto x = x_edges[edge];
        const auto z = z_edges[edge];
        check(scope_for(x - width, border.z - depth / 2, x, border.z + depth / 2, channel));
        check(scope_for(border.x - width / 2, z - depth, border.x + width / 2, z, channel));
        check(scope_for(x - width, z - depth, x, z, channel));
    }
}

} // namespace

TEST_CASE("the far storage patch supplies a room ring at its own location" * doctest::test_suite("map_window_oracle")) {
    compare_map("fixtures/map/window-oracle/fine-ring.json", "shore",
                {"fine-ring", 0, scope_for(.25F, -.9F, 82, -.1F, scene_channels::water)});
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

TEST_CASE("a saved map can be replayed from outside the fixture tree" *
          doctest::test_suite("map_window_oracle_replay")) {
    const auto file = map_trace::environment("KE_MAP_WINDOW_ORACLE_FILE");
    REQUIRE(file);
    compare_map(file.value_or(""), "river", {"saved-map", 0, scope_for(10, 30, 191.5F, 34, scene_channels::terrain)});
}

TEST_CASE("generated map windows equal the whole map at patch boundaries" *
          doctest::test_suite("map_window_oracle_seeds")) {
    const auto first = number_from_environment("KE_MAP_WINDOW_ORACLE_FIRST_SEED", 0);
    const auto count =
        number_from_environment("KE_MAP_WINDOW_ORACLE_SEEDS", static_cast<std::uint32_t>(map_kind::count));
    REQUIRE(count > 0);
    REQUIRE(count - 1 <= std::numeric_limits<std::uint32_t>::max() - first);
    constexpr auto kinds = static_cast<std::uint32_t>(map_kind::count);
    const auto selector = map_trace::environment("KE_MAP_WINDOW_ORACLE_KIND");
    std::array<sweep_counts, kinds> all_counts;
    const auto start = std::chrono::steady_clock::now();
    for (std::uint32_t i = 0; i < count; ++i) {
        const auto seed = first + i;
        const auto generated = make_map(seed);
        if (!selector || *selector == kind_name(generated.kind))
            check_seed(seed, generated, all_counts[static_cast<std::size_t>(generated.kind)], start);
    }
    std::size_t tested = 0;
    for (std::uint32_t i = 0; i < kinds; ++i) {
        const auto& counts = all_counts[i];
        tested += counts.maps;
        MESSAGE(kind_name(static_cast<map_kind>(i))
                << " maps=" << counts.maps << " windows=" << counts.windows << " equal=" << counts.equal
                << " narrow-limit=" << counts.limited << " rim-only=" << counts.rim_only
                << " known=" << counts.calibration_differences);
        CHECK_MESSAGE(counts.limited == 0, counts.first_limit);
        if (!allow_rim_only())
            CHECK_MESSAGE(counts.rim_only == 0, counts.first_rim_only);
        else if (counts.rim_only != 0)
            MESSAGE(counts.first_rim_only);
        CHECK_MESSAGE(counts.first_difference.empty(), "first difference at map "
                                                           << counts.first_difference_map
                                                           << " seconds=" << counts.first_difference_time.count() << " "
                                                           << counts.first_difference);
    }
    CHECK(tested > 0);
}
