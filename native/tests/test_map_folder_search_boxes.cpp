#include "map_folder_fixture.hpp"

#include "worlddata/map/composed_source.hpp"
#include "worlddata/map/folder_areas.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <charconv>
#include <cmath>
#include <cstdint>
#include <limits>
#include <optional>
#include <ostream>
#include <string>
#include <string_view>
#include <system_error>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;

constexpr auto infinity = std::numeric_limits<double>::infinity();

/// The numbers of the margin in section 5 of the format text, in their order.
struct format_margin {
    double least;
    double steps;
    double step;
    double cells;
};

format_margin margin_of_the_text() {
    const auto text = read_bytes("docs/MAP-FOLDER-FORMAT.md");
    constexpr std::string_view line = "margin = max(";
    const auto at = text.find(line);
    REQUIRE(at != std::string::npos);
    REQUIRE(text.find(line, at + 1) == std::string::npos);
    const auto formula = std::string_view(text).substr(at, text.find('\n', at) - at);
    std::vector<double> numbers;
    for (const auto word : split(formula, ' ')) {
        const auto digit = word.find_first_of("0123456789");
        if (digit == std::string_view::npos)
            continue;
        std::int64_t value = 0;
        const auto read = std::from_chars(word.data() + digit, word.data() + word.size(), value);
        REQUIRE(read.ec == std::errc{});
        numbers.push_back(static_cast<double>(value));
    }
    REQUIRE(numbers.size() == 4);
    return {numbers[0], numbers[1], numbers[2], numbers[3]};
}

/// A patch of four by three cells in the slot (x, z).
surface_patch_view patch_in(std::int64_t x, std::int64_t z) {
    surface_patch_view patch{};
    patch.key = {"floor", x, z};
    patch.rectangle = {8, 16, 4, 3};
    return patch;
}

lattice_frame frame_of(std::int32_t cell_numerator, std::int32_t cell_denominator) {
    lattice_frame frame{};
    frame.cell_unit_metres = {cell_numerator, cell_denominator};
    frame.height_unit_metres = {1, 100};
    return frame;
}

/// Whether a number of whole centimetres is not below a length, in exact numbers.
bool covers(std::int64_t centimetres, double metres) {
    return std::fma(metres, 100.0, -static_cast<double>(centimetres)) <= 0;
}

} // namespace

TEST_SUITE_BEGIN("map_folder_search_boxes");

TEST_CASE("a floor in a square is found as far away as the format text says, and no search goes further") {
    const auto text = margin_of_the_text();
    const khaoz::fp::FpScope scope;
    constexpr std::array<std::optional<effective_transform>, 5> poses{
        std::nullopt, effective_transform{3, 0, -7, 0, 1}, effective_transform{3, 0, -7, 0.371, 1.2},
        effective_transform{-1e5, 0, 40, 1.5, 256}, effective_transform{0, 0, 0, -2, 0.01}};
    for (const auto& pose : poses)
        for (const auto cell : {std::array<std::int32_t, 2>{1, 1}, {1, 4}, {16, 1}, {3, 7}})
            for (const std::int64_t slot : {0, -1, 5, 8'192, -2'097'152}) {
                CAPTURE(pose.has_value());
                CAPTURE(cell[0]);
                CAPTURE(slot);
                const auto frame = frame_of(cell[0], cell[1]);
                const auto patch = patch_in(slot, 2);
                const auto metres = static_cast<double>(cell[0]) / static_cast<double>(cell[1]);
                const auto scale = pose.value_or(effective_transform{0, 0, 0, 0, 1}).scale;
                const auto size = metres * scale;
                const auto far = pose ? std::max(std::abs(static_cast<double>(slot) * 64 + 8),
                                                 std::max(std::abs(static_cast<double>(slot) * 64 + 12), 147.0))
                                      : 0;
                const auto margin = std::max(text.least, text.steps * far * size / text.step) + text.cells * size;
                CHECK(search_reach(scope, {metres, scale, far}) <= margin);

                const auto box = widened_box(points_of(patch, frame, pose));
                const auto found = search_area(scope, patch, frame, pose);
                CHECK(covers(-found.box[0], -std::nextafter(box.min_x - margin, -infinity)));
                CHECK(covers(-found.box[1], -std::nextafter(box.min_z - margin, -infinity)));
                CHECK(covers(found.box[2], std::nextafter(box.max_x + margin, infinity)));
                CHECK(covers(found.box[3], std::nextafter(box.max_z + margin, infinity)));
                // One centimetre less on any side would cut something off.
                CHECK_FALSE(covers(-found.box[0] - 1, -std::nextafter(box.min_x - margin, -infinity)));
                CHECK_FALSE(covers(found.box[3] - 1, std::nextafter(box.max_z + margin, infinity)));
            }
}

TEST_CASE("the edge of a search box that lies one step of a float beside a border reaches the square behind it") {
    const khaoz::fp::FpScope scope;
    const auto frame = frame_of(1, 1);
    const auto patch = patch_in(0, 0);
    const auto edge_at = [&](double x) { return search_area(scope, patch, frame, effective_transform{x, 0, 0, 0, 1}); };
    // The patch ends at 12 m, and the margin with the box of a moved thing is a little more than 4 m.
    double low = 47, high = 49;
    while (std::nextafter(low, high) < high) {
        const auto middle = low + (high - low) / 2;
        (edge_at(middle).box[2] < 6'400 ? low : high) = middle;
    }
    CHECK(edge_at(low).box[2] == 6'399);
    CHECK(edge_at(low).last.x == 0);
    CHECK(edge_at(high).box[2] == 6'400);
    CHECK(edge_at(high).last.x == 1);

    // The same for a lower edge that comes to a border from above.
    low = 59, high = 61;
    while (std::nextafter(low, high) < high) {
        const auto middle = low + (high - low) / 2;
        (edge_at(middle).box[0] <= 6'400 ? low : high) = middle;
    }
    CHECK(edge_at(low).box[0] == 6'400);
    CHECK(edge_at(low).first.x == 0);
    CHECK(edge_at(high).box[0] == 6'401);
    CHECK(edge_at(high).first.x == 1);
}

TEST_CASE("only a floor with a turn makes a window look further") {
    CHECK_FALSE(is_turned(std::nullopt));
    CHECK_FALSE(is_turned(effective_transform{5, 0, 5, 0, 3}));
    CHECK(is_turned(effective_transform{0, 0, 0, 1e-9, 1}));
    CHECK(turned_reach({-5, 0, 10, 15, 0, 20}) == 10);
    CHECK(turned_reach({0, 0, 0, 4, 0, 64}) == 32);
}

TEST_SUITE_END();
