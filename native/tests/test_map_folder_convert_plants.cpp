#include "map_loose_pieces.hpp"

#include "worlddata/map/folder_convert.hpp"
#include "worlddata/map/folder_squares.hpp"
#include "worlddata/map/folder_writing.hpp"
#include "worlddata/map/map_folder.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <cstdint>
#include <memory>
#include <ostream>
#include <string>
#include <string_view>
#include <variant>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;

std::string shore() { return canonical_line(read_bytes("fixtures/map/maps/shore/whole.json")); }

convert_answer convert(const std::string& text) {
    const auto source = open_map::from_memory(text);
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(source));
    folder_budget budget;
    return convert_folder(*std::get<std::unique_ptr<open_map>>(source), models_of("shore"), budget);
}

const converted_folder& given(const convert_answer& answer) {
    if (const auto* failure = std::get_if<convert_failure>(&answer)) {
        CAPTURE(static_cast<int>(failure->fault));
        CAPTURE(failure->name());
        FAIL("the directed map did not convert");
    }
    return std::get<converted_folder>(answer);
}

const written_file& file_of(const converted_folder& converted, folder_file name) {
    const auto found = std::ranges::find(converted.files, name, &written_file::name);
    REQUIRE(found != converted.files.end());
    return *found;
}

struct mask_x_range {
    std::string_view minimum;
    std::string_view maximum;
};

std::string floor_mask(mask_x_range range, std::string_view surface = "floor") {
    auto map = shore();
    const canonical_object foliage(value_of(map, "foliage"));
    const auto layers = canonical_items(foliage.at("layers"));
    REQUIRE_FALSE(layers.empty());
    const canonical_object bank(layers.front());
    const auto original_masks = bank.at("exceptionMasks");
    const auto masks = canonical_items(original_masks);
    REQUIRE(masks.size() == 1);
    const canonical_object mask(masks.front());
    const auto old_footprint = mask.at("footprint");
    const auto old_owner = mask.at("owner");
    const auto reference = R"({"scope":"World","kind":"Surface","id":")" + std::string(surface) + R"("})";
    auto changed_mask = changed(std::string(masks.front()), {old_owner, reference});
    const auto box = R"({"minX":)" + std::string(range.minimum) + R"(,"minZ":8,"maxX":)" + std::string(range.maximum) +
                     R"(,"maxZ":12})";
    changed_mask = changed(std::move(changed_mask), {old_footprint, box});
    const auto replacement_masks = "[" + changed_mask + "]";
    const auto old_supports = bank.at("ownerSupports");
    const auto binding = R"({"owner":)" + reference + R"(,"support":{"kind":"Surface","surfaceId":"floor"}})";
    auto new_supports = std::string(old_supports);
    new_supports.insert(new_supports.size() - 1, "," + std::string(binding));
    auto new_bank = changed(std::string(layers.front()), {original_masks, replacement_masks});
    new_bank = changed(std::move(new_bank), {old_supports, new_supports});
    const auto old_bank = std::string(layers.front());
    map = changed(std::move(map), {old_bank, new_bank});
    if (surface == "ceiling") {
        constexpr std::string_view ceiling =
            R"({"id":"ceiling","frame":{"cellUnitMetres":{"numerator":1,"denominator":1},"heightUnitMetres":{"numerator":1,"denominator":100},"rowDirection":"NegativeZ","datum":"WorldY0"},"role":"Ceiling","presencePolicy":"Native","semanticSha256":"beb05d516c6ebf07cbe1d290e9576255e923568594c05b5508fd4d8a986da6ed"})";
        const auto before = std::string(value_of(map, "surfaces"));
        auto surfaces = before;
        surfaces.insert(surfaces.size() - 1, "," + std::string(ceiling));
        map = changed(std::move(map), {before, surfaces});
    }
    return map;
}

reach_page reach_of(const converted_folder& converted, square_place square) {
    folder_budget budget;
    const folder_file reach{folder_kind::reach, region_of(square)};
    return read_reach_page(folder_bytes_of(file_of(converted, reach).text), reach.place, R"("shore")", budget);
}

} // namespace

TEST_SUITE_BEGIN("map_folder_convert_plants");

TEST_CASE("conversion places a settings surface binding and a mask by its footprint") {
    for (const std::string_view owner : {"floor", "ceiling"}) {
        CAPTURE(owner);
        const auto answer = convert(floor_mask({"254", "264"}, owner));
        const auto& folder = given(answer);
        folder_budget budget;
        const folder_settings settings(folder_bytes_of(file_of(folder, {folder_kind::settings}).text), R"("shore")",
                                       budget);
        REQUIRE_FALSE(settings.layers().empty());
        const auto bank = canonical_object(settings.layers().front().row);
        const auto supports = canonical_items(bank.at("ownerSupports"));
        REQUIRE(supports.size() == 1);
        const auto quoted = "\"" + std::string(owner) + "\"";
        CHECK(value_of(value_of(supports.front(), "owner"), "id") == quoted);
        constexpr square_place home{3, 0}, foreign{4, 0};
        const auto& piece = file_of(folder, {folder_kind::things, home});
        CHECK(piece.text.find(R"({"plantMask":{"layer":1,"id":"roof-mask")") != std::string::npos);
        const auto page = reach_of(folder, foreign);
        const auto rows = page.plants_of(foreign);
        REQUIRE(rows.size() == 1);
        CHECK(rows.front().id == quoted);
        CHECK(rows.front().mask_id == R"("roof-mask")");
        CHECK(rows.front().home == home);
        const auto fanout = folder.largest_fanout.value_or(plant_fanout{});
        CHECK(fanout.count == 2);
    }
}

TEST_CASE("conversion refuses only the mask whose lower corner has no storage square") {
    const auto outside = convert(floor_mask({"2097152", "2097153"}));
    REQUIRE(std::holds_alternative<convert_failure>(outside));
    const auto& failure = std::get<convert_failure>(outside);
    CHECK(failure.fault == convert_fault::square_out_of_range);
    CHECK(failure.kind.view() == "plant mask");
    CHECK(failure.name() == "roof-mask");

    const auto inside = convert(floor_mask({"2097151.875", "2097153"}));
    const auto& folder = given(inside);
    const auto& piece = file_of(folder, {folder_kind::things, {32767, 0}});
    CHECK(piece.text.find(R"({"plantMask":{"layer":1,"id":"roof-mask")") != std::string::npos);
}

TEST_CASE("conversion keeps the authored grid while leaving storage on sixty-four metre squares") {
    const auto original = shore();
    const auto change = [&](std::string_view size) {
        return changed(original, {R"("tileSize":16)", R"("tileSize":)" + std::string(size)});
    };
    const auto normal = convert(original), wide = convert(change("512")), other = convert(change("17"));
    const auto& first = given(normal);
    const auto& second = given(wide);
    const auto& third = given(other);
    const folder_file settings{folder_kind::settings};
    CHECK(file_of(first, settings).text.find(R"("tileSize")") == std::string::npos);
    CHECK(file_of(second, settings).text.find(R"("tileSize": 512)") != std::string::npos);
    CHECK(file_of(third, settings).text.find(R"("tileSize": 17)") != std::string::npos);
    REQUIRE(first.files.size() == second.files.size());
    for (const auto& file : first.files)
        if (file.name.kind != folder_kind::settings && file.name.kind != folder_kind::world)
            CHECK(file.text == file_of(second, file.name).text);

    const auto load = [&](const converted_folder& source) {
        const map_copy copy("shore");
        copy.save("map.json", file_of(source, settings).text);
        folder_budget budget;
        const auto opened = map_folder::open(copy.place(), budget);
        REQUIRE(std::holds_alternative<map_folder>(opened));
        const auto& map = std::get<map_folder>(opened);
        folder_squares squares(map, budget);
        REQUIRE_FALSE(squares.load(square_window{{-1, -1}, {0, 0}}).has_value());
        std::vector<square_place> places;
        for (const auto& square : squares.all())
            places.push_back(square->place);
        return places;
    };
    const auto normal_squares = load(first);
    CHECK_FALSE(normal_squares.empty());
    CHECK(load(second) == normal_squares);
}

TEST_CASE("conversion exposes the rectangle save refusal and its measured count") {
    const auto answer = convert(floor_mask({"1", "16400"}));
    REQUIRE(std::holds_alternative<convert_failure>(answer));
    const auto& failed = std::get<convert_failure>(answer);
    CHECK(failed.fault == convert_fault::plant_fanout);
    CHECK(failed.name() == "floor");
    const auto writer = failed.writer.value_or(folder_failure{});
    const auto fanout = writer.fanout.value_or(plant_fanout{});
    CHECK(writer.fault == folder_fault::plant_fanout);
    CHECK(fanout.count == 257);
    CHECK(fanout.limit == 256);
    CHECK(fanout.layer == 1);
    CHECK(fanout.mask.view() == "roof-mask");
}

TEST_CASE("a region reached only by plants has a page and no authored digest") {
    const auto answer = convert(floor_mask({"254", "520"}));
    const auto& folder = given(answer);
    constexpr square_place empty_region{1, 0}, empty_square{8, 0};
    constexpr folder_file world_file{folder_kind::world}, region_file{folder_kind::region, empty_region};
    folder_budget budget;
    const auto start = read_start_page(folder_bytes_of(file_of(folder, world_file).text), budget);
    const auto* entry = start.region(empty_region);
    REQUIRE(entry != nullptr);
    CHECK_FALSE(entry->digest.has_value());
    CHECK(entry->region.has_value());
    CHECK(entry->reach.has_value());
    const auto region =
        read_region_page(folder_bytes_of(file_of(folder, region_file).text), empty_region, R"("shore")", budget);
    const auto* square = region.square(empty_square);
    REQUIRE(square != nullptr);
    CHECK_FALSE(square->things.has_value());
    CHECK_FALSE(square->ground.has_value());
    CHECK_FALSE(square->reach.has_value());
    CHECK(std::ranges::none_of(square->digests, [](const auto& digest) { return digest.has_value(); }));
    const auto page = reach_of(folder, empty_square);
    CHECK(page.plants_of(empty_square).size() == 1);
}

TEST_SUITE_END();
