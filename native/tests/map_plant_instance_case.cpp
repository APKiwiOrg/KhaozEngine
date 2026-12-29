#include "map_plant_instance_case.hpp"

#include "common/fp_scope.hpp"
#include "map_ground_trace.hpp"
#include "worlddata/map/plant_instances.hpp"
#include "worlddata/terrain/cover.hpp"

#include <doctest/doctest.h>

#include <array>
#include <bit>
#include <charconv>
#include <cmath>
#include <ios>
#include <istream>
#include <optional>
#include <ostream>
#include <sstream>
#include <string>

namespace map_plant_tests {
namespace {

constexpr std::array<std::string_view, 4> model_names{"tuft", "fern", "reed", "moss"};
constexpr std::array<float, 6> model_weights{1.0F, 1.0F, 2.0F, 0.5F, 0.25F, 3.0F};
constexpr std::array<float, 3> scale_floors{0.5F, 0.8F, 1.0F};
constexpr std::array<float, 3> scale_spans{0.0F, 0.25F, 0.6F};
constexpr std::array<float, 4> root_offsets{0.0F, -0.01F, 0.25F, -0.5F};
constexpr std::uint32_t model_channel = 3;

} // namespace

instance_case::instance_case(int theme, int index) : cleared(theme, index) {
    map_ground_tests::random_source dice{0x696e7374ULL + static_cast<std::uint64_t>(theme % 3) * 0x100000001b3ULL,
                                         index};
    auto& layer = cleared.ground.layer();
    auto& view = cleared.ground.view;
    const auto count = 1 + dice.below(4);
    first_model_ = dice.below(4);
    layer.models.clear();
    for (std::int32_t i = 0; i < count; ++i)
        layer.models.push_back({model_names[static_cast<std::size_t>((first_model_ + i) % 4)],
                                model_weights[static_cast<std::size_t>(dice.below(6))]});
    layer.scale_min = scale_floors[static_cast<std::size_t>(dice.below(3))];
    layer.scale_max = layer.scale_min + scale_spans[static_cast<std::size_t>(dice.below(3))];
    layer.root_offset = root_offsets[static_cast<std::size_t>(dice.below(4))];
    // One sample leaves almost every candidate off the raster, so only the managed digest prepares the chunk.
    if (dice.chance(8)) {
        layer.width = 1;
        layer.depth = 1;
    }
    if (dice.chance(8))
        view.chunk = {-1, 0};
    else if (dice.chance(8))
        view.chunk = {1, 0};
    view.captured = !dice.chance(20);
    if (dice.chance(8))
        view.limits.samples = dice.below(12);
    if (dice.chance(8))
        view.limits.query_samples = dice.below(12);
    if (dice.chance(16))
        view.limits.candidates = dice.below(200);
    tied = dice.chance(3);
    // Half of the cases clear nothing and half have a full raster, or few candidates grow.
    if (dice.chance(2)) {
        layer.rules.clear();
        layer.masks.clear();
        layer.exclude_indoors = false;
        layer.exclude_solid_objects = false;
        layer.door_clearance = 0.0F;
        view.mask_owners = {};
    }
    if (dice.chance(2))
        cleared.ground.fill_raster();
}

void instance_case::tie(std::int32_t x, std::int32_t z) {
    const khaoz::fp::FpScope scope;
    auto& layer = cleared.ground.layer();
    const auto pick = khaoz::worlddata::terrain::cover_channel(scope, {x, z, layer.seed}, model_channel);
    layer.models = {{model_names[static_cast<std::size_t>(first_model_)], pick},
                    {model_names[static_cast<std::size_t>((first_model_ + 1) % 4)], 1.0F - pick}};
}

namespace {

namespace map = khaoz::worlddata::map;

std::string read_row(std::istream& fixture) {
    std::string row;
    REQUIRE(std::getline(fixture, row));
    if (row.ends_with('\r'))
        row.pop_back();
    return row;
}

struct scale_case {
    std::string_view name;
    float scale;
    bool posed;
    std::optional<std::int32_t> limit{};
};

std::string scale_trace(const khaoz::fp::FpScope& scope, const scale_case& example,
                        const map::space_scope& captured) {
    constexpr int seed = 6;
    instance_case made(example.posed ? 3 : 0, seed);
    made.cleared.ground.effective.scope = captured;
    auto& layer = made.cleared.ground.layer();
    layer.scale_min = layer.scale_max = example.scale;
    auto& view = made.cleared.ground.view;
    if (example.limit)
        view.limits.samples = *example.limit;

    int decisions = 0;
    int samples = 0;
    bool tilted = false;
    const auto result = map::plant_instances(scope, view, [&](const map::plant_decision& decision) {
        ++decisions;
        if (decision.instance) {
            ++samples;
            tilted |= decision.point->normal.x != 0.0F || decision.point->normal.z != 0.0F;
        }
    });
    return std::string(example.name) + "\t" + std::to_string(static_cast<int>(result.status)) + "\t" +
           std::to_string(decisions) + "\t" + std::to_string(samples) + "\t" +
           std::to_string(result.instances.size()) + "\t" + (tilted ? "1" : "0");
}

void check_bases(std::istream& fixture, const khaoz::fp::FpScope& scope) {
    constexpr std::string_view header = "basis\tm11\tm12\tm13\tm21\tm22\tm23\tm31\tm32\tm33\tdecomposable";
    REQUIRE(read_row(fixture) == header);
    for (int index = 0; index < 192; ++index) {
        const auto row = read_row(fixture);
        INFO("basis ", index, ": ", row);
        std::istringstream fields(row);
        std::string field;
        REQUIRE(std::getline(fields, field, '\t'));
        REQUIRE(field == "basis");
        khaoz::worlddata::tiles::world_matrix value{};
        value.rows[3][3] = 1.0F;
        for (std::size_t axis = 0; axis < 3; ++axis)
            for (std::size_t cell = 0; cell < 3; ++cell) {
                REQUIRE(std::getline(fields, field, '\t'));
                std::uint32_t bits{};
                const auto* end = field.data() + field.size();
                const auto parsed = std::from_chars(field.data(), end, bits, 16);
                REQUIRE(parsed.ec == std::errc{});
                REQUIRE(parsed.ptr == end);
                value.rows[axis][cell] = std::bit_cast<float>(bits);
            }
        REQUIRE(std::getline(fields, field, '\t'));
        REQUIRE((field == "0" || field == "1"));
        CHECK(map::plant_basis_decomposes(scope, value) == (field == "1"));
    }
    CHECK(fixture.peek() == std::char_traits<char>::eof());
}

} // namespace

void check_instance_boundaries(std::istream& fixture, const khaoz::fp::FpScope& scope,
                               const map::space_scope& plain, const map::space_scope& posed) {
    constexpr float overflow = 0x1p64F;
    const std::array<scale_case, 4> cases{{
        {"overflow", overflow, false},
        {"below-overflow", std::nextafter(overflow, 0.0F), false},
        {"small-posed", 0.00005F, true},
        {"full-before-overflow", overflow, false, 0},
    }};
    REQUIRE(read_row(fixture) == "scale\tstatus\tdecisions\tsamples\tinstances\ttilted");
    for (const auto& example : cases) {
        const auto expected = read_row(fixture);
        CHECK(scale_trace(scope, example, example.posed ? posed : plain) == expected);
    }
    check_bases(fixture, scope);
}

} // namespace map_plant_tests
