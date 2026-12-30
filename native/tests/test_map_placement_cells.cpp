#include "map_prefab_inventory_trace.hpp"
#include "worlddata/map/placement_cell_scene.hpp"
#include "worlddata/map/placement_cells.hpp"

#include <doctest/doctest.h>

#include <array>
#include <bit>
#include <charconv>
#include <chrono>
#include <cinttypes>
#include <cstdint>
#include <cstdio>
#include <filesystem>
#include <fstream>
#include <memory>
#include <ostream>
#include <sstream>
#include <string>
#include <string_view>
#include <variant>

namespace {

namespace map = khaoz::worlddata::map;
namespace trace = map_prefab_inventory_trace;

constexpr std::array roles{map::surface_role::support_floor, map::surface_role::ceiling,
                           map::surface_role::paint_override};

template <typename T> T read_number(std::string_view field) {
    T result{};
    const auto parsed = std::from_chars(field.data(), field.data() + field.size(), result);
    REQUIRE(parsed.ec == std::errc{});
    REQUIRE(parsed.ptr == field.data() + field.size());
    return result;
}

std::string refused(const map::refusal& reason) {
    if (reason.reason == map::refusal_reason::geometry_not_representable)
        return "NotRepresentable";
    REQUIRE(reason.reason == map::refusal_reason::value_outside_range);
    return std::string("ValueOutsideRange,").append(reason.field_path().view());
}

std::string row(const std::array<std::string, 6>& field) {
    const auto tile = std::bit_cast<float>(read_number<std::uint32_t>(field[0]));
    const auto x = std::bit_cast<double>(read_number<std::uint64_t>(field[1]));
    const auto z = std::bit_cast<double>(read_number<std::uint64_t>(field[2]));
    const auto y = read_number<std::int64_t>(field[3]);
    const auto key = map::placement_cell_for("props", {x, z}, tile, field[4] == "1");
    if (const auto* error = std::get_if<map::refusal>(&key))
        return refused(*error);
    const auto& cell = std::get<map::placement_cell_key>(key);
    const auto domain = map::placement_cell_domain(tile, cell, y);
    if (const auto* error = std::get_if<map::refusal>(&domain))
        return refused(*error);
    const auto& d = std::get<map::placement_domain>(domain);
    const auto box = map::placement_cell_coverage(cell, tile);
    REQUIRE(std::holds_alternative<map::scene_box>(box));
    const auto b = std::get<map::scene_box>(box);
    std::ostringstream text;
    text << cell.x << ',' << cell.z << ',' << cell.plane << ',' << cell.cohort << ',' << d.anchor.x << ',' << d.anchor.y
         << ',' << d.anchor.z << ',' << std::bit_cast<std::uint32_t>(d.minimum.x) << ','
         << std::bit_cast<std::uint32_t>(d.minimum.z) << ',' << std::bit_cast<std::uint32_t>(d.maximum.x) << ','
         << std::bit_cast<std::uint32_t>(d.maximum.z) << ',' << std::bit_cast<std::uint64_t>(b.min_x) << ','
         << std::bit_cast<std::uint64_t>(b.min_z) << ',' << std::bit_cast<std::uint64_t>(b.max_x) << ','
         << std::bit_cast<std::uint64_t>(b.max_z);
    return text.str();
}

std::string keys(std::span<const map::scene_resource_identity> rows) {
    std::string text;
    for (const auto& key : rows) {
        if (!text.empty())
            text.push_back(',');
        text.append(key.kind).push_back('/');
        text.append(key.id);
    }
    return text;
}

struct captured_map {
    std::unique_ptr<map::open_map> document;
    std::shared_ptr<const map::scene_generation> generation;
};

captured_map capture(std::string_view name) {
    const auto directory = std::filesystem::path("fixtures/map/maps") / name / "tiled";
    auto opened = name == "chain" ? map::open_map::from_file("fixtures/map/placement-cell-chain.json")
                                  : map::open_map::from_folder(directory.generic_string());
    REQUIRE(std::holds_alternative<std::unique_ptr<map::open_map>>(opened));
    auto document = std::get<std::unique_ptr<map::open_map>>(std::move(opened));
    auto assets = map::verify_assets(trace::source(*document->lease().picture().root, name));
    REQUIRE(std::holds_alternative<std::shared_ptr<const map::verified_assets>>(assets));
    auto generation = map::scene_generation::capture(
        *document, std::get<std::shared_ptr<const map::verified_assets>>(std::move(assets)));
    REQUIRE(std::holds_alternative<std::shared_ptr<const map::scene_generation>>(generation));
    return {std::move(document), std::get<std::shared_ptr<const map::scene_generation>>(std::move(generation))};
}

map::scene_scope scene_window(std::string_view name, bool border) {
    map::scene_scope scope{};
    scope.surfaces.roles = roles;
    scope.channels = map::scene_channels::all;
    if (name == "chain")
        scope.draw = {0, -64, 0, 1, 32, 1};
    else if (!border)
        scope.draw = {-8, -64, -8, 16, 32, 12};
    else if (name == "cave")
        scope.draw = {2, -64, 2.5, 6, 32, 3.5};
    else
        scope.draw = {-1, -64, -1, 2, 32, 2};
    scope.surfaces.minimum = {static_cast<float>(scope.draw.min_x), static_cast<float>(scope.draw.min_z)};
    scope.surfaces.maximum = {static_cast<float>(scope.draw.max_x), static_cast<float>(scope.draw.max_z)};
    return scope;
}

std::string acquisition_row(const map::placement_cell_scene_result& answer) {
    constexpr std::array<std::string_view, 10> states{
        "CompleteForScope", "WholeWorldComplete", "Incomplete", "Missing",    "Corrupt", "Stale",
        "CapacityExceeded", "NotRepresentable",   "Invalid",    "OutOfMemory"};
    std::ostringstream text;
    const auto& scene = answer.acquired;
    text << states.at(static_cast<std::size_t>(scene.status)) << '\t' << answer.reacquisitions << '\t';
    if (!scene.scene) {
        text << "-\t-\t-\t-\t-\t";
        if (scene.capacity) {
            const auto& limit = *scene.capacity;
            text << limit.budget().view() << ',' << limit.actual_count() << ',' << limit.limit();
        } else {
            text << '-';
        }
        return text.str();
    }
    const auto view = scene.scene->surface_view();
    text << view.scope.frame.x << ',' << view.scope.frame.z << '\t'
         << std::bit_cast<std::uint32_t>(view.scope.minimum.x) << ','
         << std::bit_cast<std::uint32_t>(view.scope.minimum.z) << ','
         << std::bit_cast<std::uint32_t>(view.scope.maximum.x) << ','
         << std::bit_cast<std::uint32_t>(view.scope.maximum.z) << '\t' << keys(scene.witness.required) << '\t'
         << keys(scene.witness.present) << '\t';
    bool first = true;
    for (const auto& record : view.records) {
        if (!first)
            text << ',';
        first = false;
        text << record.reference.id;
    }
    text << "\t-";
    return text.str();
}

} // namespace

TEST_CASE("canonical placement cells retain the managed half-open boundaries" *
          doctest::test_suite("map_placement_cells")) {
    std::ifstream input("fixtures/map/placement-cell-keys.tsv");
    std::string line;
    REQUIRE(std::getline(input, line));
    std::size_t count = 0;
    while (std::getline(input, line)) {
        std::istringstream columns(line);
        std::array<std::string, 6> fields;
        for (auto& field : fields)
            REQUIRE(std::getline(columns, field, '\t'));
        CAPTURE(count);
        CHECK(row(fields) == fields.back());
        ++count;
    }
    CHECK(count > 0);
}

TEST_CASE("canonical cell acquisition closes the same roof dependencies as the managed reader" *
          doctest::test_suite("map_placement_cells_seeds")) {
    std::ifstream input("fixtures/map/placement-cell-scenes.tsv");
    std::string line;
    REQUIRE(std::getline(input, line));
    std::size_t count = 0;
    while (std::getline(input, line)) {
        const auto fields = trace::columns<7>(line, '\t');
        CAPTURE(fields[0]);
        CAPTURE(fields[1]);
        CAPTURE(fields[4]);
        const auto captured = capture(fields[0]);
        const auto window =
            map::acquire_scene(*captured.document, captured.generation, scene_window(fields[0], fields[1] == "border"));
        REQUIRE(window.scene);
        const map::placement_cell_key key{"props", read_number<std::int32_t>(fields[2]),
                                          read_number<std::int32_t>(fields[3]), 0,
                                          read_number<std::int32_t>(fields[4])};
        auto limits = window.scene->limits();
        if (fields[5] != "-")
            limits.patch_scopes = read_number<std::int32_t>(fields[5]);
        map::scene_acquisition_admission shared(limits);
        const auto cell = map::acquire_placement_cell(*captured.document, *window.scene, key, &shared);
        CHECK(acquisition_row(cell) == fields.back());
        ++count;
    }
    CHECK(count > 0);
}

TEST_CASE("measure canonical placement cell reacquisition" * doctest::test_suite("map_placement_cell_probe")) {
    const auto captured = capture("cave");
    const auto window = map::acquire_scene(*captured.document, captured.generation, scene_window("cave", true));
    REQUIRE(window.scene);
    const auto start = std::chrono::steady_clock::now();
    const auto cell = map::acquire_placement_cell(*captured.document, *window.scene, {"props", 0, 0, 0, 1});
    const auto elapsed =
        std::chrono::duration_cast<std::chrono::microseconds>(std::chrono::steady_clock::now() - start).count();
    REQUIRE(cell.acquired.scene);
    std::printf("reacquisitions=%zu patch_scopes=%d elapsed_us=%" PRId64 "\n", cell.reacquisitions,
                cell.acquired.work.patch_scopes, static_cast<std::int64_t>(elapsed));
}
