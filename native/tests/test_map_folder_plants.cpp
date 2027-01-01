#include "map_both_formats.hpp"
#include "map_folder_copy.hpp"
#include "map_lone_masks.hpp"
#include "map_overgrown_yard.hpp"
#include "map_window_plants.hpp"
#include "map_window_product.hpp"

#include "worlddata/map/filled.hpp"
#include "worlddata/map/folder_plant_chunks.hpp"
#include "worlddata/map/folder_refusal.hpp"
#include "worlddata/map/folder_root.hpp"
#include "worlddata/map/foliage_density_source.hpp"
#include "worlddata/map/scene_acquisition.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <memory>
#include <set>
#include <string>
#include <string_view>
#include <tuple>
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

std::string name_of(scene_dependency_key key) { return std::string(key.kind).append(" ").append(key.id); }

std::set<std::string> names_of(const std::vector<scene_dependency_key>& keys) {
    std::set<std::string> names;
    for (const auto key : keys)
        names.insert(name_of(key));
    return names;
}

/// Whom one plan has met.
struct plan_marks {
    std::vector<std::uint32_t> placements, owners;

    [[nodiscard]] foliage_owner_queries queries() {
        const auto step = [](void*, std::size_t) {};
        return {{placements, 1, nullptr, step}, {owners, 1, nullptr, step}};
    }
};

membership_rect area_of(const khaoz::fp::FpScope& scope, const foliage::layer& layer, foliage::coord chunk) {
    membership_rect area{};
    REQUIRE(scope_rectangle(foliage_scope(foliage_chunk_bounds(scope, layer, chunk), {}), area) == exact_status::ok);
    return area;
}

void compare_plants(const both_formats& map, const std::shared_ptr<const scene_source>& expected, const ground_box& box,
                    grown_plants& all) {
    CAPTURE(box.min_x);
    CAPTURE(box.min_z);
    CAPTURE(box.max_x);
    CAPTURE(box.max_z);
    const auto scope = scope_of(box, scene_channels::all);
    const auto nine = plants_of(*map.map, expected, scope);
    const auto library = std::make_shared<const folder_library>(map.folder, map.assets);
    const auto open = [&] {
        auto result = folder_scene_source::open(library, plenty);
        REQUIRE(std::holds_alternative<std::shared_ptr<const folder_scene_source>>(result));
        return std::get<std::shared_ptr<const folder_scene_source>>(std::move(result));
    };
    const auto cold = open();
    const auto ten = plants_of(scene_manifest{}, cold, scope);
    CHECK(difference(nine.plants, ten.plants) == "");
    CHECK(difference(nine.needs, ten.needs) == "");
    CHECK(ten.owner_candidates <= nine.owner_candidates);
    CHECK(ten.clearance_candidates <= nine.clearance_candidates);

    const auto decodes = library->squares().decoded_counts().read;
    const auto warm = open();
    const auto shared = plants_of(scene_manifest{}, warm, scope);
    CHECK(difference(ten.plants, shared.plants) == "");
    CHECK(difference(ten.needs, shared.needs) == "");
    CHECK(cold->files().files == warm->files().files);
    CHECK(library->squares().decoded_counts().read == decodes);
    all.chunks += nine.chunks;
    all.complete += nine.complete;
    all.grown += nine.grown;
    all.owner_candidates += ten.owner_candidates;
    all.clearance_candidates += ten.clearance_candidates;
}

} // namespace

TEST_SUITE_BEGIN("map_folder_plants");

TEST_CASE("the plants of a window of a map folder are those of format 9") {
    for (const std::string_view name : {"ledge", "shore", "yard"}) {
        CAPTURE(name);
        const both_formats map(name);
        grown_plants all;
        for (int column = 0; column < 10; ++column)
            for (int row = 0; row < 6; ++row) {
                const auto x = -14 + 3.5 * column, z = -12 + 3.5 * row;
                compare_plants(map, map.nine, {x, z, x + 2, z + 2}, all);
            }
        compare_plants(map, map.nine, {-40, -40, 40, 40}, all);
        CHECK(all.chunks > 20);
        CHECK(all.grown > 100);
        MESSAGE(all.chunks << " chunks, " << all.complete << " of them complete, " << all.grown << " plants, "
                           << all.clearance_candidates << " candidates");
    }
}

TEST_CASE("everything that can keep plants away does so in a map folder as in format 9") {
    const auto models = models_of("yard");
    std::vector<std::size_t> grown;
    for (const auto& clearing :
         {yard_clearing{}, yard_clearing{.masks = false}, yard_clearing{.solid_objects = false}}) {
        CAPTURE(clearing.masks);
        CAPTURE(clearing.solid_objects);
        const map_trace::scratch_folder place;
        const both_formats map(overgrown_yard(clearing), place.path, models);
        const auto expected = std::make_shared<const scene_with_lone_masks>(map);
        grown_plants all;
        for (const auto& box :
             {ground_box{-6, -6, -1, -1}, ground_box{-1, -5, 3, 1}, ground_box{11, -6, 15, 0},
              ground_box{18, -21, 23, -17}, ground_box{2, -24, 8, -16}, ground_box{7, -13, 9, -11},
              ground_box{31, -4, 33, -1}, ground_box{-26, -5, -24, -2}, ground_box{-24, -32, 36, 0}}) {
            compare_plants(map, expected, box, all);
            // What format 9 takes for a mask far away changes no plant.
            const auto scope = scope_of(box, scene_channels::all);
            CHECK(plants_of(*map.map, map.nine, scope).plants == plants_of(*map.map, expected, scope).plants);
        }
        CHECK(all.complete == all.chunks);
        CHECK(all.owner_candidates > 0);
        grown.push_back(all.grown);
        MESSAGE(all.chunks << " chunks, " << all.complete << " of them complete, " << all.grown << " plants, "
                           << all.clearance_candidates << " candidates");
    }
    // The masks and the rules really take plants away.
    CHECK(grown[0] < grown[1]);
    CHECK(grown[0] < grown[2]);
}

TEST_CASE("the first question about plants has the answer of the whole map") {
    const map_trace::scratch_folder place;
    const both_formats map(overgrown_yard(), place.path, models_of("yard"));
    const khaoz::fp::FpScope scope;
    const auto place_of_seat = [](const space_scope& seat) {
        return std::tuple(seat.frame.x, seat.frame.z, seat.minimum.x, seat.minimum.z, seat.maximum.x, seat.maximum.z);
    };
    const plants_with_lone_masks old_rows(map);
    std::size_t floors = 0, seats = 0;
    for (const auto& layer : map.nine->root()->foliage()->layers) {
        CAPTURE(layer.id);
        std::set<std::string> met, met_by_plan, asked;
        // One plan marks whom it has met, so nobody comes twice.
        plan_marks marks;
        const auto planned = map.ten();
        for (const auto& chunk : layer.chunks) {
            CAPTURE(chunk.key.x);
            CAPTURE(chunk.key.z);
            const auto area = area_of(scope, layer, chunk.key);
            const auto wanted = names_of(old_rows.owners_for(scope, layer, area));
            met.insert(wanted.begin(), wanted.end());
            CHECK(names_of(map.ten()->foliage_metadata().owners_for(scope, layer, area)) == wanted);
            const auto queries = marks.queries();
            met_by_plan.merge(names_of(planned->foliage_metadata().owners_for(scope, layer, area, &queries)));
            CHECK(planned->foliage_metadata().owners_for(scope, layer, area, &queries).empty());

            const auto old_floors = old_rows.floors_for(scope, layer, chunk.key);
            const auto cold = map.ten();
            const auto new_floors = cold->foliage_metadata().floors_for(scope, layer, chunk.key);
            CHECK(new_floors.cell == old_floors.cell);
            CHECK(new_floors.clearance == old_floors.clearance);
            const auto names_of_floors = [](const foliage_floor_window& window) {
                std::string names;
                for (const auto& floor : window.floors)
                    names.append(floor.id).append(" ");
                return names;
            };
            CHECK(names_of_floors(new_floors) == names_of_floors(old_floors));
            floors += old_floors.floors.size();
            for (const auto owner : old_rows.owners_for(scope, layer, area)) {
                if (!asked.insert(name_of(owner)).second)
                    continue;
                CAPTURE(name_of(owner));
                const auto seat = map.ten()->foliage_metadata().seat_for(scope, layer, owner, {});
                const auto old_seat = old_rows.seat_for(scope, layer, owner, {});
                REQUIRE(seat.has_value() == old_seat.has_value());
                if (!seat)
                    continue;
                ++seats;
                CHECK(place_of_seat(filled(seat)) == place_of_seat(filled(old_seat)));
            }
        }
        CHECK(met_by_plan == met);
        CHECK(met.size() >= 5);
    }
    CHECK(floors > 20);
    CHECK(seats > 10);

    // Nothing but a mask of the ledge leads from here to the square of the ledge.
    const auto& moss = map.nine->root()->foliage()->layers.back();
    CHECK(names_of(old_rows.owners_for(scope, moss, area_of(scope, moss, {8, 1}))) ==
          std::set<std::string>{"Surface exterior", "Surface ledge"});

    // A name leads into a region whose reach page nobody has read yet, and a rule from another region reaches in there.
    const auto by_name = map.ten();
    CHECK(by_name->row({"Placement", "post"}) != nullptr);
    const auto west = area_of(scope, moss, {1, 2});
    const auto wanted = names_of(old_rows.owners_for(scope, moss, west));
    CHECK(wanted.contains("Placement b/roof"));
    CHECK(names_of(by_name->foliage_metadata().owners_for(scope, moss, west)) == wanted);
}

TEST_CASE("a finished window still finds a mask that reaches from another square") {
    const map_trace::scratch_folder place;
    const both_formats map(overgrown_yard(), place.path, models_of("yard"));
    const auto library = std::make_shared<const folder_library>(map.folder, map.assets);
    const auto open = [&] {
        auto result = folder_scene_source::open(library, plenty);
        REQUIRE(std::holds_alternative<std::shared_ptr<const folder_scene_source>>(result));
        return std::get<std::shared_ptr<const folder_scene_source>>(std::move(result));
    };
    const khaoz::fp::FpScope scope;
    const auto& moss = map.nine->root()->foliage()->layers.back();
    const auto area = area_of(scope, moss, {8, 1});
    const auto owners_of_window = [&](const folder_scene_source& window) {
        return names_of(window.foliage_metadata().owners_for(scope, moss, area));
    };

    const auto neighbour = open();
    REQUIRE(owners_of_window(*neighbour).contains("Surface ledge"));
    neighbour->end_reading();
    REQUIRE(neighbour->ended() == nullptr);

    const auto window = open();
    const auto before = owners_of_window(*window);
    REQUIRE(before.contains("Surface ledge"));
    window->end_reading();
    REQUIRE(window->ended() == nullptr);
    CHECK(owners_of_window(*window) == before);
}

TEST_CASE("a floor comes to a chunk at the same place to the last bit in both formats") {
    for (const bool turned : {false, true}) {
        CAPTURE(turned);
        const auto text = overgrown_yard();
        const map_trace::scratch_folder place;
        const both_formats map(turned ? with_turned_ledge(text) : text, place.path, models_of("yard"));
        const khaoz::fp::FpScope scope;
        const auto source = map.ten();
        auto layer = map.nine->root()->foliage()->layers.front();
        const auto window_of = [&](const scene_plants& plants, float origin) {
            layer.origin_x = origin;
            return plants.floors_for(scope, layer, {3, 3});
        };
        // The chunk moves to the east until it meets the ledge, the first floor there.
        const auto& nine = map.nine->foliage_metadata();
        auto before = -60.0F, behind = -35.0F;
        REQUIRE(window_of(nine, before).floors.empty());
        REQUIRE_FALSE(window_of(nine, behind).floors.empty());
        while (std::nextafter(before, behind) != behind) {
            const auto middle = (before + behind) / 2;
            (window_of(nine, middle).floors.empty() ? before : behind) = middle;
        }
        CHECK(window_of(source->foliage_metadata(), before).floors.empty());
        const auto wanted = window_of(nine, behind), found = window_of(source->foliage_metadata(), behind);
        CHECK(wanted.cell == (turned ? 3 : 1));
        CHECK(found.cell == wanted.cell);
        CHECK(found.clearance == wanted.clearance);
        CHECK(found.floors.size() == wanted.floors.size());
    }
}

TEST_CASE("a mask of a floor of the whole map brings its own ground, and a plan has the masks that it met") {
    constexpr std::string_view by_exterior =
        R"("owner":{"scope":"World","kind":"Surface","id":"exterior"},"support":{"kind":"Surface","surfaceId":")";
    auto text = overgrown_yard();
    const auto stand = [&](std::string_view row, std::string_view floor) {
        const auto start = std::string("{").append(row).append(by_exterior);
        text = changed(std::move(text), {start + "ledge\"", start + std::string(floor) + "\""});
    };
    stand(R"("id":"c-near",)", "bath/pool-floor");
    stand(R"("id":"k-alone",)", "cave-floor");
    stand("", "prefab/b/Surface/deck%2Fdeck-support%2Ffloor");
    const map_trace::scratch_folder place;
    const both_formats map(text, place.path, models_of("yard"));
    const khaoz::fp::FpScope scope;
    const auto& layer = map.nine->root()->foliage()->layers.back();
    REQUIRE(layer.id == "moss");
    const auto ask = [&](const scene_source& source, foliage::coord key) {
        const auto& plants = source.foliage_metadata();
        plan_marks marks{std::vector<std::uint32_t>(plants.placement_rows()),
                         std::vector<std::uint32_t>(plants.max_layer_owner_rows())};
        const auto queries = marks.queries();
        const auto names = names_of(plants.owners_for(scope, layer, area_of(scope, layer, key), &queries));
        std::vector<std::string> masks;
        for (const auto& mask : plants.described(layer, queries)->masks)
            masks.emplace_back(mask.id);
        return std::pair(names, masks);
    };
    // Each of these chunks has one of the two masks of this floor.
    constexpr foliage::coord alone{2, 4}, near{4, 3};
    const auto source = map.ten();
    const auto first = ask(*source, alone);
    const auto has = [](const std::vector<std::string>& masks, std::string_view id) {
        return std::ranges::find(masks, id) != masks.end();
    };
    CHECK(has(first.second, "k-alone"));
    CHECK_FALSE(has(first.second, "c-near"));
    for (const std::string_view named :
         {"Surface exterior", "Surface cave-floor", "Surface prefab/b/Surface/deck%2Fdeck-support%2Ffloor"})
        CHECK(first.first.contains(std::string(named)));
    CHECK_FALSE(first.first.contains("Surface bath/pool-floor"));
    // Format 9 has the grounds of all masks of the floor.
    CHECK(ask(*map.nine, alone).first.contains("Surface bath/pool-floor"));
    const auto other = ask(*source, near);
    CHECK(other.first.contains("Surface bath/pool-floor"));
    CHECK_FALSE(other.first.contains("Surface cave-floor"));
    CHECK(has(other.second, "c-near"));
    CHECK_FALSE(has(other.second, "k-alone"));
    // Nor does it matter what the source has read and told before.
    CHECK(ask(*source, alone) == first);
}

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

TEST_CASE(
    "a map folder whose raster of plants does not start at sample 0 is refused, and not shown in the wrong place") {
    const map_copy copy("yard");
    const auto models = models_of("yard");
    const auto opened = [&] { return folder_scene_source::open(copy.place(), models, plenty); };
    for (const std::string member : {"firstX", "firstZ"})
        for (const std::int64_t first : {-32, 32}) {
            CAPTURE(member);
            CAPTURE(first);
            const auto row = "\"" + member + "\": ";
            const auto grown = row + std::to_string(first);
            copy.with("map.json", {row + "0", grown}, [&] {
                const auto answer = opened();
                const auto* failure = std::get_if<folder_failure>(&answer);
                REQUIRE(failure != nullptr);
                CHECK(failure->fault == folder_fault::raster_start);
                CHECK(failure->file.kind == folder_kind::settings);
                CHECK(failure->number == first);
                REQUIRE(failure->names != nullptr);
                CHECK(failure->names->thing == named_thing{"plantLayer", "moss"});
                CHECK(failure->names->target == named_thing{"member", member});
            });
        }
    CHECK(std::holds_alternative<std::shared_ptr<const folder_scene_source>>(opened()));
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
