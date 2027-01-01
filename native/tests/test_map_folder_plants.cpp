#include "map_both_formats.hpp"
#include "map_folder_copy.hpp"

#include "worlddata/map/filled.hpp"
#include "worlddata/map/folder_plant_chunks.hpp"
#include "worlddata/map/folder_refusal.hpp"
#include "worlddata/map/folder_root.hpp"
#include "worlddata/map/foliage_density_source.hpp"
#include "worlddata/map/scene_acquisition.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <memory>
#include <string>
#include <string_view>
#include <utility>
#include <variant>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;

const foliage::density_source& filled_source(const scene_source& source) {
    const auto* plants = source.foliage_source();
    REQUIRE(plants != nullptr);
    return *plants;
}

} // namespace

TEST_SUITE_BEGIN("map_folder_plants");

TEST_CASE("the root of a map folder keeps the plants that stand on its floors") {
    const auto whole = canonical_line(read_bytes("fixtures/map/maps/yard/whole.json"));
    const auto support = [](std::string_view owner, std::string_view floor) {
        return std::string(R"({"owner":{"scope":"World","kind":"Surface","id":")")
            .append(owner)
            .append(R"("},"support":{"kind":"Surface","surfaceId":")")
            .append(floor)
            .append(R"("}})");
    };
    const auto text = changed(whole, {R"("ownerSupports":[])", R"("ownerSupports":[)" + support("exterior", "ledge") +
                                                                   "," + support("cave-floor", "exterior") + "]"});
    const map_trace::scratch_folder place;
    const both_formats map(text, place.path, models_of("yard"));
    const auto ten = map.ten();
    using row = std::pair<std::string_view, std::string_view>;
    std::array<std::vector<row>, 2> found;
    const std::array<const map_root*, 2> roots{map.nine->root().get(), ten->root().get()};
    for (std::size_t at = 0; at < roots.size(); ++at) {
        const auto* foliage = roots.at(at)->foliage();
        REQUIRE(foliage != nullptr);
        REQUIRE(foliage->layers.size() == 1);
        for (const auto& [owner, binding] : foliage->layers.front().owners)
            found.at(at).push_back({owner.id, binding.id});
        std::ranges::sort(found.at(at));
    }
    CHECK(found[0] == std::vector<row>{{"cave-floor", "exterior"}, {"exterior", "ledge"}});
    CHECK(found[1] == found[0]);
}

TEST_CASE("a map folder has the chunks of plants of format 9, each out of the file of its region") {
    std::size_t compared = 0, neighbours = 0;
    for (const std::string_view name : {"ledge", "shore", "yard"}) {
        CAPTURE(name);
        const both_formats map(name);
        const auto& nine = filled_source(*map.nine);
        for (const auto& layer : map.nine->root()->foliage()->layers) {
            CAPTURE(layer.id);
            for (const auto& chunk : layer.chunks)
                for (const std::int32_t beside : {0, 3}) {
                    const foliage::coord key{chunk.key.x + beside, chunk.key.z};
                    CAPTURE(key.x);
                    CAPTURE(key.z);
                    const auto source = map.ten();
                    const auto& ten = filled_source(*source);
                    std::uint64_t reads = 0, old_reads = 0;
                    const auto read = ten.read(layer.id, key, reads);
                    const auto wanted = nine.read(layer.id, key, old_reads);
                    CHECK(static_cast<int>(read.status) == static_cast<int>(wanted.status));
                    const auto named = ten.lookup(layer.id, key);
                    REQUIRE(named.has_value() == (beside == 0));
                    // One file has every chunk of its layer in its region, and no other file is read for one of them.
                    CHECK(source->loads().plants == reads);
                    CHECK(reads <= 1);
                    if (!named) {
                        ++neighbours;
                        continue;
                    }
                    ++compared;
                    CHECK(reads == 1);
                    const auto& old_row = filled(wanted.chunk);
                    const auto& new_row = filled(read.chunk);
                    CHECK(named->declared->sha256 == old_row.sha256);
                    CHECK(new_row.sha256 == old_row.sha256);
                    CHECK(std::ranges::equal(new_row.values, old_row.values));
                    CHECK(named->raster->number > 0);
                }
        }
        const auto source = map.ten();
        CHECK(filled_source(*source).find_layer("nobody") == nullptr);
        CHECK_FALSE(filled_source(*source).lookup("nobody", {0, 0}).has_value());
        // The chunk is not in the world.
        CHECK_FALSE(filled_source(*source).lookup(map.nine->root()->foliage()->layers.front().id, {-32768, 32767}));
    }
    CHECK(compared == 9);
    CHECK(neighbours == 9);
}

TEST_CASE("a damaged plant file ends the windows with plants out of it, and no other window") {
    const map_copy copy("shore");
    const auto models = models_of("shore");
    const std::string file = "pieces/r_0_-1.p1.plants.jsonl";
    copy.write({file, "x"});
    const auto status_of = [&](const ground_box& box, scene_channels channels) {
        auto opened = folder_scene_source::open(copy.place(), models, plenty);
        REQUIRE(std::holds_alternative<std::shared_ptr<const folder_scene_source>>(opened));
        const auto source = std::get<std::shared_ptr<const folder_scene_source>>(std::move(opened));
        const auto answer = acquire_scene(scene_manifest{}, source, scope_of(box, channels), {});
        if (answer.status == scoped_scene_status::corrupt)
            CHECK(filled(answer.detail).path().view() == file);
        return static_cast<int>(answer.status);
    };
    constexpr ground_box here{-1, -1, 1, 1};
    CHECK(status_of(here, scene_channels::all) == static_cast<int>(scoped_scene_status::corrupt));
    CHECK(status_of(here, scene_channels::terrain) == static_cast<int>(scoped_scene_status::complete_for_scope));
    CHECK(status_of({-700, -4, -690, 4}, scene_channels::all) ==
          static_cast<int>(scoped_scene_status::complete_for_scope));
}

TEST_CASE("a window notes where it has looked for plants, and a chunk reads one file alone") {
    const both_formats map("ledge");
    const auto looked = [](const folder_scene_source& source, square_place square) {
        return std::ranges::any_of(source.searched(), [&](const asked_squares& row) {
            const auto& [first, last] = row.window;
            return row.parts.has(square_part::plants) && first.x <= square.x && square.x <= last.x &&
                   first.z <= square.z && square.z <= last.z;
        });
    };
    const auto source = map.ten();
    CHECK(filled_source(*source).lookup("bank", {0, 0}).has_value());
    CHECK(looked(*source, {-1, -1}));
    CHECK_FALSE(looked(*source, {0, -1}));
    const auto read = source->files();
    CHECK(std::ranges::count_if(read.files,
                                [](const read_file& row) { return row.file.kind == folder_kind::plants; }) == 1);
    CHECK_FALSE(filled_source(*source).lookup("bank", {2, 0}).has_value());
    CHECK(looked(*source, {0, -1}));

    // A box without any plant, and a question that wants none of them.
    const auto other = map.ten();
    std::uint64_t visits = 0;
    const scene_row_filter none{nullptr, [](const void*, const scene_resource&) noexcept { return false; }};
    CHECK(other->touching({300, -64, 300, 310, 64, 310}, scene_channels::foliage, none, 100, visits).empty());
    CHECK(looked(*other, {4, 4}));
    CHECK(other->touching({-1, -64, -1, 1, 64, 1}, scene_channels::foliage, none, 100, visits).empty());
    CHECK(visits > 0);
}

TEST_CASE("the chunks of a region whose page is damaged are not missing without a word") {
    const map_copy copy("ledge");
    copy.write({"pages/r_0_-1.region.jsonl", "x"});
    folder_budget budget;
    const auto opened = map_folder::open(copy.place(), budget);
    REQUIRE(std::holds_alternative<map_folder>(opened));
    const auto& map = std::get<map_folder>(opened);
    const auto root = root_of_settings(map.settings(), budget);
    const auto assets = models_of("ledge");
    folder_squares squares(map, budget);
    folder_reading reading(squares, budget);
    folder_plant_chunks chunks(map, *root, assets->graph(), reading, budget);
    CHECK(std::holds_alternative<not_loaded>(chunks.chunk("bank", {1, 0})));
    CHECK(squares.load_plants_of({0, -1}, 1).has_value());
    CHECK_THROWS_AS(static_cast<void>(chunks.chunk("bank", {1, 0})), folder_refused);
    // The region beside it is whole.
    CHECK_FALSE(squares.load_plants_of({-1, -1}, 1).has_value());
    const auto beside = chunks.chunk("bank", {0, 0});
    REQUIRE(std::holds_alternative<const folder_chunk*>(beside));
    CHECK(std::get<const folder_chunk*>(beside) != nullptr);
}

TEST_SUITE_END();
