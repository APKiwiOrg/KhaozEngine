#include "map_folder_checks.hpp"

#include "worlddata/json/token_reader.hpp"
#include "worlddata/map/folder_numbers.hpp"
#include "worlddata/map/folder_squares.hpp"
#include "worlddata/map/map_folder.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <filesystem>
#include <limits>
#include <map>
#include <memory>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <utility>
#include <variant>
#include <vector>

namespace {

using namespace khaoz::worlddata;
using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;

/// An open map with the squares that a test has asked for.
class loaded_map {
  public:
    explicit loaded_map(const std::string& directory) : opened_(map_folder::open(directory, budget_)) {
        const auto* found = std::get_if<map_folder>(&opened_);
        if (found == nullptr)
            throw std::runtime_error(describe(std::get<folder_failure>(opened_)));
        squares_ = std::make_unique<folder_squares>(*found, budget_);
    }

    folder_squares* operator->() noexcept { return squares_.get(); }
    [[nodiscard]] const map_folder& map() const { return std::get<map_folder>(opened_); }
    [[nodiscard]] const folder_budget& budget() const noexcept { return budget_; }
    [[nodiscard]] std::vector<place> read() const {
        std::vector<place> places;
        for (const auto& square : squares_->all())
            places.emplace_back(square->place.x, square->place.z);
        return places;
    }

  private:
    folder_budget budget_;
    folder_answer<map_folder> opened_;
    std::unique_ptr<folder_squares> squares_;
};

constexpr square_window everything{{-32768, -32768}, {32767, 32767}};

std::string public_map(std::string_view name) { return "fixtures/map/format-10/" + std::string(name); }

/// Visits every value inside a canonical value, however deep it stands.
template <typename Visit> void each_value(std::string_view text, const Visit& visit) {
    visit(text);
    if (text.starts_with('{')) {
        const canonical_object object(text);
        for (const auto& member : object.members())
            each_value(member.value, visit);
    } else if (text.starts_with('[')) {
        for (const auto item : canonical_items(text))
            each_value(item, visit);
    }
}

folder_failure failure_of(const std::optional<folder_failure>& answer) {
    if (!answer)
        throw std::runtime_error("nothing was refused");
    return *answer;
}

} // namespace

TEST_SUITE_BEGIN("map_folder_squares");

TEST_CASE("every row of the public maps is read as it stands") {
    for (const auto& name : public_maps()) {
        CAPTURE(name);
        const map_files files(name);
        loaded_map map(public_map(name));
        CHECK_FALSE(map->load(everything).has_value());
        CHECK_FALSE(map->load_plants(everything, 0).has_value());
        CHECK(map.budget().used() == map.map().retained_bytes() + map->retained_bytes());
        std::size_t found = 0;
        for (const auto& [at, rows] : files.squares) {
            const square_place here{at.first, at.second};
            REQUIRE(map->state(here) == square_state::loaded);
            ++found;
            const auto* square = map->find(here);
            REQUIRE(square != nullptr);
            for (std::size_t list = 0; list < thing_list_names.size(); ++list) {
                const auto kind = static_cast<thing_list>(list);
                CHECK(std::ranges::equal(
                    square->things ? square->things->of(kind) : std::span<const std::string_view>(), rows.of(kind)));
            }
            CHECK(std::ranges::equal(square->ground ? square->ground->patches : std::vector<std::string_view>(),
                                     rows.patches));
        }
        CHECK(found == static_cast<std::size_t>(std::ranges::count(map->all(), square_state::loaded,
                                                                   [](const auto& square) { return square->state; })));
        std::size_t chunks = 0;
        for (const auto& [at, rows] : files.squares)
            for (const auto& chunk : rows.chunks) {
                const auto* region = map->region(region_of({at.first, at.second}));
                REQUIRE(region != nullptr);
                const auto plants = std::ranges::find(region->plants, chunk.layer, &loaded_region::layer_plants::layer);
                REQUIRE(plants != region->plants.end());
                chunks +=
                    static_cast<std::size_t>(std::ranges::count_if(plants->piece->chunks, [&](const plant_row& row) {
                        return row.x == chunk.x && row.z == chunk.z && row.sha256 == chunk.density;
                    }));
            }
        std::size_t written = 0;
        for (const auto& [at, rows] : files.squares)
            written += rows.chunks.size();
        CHECK(chunks == written);
    }
}

TEST_CASE("a window reads what reaches into it and where its names stand") {
    loaded_map shore(public_map("shore"));
    CHECK(shore->state({0, 0}) == square_state::not_loaded);
    CHECK_FALSE(shore->load(square_window{{0, 0}, {0, 0}}).has_value());
    // The river comes from the north west and a room from the north, and the ground of all three ends in this corner.
    CHECK(shore.read() == std::vector<place>{{-1, -1}, {0, -1}, {-1, 0}, {0, 0}});

    // Names that the squares of the owners use are read too.
    const map_copy copy("yard");
    // Without the floor that a search finds from there, nothing leads to the square in the north west.
    const auto page = copy.read("pages/r_0_0.reach.jsonl");
    const auto first = page.find(R"(["in",0,0,"patch","ledge")"), behind = page.find(R"(["in",0,0,"patch","prefab)");
    REQUIRE(first < behind);
    copy.save("pages/r_0_0.reach.jsonl", page.substr(0, first) + page.substr(behind));
    loaded_map before(copy.place());
    CHECK_FALSE(before->load(square_window{{0, 0}, {0, 0}}).has_value());
    CHECK(before.read() == std::vector<place>{{0, -4}, {0, -1}, {0, 0}});
    CHECK(before->state({-1, -1}) == square_state::not_loaded);
    CHECK(before->find({-1, -1}) == nullptr);
    copy.edit("pages/r_0_-1.reach.jsonl", {"{\"end\"", "[\"ref\",0,-1,\"placement\",\"post\",-1,-1]\n{\"end\""});
    loaded_map after(copy.place());
    CHECK_FALSE(after->load(square_window{{0, 0}, {0, 0}}).has_value());
    CHECK(after.read() == std::vector<place>{{0, -4}, {-1, -1}, {0, -1}, {0, 0}});
}

TEST_CASE("a window reads the plants of a chunk that begins in the next region") {
    const auto plants_read = [](const square_window& window, float reach) {
        loaded_map map(public_map("yard"));
        CHECK_FALSE(map->load_plants(window, reach).has_value());
        const auto* region = map->region({-1, -1});
        return region != nullptr && region->plants.size() == 1;
    };
    // The chunk begins 4 m before the corner of the four regions, and one chunk is 8 m wide.
    CHECK(plants_read({{-1, -1}, {-1, -1}}, 0));
    CHECK(plants_read({{0, 0}, {0, 0}}, 0));
    CHECK_FALSE(plants_read({{1, 0}, {1, 0}}, 0));
    CHECK_FALSE(plants_read({{1, 0}, {1, 0}}, 55));
    CHECK(plants_read({{1, 0}, {1, 0}}, 57));
}

TEST_CASE("a window or a reach that makes no sense is refused, never answered with nothing") {
    loaded_map map(public_map("yard"));
    const auto fault = [](const std::optional<folder_failure>& answer) { return failure_of(answer).fault; };
    constexpr square_window here{{-1, -1}, {0, 0}};
    for (const square_window turned : {square_window{{0, -1}, {-1, 0}}, {{-1, 0}, {0, -1}}}) {
        CHECK(fault(map->load(turned)) == folder_fault::out_of_range);
        CHECK(fault(map->load_plants(turned, 0)) == folder_fault::out_of_range);
    }
    for (const float reach : {-0.5F, -std::numeric_limits<float>::infinity(), std::numeric_limits<float>::quiet_NaN()})
        CHECK(fault(map->load_plants(here, reach)) == folder_fault::out_of_range);
    CHECK(map->all().empty());
    CHECK_FALSE(map->load_plants(here, std::numeric_limits<float>::infinity()).has_value());
}

TEST_CASE("a square is empty only when somebody has looked") {
    const map_copy copy("yard");
    // A square that lost everything keeps its files, which hold no row.
    copy.save("pieces/s_0_0.things.jsonl",
              "{\"formatVersion\":10,\"map\":\"yard\",\"piece\":\"things\",\"x\":0,\"z\":0,"
              "\"mark\":7}\n\n{\"end\":true}\n");
    loaded_map map(copy.place());
    // The start page is read, so a region that it does not name is known.
    CHECK(map->state({40, 40}) == square_state::empty);
    CHECK(map->state({0, -1}) == square_state::not_loaded);
    CHECK_FALSE(map->load(square_place{0, -1}).has_value());
    CHECK(map->state({0, -1}) == square_state::loaded);
    CHECK(map->state({0, -4}) == square_state::not_loaded);
    CHECK(map->state({1, -1}) == square_state::empty);
    CHECK_FALSE(map->load(square_place{1, -1}).has_value());
    CHECK(map->state({1, -1}) == square_state::empty);
    CHECK_FALSE(map->load(square_place{0, 0}).has_value());
    const auto* bare = map->find({0, 0});
    REQUIRE(bare != nullptr);
    const auto* things = bare->things.get();
    REQUIRE(things != nullptr);
    CHECK(things->mark == 7);
    CHECK(things->rows.empty());
}

TEST_CASE("a damaged square stays apart from its neighbours") {
    const map_copy copy("yard");
    copy.write({"pieces/s_-1_-1.ground.jsonl", "{}"});
    loaded_map map(copy.place());
    const auto failure = failure_of(map->load(square_window{{-1, -4}, {0, 0}}));
    CHECK(failure.fault == folder_fault::wrong_length);
    CHECK(failure.file == folder_file{folder_kind::ground, {-1, -1}});
    CHECK(map->state({-1, -1}) == square_state::damaged);
    CHECK(map->state({0, -1}) == square_state::loaded);
    const auto* square = map->find({-1, -1});
    REQUIRE(square != nullptr);
    // The other file of the square is right, but a square is there as a whole or not at all.
    CHECK_FALSE(square->things.has_value());
    CHECK_FALSE(square->ground.has_value());
    CHECK(failure_of(square->damage).fault == folder_fault::wrong_length);
    // Asking again gives the same answer.
    CHECK(failure_of(map->load(square_place{-1, -1})).fault == folder_fault::wrong_length);

    // Without its page nobody knows what a region holds.
    std::filesystem::remove(copy.path("pages/r_0_-1.region.jsonl"));
    loaded_map blind(copy.place());
    CHECK(failure_of(blind->load(square_place{0, -1})).fault == folder_fault::missing);
    CHECK(blind->state({0, -1}) == square_state::damaged);
    CHECK(blind->state({7, -8}) == square_state::damaged);
    CHECK(blind->state({0, 0}) == square_state::not_loaded);
}

TEST_CASE("a save since the opening ends the load and leaves no damaged square") {
    const map_copy copy("yard");
    loaded_map with_page(copy.place()), without_page(copy.place());
    CHECK_FALSE(with_page->load(square_place{0, -4}).has_value());
    copy.write({"pieces/s_-1_-1.ground.jsonl", "{}"});
    CHECK(failure_of(with_page->load(square_place{-1, -1})).fault == folder_fault::wrong_length);

    copy.edit("pieces/s_0_-1.things.jsonl", {"\"tower\"", "\"spire\""});
    for (auto* map : {&with_page, &without_page}) {
        const auto used = map->budget().used();
        CHECK(failure_of((*map)->load(square_place{0, -1})).fault == folder_fault::newer_revision);
        CHECK((*map)->state({0, -1}) == square_state::not_loaded);
        CHECK((*map)->find({0, -1}) == nullptr);
        CHECK(map->budget().used() == used);
    }
    // The damage of an old map is nothing that a window should answer with.
    CHECK(failure_of(with_page->load(square_window{{-1, -1}, {0, -1}})).fault == folder_fault::newer_revision);
    loaded_map again(copy.place());
    CHECK_FALSE(again->load(square_place{0, -1}).has_value());
    CHECK(again->state({0, -1}) == square_state::loaded);
}

TEST_CASE("a damaged square never makes a number of a healthy one wrong") {
    const map_copy copy("yard");
    // The post was made in the square beside its own, and nothing else of that region reaches this one.
    const auto reach = copy.read("pages/r_-1_-1.reach.jsonl");
    const auto start = reach.find("[\"in\"");
    copy.edit("pages/r_-1_-1.reach.jsonl", {std::string_view(reach).substr(start, reach.find("{\"end\"") - start), ""});
    copy.edit("pieces/s_0_-1.things.jsonl", {"\"z\":-1}\n", "\"z\":-1,\"mark\":3}\n"});
    const auto number = std::to_string(number_of({{0, -1}, 3}).value_or(0));
    copy.edit("pieces/s_-1_-1.things.jsonl", {"\"numericId\":\"117\"", "\"numericId\":\"" + number + "\""});
    constexpr square_window healthy{{-1, -1}, {-1, -1}};
    CHECK_FALSE(loaded_map(copy.place())->load(everything).has_value());

    const auto check = [&](folder_fault fault) {
        loaded_map map(copy.place());
        CHECK(failure_of(map->load(square_place{0, -1})).fault == fault);
        CHECK(map->state({0, -1}) == square_state::damaged);
        CHECK_FALSE(map->load(healthy).has_value());
        CHECK(map->state({-1, -1}) == square_state::loaded);
    };
    copy.write({"pieces/s_0_-1.ground.jsonl", "{}"});
    check(folder_fault::wrong_length);
    std::filesystem::remove(copy.path("pages/r_0_-1.region.jsonl"));
    check(folder_fault::missing);
}

TEST_CASE("a transfer only keeps its number, wherever its building is") {
    const map_files yard("yard");
    const row_form form{canonical_object(yard.settings_line)};
    // The square holds the buildings a, b, bath and tower, and canopy, which is removed.
    struct moved {
        std::string_view building;
        std::int64_t number;
    };
    constexpr std::array<moved, 6> rows{
        {{"a", 201}, {"a", 202}, {"aa", 203}, {"canopy", 204}, {"tower", 205}, {"zoo", 206}}};
    auto text = read_bytes(yard.folder / "pieces/s_0_-1.things.jsonl");
    const auto line = [](const moved& row) {
        const auto number = std::to_string(row.number);
        return R"({"transfer":{"instanceId":")" + std::string(row.building) +
               R"(","binding":{"child":{"kind":"Placement","key":")" + number + R"("},"worldId":"moved)" + number +
               R"(","numericId":")" + number + "\",\"removed\":false}}}\n\n";
    };
    // The rows of the file for b and bath stand between aa and canopy.
    std::string before, after;
    for (const auto& row : rows)
        (row.building < "b" ? before : after).append(line(row));
    const auto first = text.find("{\"transfer\"");
    const auto behind = text.find("\n\n", text.rfind("{\"transfer\"")) + 2;
    text.insert(behind, after).insert(first, before);

    folder_bytes file;
    const auto bytes = std::as_bytes(std::span(text));
    file.bytes.assign(bytes.begin(), bytes.end());
    folder_budget budget;
    const auto piece = read_things_piece(std::move(file), {0, -1}, "\"yard\"", form, budget);
    for (const auto& row : rows) {
        CAPTURE(row.number);
        const auto held = std::ranges::find(piece.numbers, row.number, &held_number::number);
        REQUIRE(held != piece.numbers.end());
        CHECK(held->kept);
    }
}

TEST_CASE("every row of a piece has one form, and another one is refused at its line") {
    using enum folder_fault;
    struct change_row {
        std::string_view file;
        text_change change;
        folder_fault fault;
        std::uint64_t line;
        std::string_view map = "yard";
    };
    constexpr std::string_view post = "pieces/s_-1_-1.things.jsonl";
    constexpr std::string_view things = "pieces/s_0_-1.things.jsonl";
    constexpr std::string_view ground = "pieces/s_-1_-1.ground.jsonl";
    constexpr std::string_view plants = "pieces/r_-1_-1.p1.plants.jsonl";
    constexpr std::string_view shore = "pieces/s_0_0.things.jsonl";
    constexpr std::array<change_row, 43> rows{{
        // The page names the bytes, and the head says that they are not of this map or not of this place.
        {things, {"\"map\":\"yard\"", "\"map\":\"farm\""}, other_map, 1},
        {ground, {"\"map\":\"yard\"", "\"map\":\"farm\""}, other_map, 1},
        {plants, {"\"map\":\"yard\"", "\"map\":\"farm\""}, other_map, 1},
        {things, {"Version\":10", "Version\":11"}, other_version, 1},
        {ground, {"Version\":10", "Version\":11"}, other_version, 1},
        {things, {"\"x\":0,\"z\":-1}", "\"x\":1,\"z\":-1}"}, other_owner, 1},
        {ground, {"\"x\":-1,\"z\":-1}", "\"x\":-1,\"z\":0}"}, other_owner, 1},
        {ground, {"\"piece\":\"ground\"", "\"piece\":\"things\""}, other_owner, 1},
        {post, {",\"z\":-1}\n", ",\"z\":-1,\"mark\":0}\n"}, malformed, 1},
        {post, {",\"z\":-1}\n", ",\"z\":-1,\"mark\":1048576}\n"}, malformed, 1},
        // Between two rows stands one empty line.
        {post, {"\n\n{\"placement\"", "\n{\"placement\""}, malformed, 3},
        {post, {"\n\n{\"placement\"", "\n\n\n{\"placement\""}, malformed, 5},
        {post, {"{\"area\"", "{\"region\""}, malformed, 3},
        {post, {"{\"area\":{", "{\"area\":{},\"area\":{"}, malformed, 3},
        // Values are the ones that the types of format 9 write.
        {post, {"\"kind\":\"item\"", "\"sort\":\"item\""}, malformed, 5},
        {post, {"\"x\":-2,\"z\":-2", "\"z\":-2,\"x\":-2"}, malformed, 5},
        {post, {"\"x\":-2,\"z\":-2", "\"x\":-2,\"x\":-2,\"z\":-2"}, malformed, 5},
        {post, {"\"yaw\":0,", ""}, malformed, 5},
        {post, {"\"id\":\"post\",", ""}, malformed, 5},
        {post, {"\"numericId\":\"117\"", "\"numericId\":\"0\""}, malformed, 5},
        {post, {"\"yaw\":0,", "\"yaw\":0.1000000001,"}, malformed, 5},
        {post, {"\"yaw\":0,", "\"yaw\":0,\"color\":1,"}, malformed, 5},
        {post, {"\"tags\":[]", "\"tags\":null"}, malformed, 3},
        {post, {"\"order\":1", "\"order\":\"1\""}, malformed, 3},
        {post, {"\"radius\":4", "\"radius\":4,\"depth\":1"}, malformed, 3},
        {post, {"\"presencePolicy\":\"LegacyTileWorld\"", "\"presencePolicy\":\"Legacy\""}, malformed, 7},
        {post,
         {"\"domainTags\":[\"porch\"]}}}", "\"domainTags\":[\"porch\"]},\"semanticSha256\":"
                                           "\"4a987a8da194112f224b7bc95d760fc26e03d397537383cbde87dfd3eb69acd7\"}}"},
         malformed,
         7},
        {things, {"\"castShadows\":false", "\"castShadows\":0"}, malformed, 0},
        // One in the middle of a list whose others are right.
        {things, {"\"radius\":6", "\"radius\":\"6\""}, malformed, 147},
        {things, {"\"heightMode\":\"Support\"", "\"heightMode\":\"Sky\""}, malformed, 0},
        {things, {"{\"spawn\":{\"id\":\"rat\"", "{\"spawn\":{\"name\":\"rat\""}, malformed, 0},
        {shore, {"{\"plantMask\":{\"layer\":1", "{\"plantMask\":{\"layer\":3"}, malformed, 15, "shore"},
        {shore, {"{\"plantOwner\":{\"layer\":1", "{\"plantOwner\":{\"layer\":-1"}, out_of_range, 11, "shore"},
        // The bytes of a patch are those of its codec.
        {ground, {"\"cellMinX\":", "\"cellMinX\": "}, malformed, 3},
        {ground, {"\"width\":", "\"width\":1"}, malformed, 3},
        {ground, {"\"edgeSubdivisions\":[]", "\"edgeSubdivisions\":null"}, malformed, 3},
        {ground, {"{\"patch\"", "{\"tile\""}, malformed, 3},
        // A chunk is 1,024 bytes, and it belongs to the layer and the region of its file.
        {plants, {"\"layer\":1", "\"layer\":2"}, other_owner, 1},
        {plants, {"\"id\":\"moss\"", "\"id\":\"fern\""}, other_owner, 1},
        {plants, {"\"density\":\"", "\"density\":\"AAAA"}, malformed, 3},
        {plants, {"==\"", "=\""}, malformed, 3},
        {plants, {"\"x\":0,\"z\":0", "\"z\":0,\"x\":0"}, malformed, 3},
        {plants, {"\"x\":0,\"z\":0", "\"x\":9,\"z\":0"}, other_owner, 3},
    }};
    std::map<std::string_view, map_copy> copies;
    for (const auto& row : rows) {
        CAPTURE(row.file);
        CAPTURE(row.change.to);
        const auto& copy = copies.try_emplace(row.map, row.map).first->second;
        copy.with(row.file, row.change, [&] {
            loaded_map map(copy.place());
            const auto squares = map->load(everything);
            const auto answer = squares ? squares : map->load_plants(everything, 0);
            CHECK(answer.has_value());
            const auto failure = answer.value_or(folder_failure{});
            CHECK(failure.fault == row.fault);
            CHECK(folder_path(failure.file).value_or("") == row.file);
            if (row.line != 0)
                CHECK(failure.line == row.line);
        });
    }
}

TEST_CASE("rows of a list stand once and in order") {
    const map_files yard("yard");
    const row_form form{canonical_object(yard.settings_line)};
    const auto things = [&](folder_bytes file, folder_budget& budget) {
        static_cast<void>(read_things_piece(std::move(file), {0, -1}, "\"yard\"", form, budget));
    };
    const auto ground = [](folder_bytes file, folder_budget& budget) {
        static_cast<void>(read_ground_piece(std::move(file), {0, -1}, "\"yard\"", budget));
    };
    const auto plants = [](folder_bytes file, folder_budget& budget) {
        const settings_layer moss{1, "\"moss\"", {}, 0, 0, 0};
        static_cast<void>(read_plants_piece(std::move(file), {-1, -1}, "\"yard\"", moss, budget));
    };
    const auto check = [&](std::string_view name, const auto& read) {
        const auto text = read_bytes(yard.folder / "pieces" / name);
        const auto good = split(text, '\n');
        // The line of the first wrong row, or nothing when the piece is right.
        const auto wrong_line = [&](const std::vector<std::string_view>& lines) -> std::optional<std::uint64_t> {
            folder_bytes file;
            for (const auto line : lines) {
                const auto more = std::string(line) + (line == lines.back() ? "\n" : "\n\n");
                const auto bytes = std::as_bytes(std::span(more));
                file.bytes.insert(file.bytes.end(), bytes.begin(), bytes.end());
            }
            folder_budget budget;
            try {
                read(std::move(file), budget);
            } catch (const folder_refused& refused) {
                CHECK(refused.detail.fault == folder_fault::malformed);
                return refused.detail.line;
            }
            return std::nullopt;
        };
        CHECK_FALSE(wrong_line(good).has_value());
        for (std::size_t at = 1; at + 1 < good.size(); ++at) {
            CAPTURE(good[at]);
            const std::uint64_t after = 2 * at + 3;
            auto twice = good;
            twice.insert(twice.begin() + static_cast<std::ptrdiff_t>(at), good[at]);
            CHECK(wrong_line(twice) == after);
            if (at + 2 < good.size()) {
                auto turned = good;
                std::swap(turned[at], turned[at + 1]);
                CHECK(wrong_line(turned) == after);
            }
        }
    };
    check("s_0_-1.things.jsonl", things);
    check("s_0_-1.ground.jsonl", ground);
    check("r_-1_-1.p1.plants.jsonl", plants);
}

TEST_CASE("a row over its own limit is refused in a file below the limit") {
    const map_copy copy("yard");
    const auto water = std::string(R"({"water":{"id":")") + std::string(65'536, 'w') + "\"}}\n\n";
    copy.edit("pieces/s_0_0.things.jsonl", {"{\"end\"", water + "{\"end\""});
    loaded_map map(copy.place());
    const auto failure = failure_of(map->load(square_place{0, 0}));
    CHECK(failure.fault == folder_fault::over_limit);
    CHECK(failure.line == 5);

    const map_copy other("yard");
    const auto patch = std::string(R"({"patch":{"key":")") + std::string(1'048'576, 'p') + "\"}}\n\n";
    other.edit("pieces/s_-1_-1.ground.jsonl", {"{\"end\"", patch + "{\"end\""});
    loaded_map ground(other.place());
    CHECK(failure_of(ground->load(square_place{-1, -1})).fault == folder_fault::over_limit);
}

TEST_CASE("a square that comes alone is checked against the numbers of those before it") {
    constexpr std::string_view post = "pieces/s_-1_-1.things.jsonl";
    const auto check = [&](std::int64_t number, std::initializer_list<square_place> squares) {
        CAPTURE(number);
        const map_copy copy("yard");
        copy.edit(post, {"\"numericId\":\"117\"", "\"numericId\":\"" + std::to_string(number) + "\""});
        loaded_map map(copy.place());
        for (const auto square : squares) {
            CHECK_FALSE(map->check_numbers().has_value());
            CHECK_FALSE(map->load(square).has_value());
        }
        // What is refused once is refused each time.
        for (int again = 0; again < 2; ++again) {
            const auto failure = failure_of(map->check_numbers());
            CHECK(failure.fault == folder_fault::number_refused);
            CHECK(failure.number == number);
        }
    };
    // Another object has it.
    check(116, {{-1, -1}, {0, -1}});
    check(116, {{0, -1}, {-1, -1}});
    // The square that should have given it has given none, which only its own file says.
    check(number_of({{0, -1}, 1}).value_or(0), {{-1, -1}, {0, -1}});
    // That square is not there at all, which the page of its region says with the first square of it.
    check(number_of({{5, 3}, 1}).value_or(0), {{-1, -1}, {0, 0}});

    const map_copy whole("yard");
    loaded_map map(whole.place());
    for (const square_place square : {square_place{-1, -1}, {0, -1}, {0, 0}, {0, -4}}) {
        CHECK_FALSE(map->load(square).has_value());
        CHECK_FALSE(map->check_numbers().has_value());
    }
}

TEST_CASE("a number has one owner and comes from the mark of its square") {
    constexpr std::string_view post = "pieces/s_-1_-1.things.jsonl";
    constexpr std::string_view home = "pieces/s_0_-1.things.jsonl";
    const auto numbered = [&](std::int64_t number) {
        const map_copy copy("yard");
        // Nothing reaches out of another square, so a window here reads one square.
        const auto reach = copy.read("pages/r_-1_-1.reach.jsonl");
        const auto start = reach.find("[\"in\"");
        copy.edit("pages/r_-1_-1.reach.jsonl",
                  {std::string_view(reach).substr(start, reach.find("{\"end\"") - start), ""});
        copy.edit(post, {"\"numericId\":\"117\"", "\"numericId\":\"" + std::to_string(number) + "\""});
        loaded_map map(copy.place());
        const auto alone = map->load(square_window{{-1, -1}, {-1, -1}});
        return std::pair(alone, map->load(everything));
    };
    const auto check = [&](std::int64_t number, bool alone, bool together) {
        CAPTURE(number);
        const auto [first, second] = numbered(number);
        CHECK(first.has_value() == !alone);
        CHECK(second.has_value() == !together);
        if (second) {
            CHECK(second->fault == folder_fault::number_refused);
            CHECK(second->number == number);
        }
    };
    check(100, true, true);
    // Above the old mark, and nothing at all.
    check(118, false, false);
    check(4503599627370495, false, false);
    // Another square has it for something that lives, and for something that is gone.
    check(116, true, false);
    check(114, true, false);
    // The square that made it is read already or known to hold nothing, or that comes only with the whole map.
    check(number_of({{-1, -1}, 1}).value_or(0), false, false);
    check(number_of({{-1, -2}, 1}).value_or(0), false, false);
    check(number_of({{0, -1}, 1}).value_or(0), true, false);
    check(number_of({{500, 500}, 1}).value_or(0), false, false);

    // The same thing twice, name and number alike.
    const map_copy twice("yard");
    twice.edit(post, {"\"id\":\"post\"", "\"id\":\"crate\""});
    twice.edit(post, {"\"numericId\":\"117\"", "\"numericId\":\"116\""});
    const auto doubled = failure_of(loaded_map(twice.place())->load(everything));
    CHECK(doubled.fault == folder_fault::number_refused);
    CHECK(doubled.number == 116);

    const map_copy marked("yard");
    marked.edit(home, {"\"z\":-1}\n", "\"z\":-1,\"mark\":3}\n"});
    const auto number = std::to_string(number_of({{0, -1}, 3}).value_or(0));
    marked.edit(post, {"\"numericId\":\"117\"", "\"numericId\":\"" + number + "\""});
    CHECK_FALSE(loaded_map(marked.place())->load(everything).has_value());
    marked.edit(home, {"\"mark\":3", "\"mark\":2"});
    CHECK(failure_of(loaded_map(marked.place())->load(everything)).fault == folder_fault::number_refused);
}

TEST_CASE("no value inside map.json may be another one") {
    for (const std::string_view name : {"yard", "shore"}) {
        const auto line = canonical_line(read_bytes(public_map(name) + "/map.json"));
        const auto id = std::string(value_of(line, "id"));
        const auto good = [&](std::string_view text) {
            const auto written = indented_form(text);
            const auto bytes = std::as_bytes(std::span(written));
            folder_budget budget;
            try {
                static_cast<void>(folder_settings({{bytes.begin(), bytes.end()}}, id, budget));
            } catch (const folder_refused&) {
                return false;
            } catch (const json::read_error&) {
                return false;
            }
            return true;
        };
        CHECK(good(line));
        std::size_t values = 0;
        each_value(line, [&](std::string_view value) {
            CAPTURE(value);
            const auto at = static_cast<std::size_t>(value.data() - line.data());
            CHECK_FALSE(good(std::string(line).replace(at, value.size(), "[true]")));
            if (value.starts_with('{') && value.size() > 2) {
                // The first member once more, which is a doubled one.
                const canonical_object object(value);
                const auto& member = object.members().front();
                const auto twice = "\"" + std::string(member.name) + "\":" + std::string(member.value) + ",";
                CHECK_FALSE(good(std::string(line).insert(at + 1, twice)));
            }
            ++values;
        });
        CHECK(values > 80);
    }
}

TEST_CASE("the values inside map.json have one form too") {
    const map_copy copy("yard");
    const auto opens = [&](const text_change& change) {
        bool good = false;
        copy.with("map.json", change, [&] {
            folder_budget budget;
            const auto opened = map_folder::open(copy.place(), budget);
            const auto* failure = std::get_if<folder_failure>(&opened);
            CHECK((failure == nullptr || failure->fault == folder_fault::malformed));
            good = failure == nullptr;
        });
        return good;
    };
    CHECK(opens({"assets/manifest", "assets/deep/manifest.json"}));
    // A name may have letters outside ASCII. Its units count, and not the bytes of its UTF-8.
    CHECK(opens({"assets/manifest", "assets/caf\\u00E9/\\uD83C\\uDF33"}));
    CHECK(opens({"\"firstX\": 0", "\"firstX\": -1048576"}));
    CHECK(opens({"\"firstZ\": 0", "\"firstZ\": 1048576"}));
    for (const std::string_view path :
         {"/assets/manifest", "../manifest", "assets/../manifest", "assets//manifest", "assets/manifest/", "", ".",
          "assets\\\\manifest", "C:/manifest", "assets/con", "assets/com\\u00B9"}) {
        CAPTURE(path);
        CHECK_FALSE(opens({"assets/manifest", path}));
    }
    for (const auto& change :
         {text_change{"\"minX\": -8,\n    \"minZ\": -32", "\"minZ\": -32,\n    \"minX\": -8"},
          {"\"minX\": -8,", "\"minX\": -8,\n    \"minX\": -8,"},
          {"\"minX\": -8,", "\"minX\": -8.00000001,"},
          {"\"AuthoredBindingsV2\"", "\"AuthoredBindings\""},
          {"\"presencePolicy\": \"Native\"", "\"presencePolicy\": \"Native\",\n      \"paintPriority\": 0"},
          {"\"role\": \"Ceiling\"", "\"role\": \"Roof\""},
          {"\"kind\": \"Water\"", "\"kind\": \"Lava\""},
          {"\"resolverVersion\": 2", "\"resolverVersion\": 2,\n    \"more\": 1"},
          {"\"expansionVersion\": 1", "\"expansionVersion\": \"1\""},
          {"\"seed\": 23", "\"seed\": 23.5"},
          {"\"firstX\": 0", "\"firstX\": \"0\""},
          {"\"firstX\": 0", "\"firstX\": -1048577"},
          {"\"firstZ\": 0", "\"firstZ\": 1048577"},
          {"\"firstX\": 0,\n        \"firstZ\": 0", "\"firstZ\": 0,\n        \"firstX\": 0"},
          {"\"clearanceRules\": []", "\"clearanceRules\": [],\n        \"chunks\": []"}}) {
        CAPTURE(change.to);
        CHECK_FALSE(opens(change));
    }
    // A floor with a span of its own stands in its square and not here.
    const map_files files("yard");
    const std::string floor(files.squares.at({-1, -1}).of(thing_list::surface).front());
    const auto line = canonical_line(copy.read("map.json"));
    copy.save("map.json", indented_form(changed(line, {"],\"water\"", "," + floor + "],\"water\""})));
    folder_budget budget;
    CHECK(refused(map_folder::open(copy.place(), budget)).fault == folder_fault::malformed);
}

TEST_SUITE_END();
