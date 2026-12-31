#include "map_folder_checks.hpp"

#include "worlddata/map/folder_numbers.hpp"
#include "worlddata/map/folder_squares.hpp"
#include "worlddata/map/folder_writing.hpp"
#include "worlddata/map/map_folder.hpp"

#include <doctest/doctest.h>

#include <cstddef>
#include <cstdint>
#include <filesystem>
#include <set>
#include <span>
#include <string>
#include <string_view>
#include <variant>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;

/// The files of a public map, each of which one test has to write.
class wanted_files {
  public:
    explicit wanted_files(std::string_view map) : folder_(std::filesystem::path("fixtures/map/format-10") / map) {
        for (const auto& entry : std::filesystem::recursive_directory_iterator(folder_))
            if (entry.is_regular_file())
                left_.insert(std::filesystem::relative(entry.path(), folder_).generic_string());
    }

    void check(const folder_file& file, const std::string& text) {
        const auto name = folder_path(file).value_or("");
        CAPTURE(name);
        REQUIRE(left_.erase(name) == 1);
        CHECK(text == read_bytes(folder_ / name));
    }
    [[nodiscard]] const std::set<std::string, std::less<>>& left() const noexcept { return left_; }

  private:
    std::filesystem::path folder_;
    std::set<std::string, std::less<>> left_;
};

} // namespace

TEST_SUITE_BEGIN("map_folder_writing");

TEST_CASE("what a reader takes from a file is written with the same bytes") {
    for (const std::string_view name : {"cave", "river", "rooms", "shore", "stacked", "yard"}) {
        CAPTURE(name);
        wanted_files files(name);
        const opened folder("fixtures/map/format-10/" + std::string(name));
        const auto& map = folder.map();
        const auto& start = map.start();
        const std::string_view id = start.map_id;
        folder_budget budget;
        files.check({folder_kind::world}, write_start(start, budget));
        files.check({folder_kind::settings},
                    indented_form(canonical_line(
                        read_bytes(std::filesystem::path("fixtures/map/format-10") / name / "map.json"))));
        if (start.models)
            files.check({folder_kind::models}, write_models(id, given(map.models(budget)).models, budget));
        for (const auto& ids : start.ids)
            files.check({folder_kind::ids, {}, ids.n}, write_ids(ids.n, id, given(map.ids(ids.n, budget)).ids, budget));
        for (const auto& numbers : start.numbers) {
            const folder_file file{folder_kind::numbers, {}, numbers.n};
            const auto page = map.numbers_with(std::int64_t{numbers.n} * page_numbers + 1, budget);
            files.check(file, write_numbers(file, id, given(page).numbers, budget));
        }
        for (const auto& region : start.regions) {
            if (region.reach) {
                const auto answer = map.reach(region.place, budget);
                const auto& page = given(answer);
                files.check({folder_kind::reach, region.place},
                            write_reach(region.place, id, page.things, page.names, page.plants, page.backs, budget));
            }
            if (region.places)
                files.check({folder_kind::places, region.place},
                            write_places(region.place, id, given(map.places(region.place, budget)).places, budget));
            if (region.region)
                files.check({folder_kind::region, region.place},
                            write_region(region.place, id, given(map.region(region.place, budget)), budget));
        }
        folder_squares squares(map, budget);
        const square_window everything{{-32768, -32768}, {32767, 32767}};
        REQUIRE_FALSE(squares.load(everything).has_value());
        REQUIRE_FALSE(squares.load_plants(everything, 0).has_value());
        for (const auto& square : squares.all()) {
            if (square->things) {
                square_rows rows;
                for (std::size_t list = 0; list < rows.things.size(); ++list) {
                    const auto of = square->things->of(static_cast<thing_list>(list));
                    rows.things[list].assign(of.begin(), of.end());
                }
                files.check({folder_kind::things, square->place},
                            write_things(square->place, id, square->things->mark, rows, budget));
            }
            if (square->ground)
                files.check({folder_kind::ground, square->place},
                            write_ground(square->place, id, square->ground->patches, budget));
        }
        for (const auto& region : start.regions)
            if (const auto* read = squares.region(region.place))
                for (const auto& plants : read->plants)
                    for (const auto& layer : map.settings().layers())
                        if (layer.number == plants.layer)
                            files.check({folder_kind::plants, region.place, layer.number},
                                        write_plants(region.place, id, layer, plants.piece.chunks, budget));
        CHECK(files.left().empty());
    }
}

TEST_CASE("a mark stands at the end of the head, and only when there is one") {
    const square_rows nothing;
    folder_budget budget;
    CHECK(write_things({3, -4}, "\"e\"", 0, nothing, budget) ==
          "{\"formatVersion\":10,\"map\":\"e\",\"piece\":\"things\",\"x\":3,\"z\":-4}\n\n{\"end\":true}\n");
    CHECK(write_things({0, 0}, "\"e\"", 5, nothing, budget) ==
          "{\"formatVersion\":10,\"map\":\"e\",\"piece\":\"things\",\"x\":0,\"z\":0,\"mark\":5}\n\n{\"end\":true}\n");
}

TEST_CASE("a spawn is written in binary32 and a marker in binary64") {
    folder_budget budget;
    const double tenth = 0.1F;
    const place_entry::point at{tenth, std::nullopt, tenth};
    const auto row = [&](place_kind kind, std::optional<std::string_view> archetype) {
        const place_entry place{{0, 0}, kind, true, "\"p\"", "\"\"", "\"\"", archetype, at};
        const auto text = write_places({0, 0}, "\"e\"", std::span(&place, 1), budget);
        const auto start = text.find("[\"");
        return text.substr(start, text.find('\n', start) - start);
    };
    CHECK(row(place_kind::spawn, "\"rat\"") == R"(["spawn","p","","","rat",true,0.1,null,0.1,0,0])");
    CHECK(row(place_kind::player_spawn, std::nullopt) == R"(["playerSpawn","p","","",null,true,0.1,null,0.1,0,0])");
    CHECK(row(place_kind::marker, std::nullopt) ==
          R"(["marker","p","","",null,true,0.10000000149011612,null,0.10000000149011612,0,0])");
}

TEST_CASE("no file and no row is written over its limit") {
    folder_budget budget;
    const auto refusal = [](const auto& write) {
        folder_failure failure{};
        try {
            static_cast<void>(write());
            FAIL_CHECK("nothing was refused");
        } catch (const folder_refused& refused) {
            failure = refused.detail;
        }
        CHECK(failure.fault == folder_fault::over_limit);
        return failure;
    };
    // Rows of plants have a limit only as a whole file.
    const settings_layer layer{3, "\"moss\"", {}, 0, 0, 0};
    const auto limit = folder_limit(folder_kind::plants);
    const auto plants = [&](std::size_t bytes) {
        const std::string density(bytes, 'A');
        const plant_row chunk{0, 0, density, {}};
        return write_plants({1, 2}, "\"e\"", layer, std::span(&chunk, 1), budget);
    };
    const auto bare = plants(0).size();
    CHECK(plants(limit - bare).size() == limit);
    const auto failure = refusal([&] { return plants(limit - bare + 1); });
    CHECK(failure.found_bytes == limit + 1);
    CHECK(failure.file == folder_file{folder_kind::plants, {1, 2}, 3});

    const auto ground = [&](std::size_t bytes) {
        const std::string patch(bytes, 'p');
        const std::string_view row(patch);
        return write_ground({0, 0}, "\"e\"", std::span(&row, 1), budget);
    };
    CHECK(ground(1'048'576).size() > 1'048'576);
    CHECK(refusal([&] { return ground(1'048'577); }).file == folder_file{folder_kind::ground, {0, 0}});
    const auto water = [&](std::size_t bytes) {
        const std::string body(bytes, 'w');
        square_rows rows;
        rows.things[static_cast<std::size_t>(thing_list::water)].push_back(body);
        return write_things({0, 0}, "\"e\"", 0, rows, budget);
    };
    CHECK(water(65'536).size() > 65'536);
    CHECK(refusal([&] { return water(65'537); }).found_bytes == 65'537);
}

TEST_SUITE_END();
