#include "tiles_handover_replay.hpp"
#include "worlddata/tiles/cover_channel.hpp"

#include "common/fp_scope.hpp"
#include "doctest_shared_ptr.hpp"
#include "khaoz/khaoz_tiles.h"
#include "tiles_channel_frames.hpp"
#include "tiles_channel_rows.hpp"
#include "tiles_cover_fixture.hpp"
#include "tiles_cover_frames.hpp"
#include "tiles_inventory.hpp"
#include "tiles_manifest_frame.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_product_reads.hpp"
#include "worlddata/math/portable_math.hpp"
#include "worlddata/store/document.hpp"
#include "worlddata/store/document_registry.hpp"
#include "worlddata/tiles/channel_inputs.hpp"
#include "worlddata/tiles/cover_objects.hpp"
#include "worlddata/tiles/cover_settings.hpp"
#include "worlddata/tiles/cover_surface.hpp"
#include "worlddata/tiles/manifest.hpp"
#include "worlddata/tiles/vector_math.hpp"
#include "worlddata/tiles/version_facts.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <functional>
#include <limits>
#include <memory>
#include <optional>
#include <ostream>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

#include <doctest/doctest.h>

namespace khaoz::worlddata::tiles::trace {
namespace {

constexpr std::uint32_t build_cover = 2, lay_lattice = 3, transform_cover = 4;

using axis_names = std::array<std::string_view, 3>;

template <class Visit>
void vector_fields(std::uint32_t id, const vec3& value, const axis_names& names, const Visit& visit) {
    visit(id, field_type::f32, names[0], value.x);
    visit(id + 1, field_type::f32, names[1], value.y);
    visit(id + 2, field_type::f32, names[2], value.z);
}

template <class Visit> void instance_fields(const cover_instance& row, float quality, const Visit& visit) {
    visit(10, field_type::u32, "layer", row.layer);
    visit(11, field_type::u32, "model", row.model);
    vector_fields(12, row.position, {"position.x", "position.y", "position.z"}, visit);
    vector_fields(15, row.normal, {"normal.x", "normal.y", "normal.z"}, visit);
    visit(18, field_type::f32, "scale", row.scale);
    visit(19, field_type::f32, "yaw_radians", row.yaw_radians);
    visit(20, field_type::f32, "thinning_rank", row.thinning_rank);
    visit(21, field_type::u8, "drawn", flag(row.thinning_rank < quality));
}

template <class Visit> void layer_fields(const cover_layer& row, const Visit& visit) {
    visit(30, field_type::u32, "model_offset", row.model_offset);
    visit(31, field_type::u32, "model_count", row.model_count);
    visit(32, field_type::u32, "instance_offset", row.instance_offset);
    visit(33, field_type::u32, "instance_count", row.instance_count);
}

/// The settings that a sample does not read.
void read_planting(row_reader& input, manifest_foliage& layer) {
    layer.id = std::string("cover");
    layer.seed = integer(input);
    layer.spacing = single(input);
    layer.scale_min = single(input);
    layer.scale_max = single(input);
    layer.root_offset = single(input);
    auto& models = layer.archetypes.emplace();
    for (auto left = input.count(8); left > 0; --left) {
        auto& model = models.emplace_back().emplace();
        model.id = read_text(input);
        model.weight = single(input);
    }
}

test::product_input read_planted_world(row_reader& input) {
    auto [world, layers] = read_cover_scene(input);
    for (auto& layer : layers)
        if (layer)
            read_planting(input, *layer);
    // Whether the captured build of the managed side has other rows, which only that side can tell.
    static_cast<void>(input.word());
    world.header.foliage_action = block_action::replace;
    world.header.foliage_layers = std::move(layers);
    return std::move(world);
}

/// Equal keys have one range and different ones have two.
void check_model_ranges(const cover_channel& channel) {
    for (const auto& left : channel.models)
        for (const auto& right : channel.models)
            CHECK((text_of(channel.text_utf16le, left) == text_of(channel.text_utf16le, right)) ==
                  (left.offset_bytes == right.offset_bytes && left.length_bytes == right.length_bytes));
}

struct batch_tables {
    text_table instances, layers, models;

    explicit batch_tables(std::uint32_t step)
        : instances(step, "instances"), layers(step, "layers"), models(step, "models") {}
};

void answer_batch(const tile_command& step, const std::shared_ptr<const version>& snapshot, row_reader& queries,
                  answer_rows rows, std::uint32_t answer, batch_tables& tables) {
    const auto rx = integer(queries), rz = integer(queries);
    const bool smooth = queries.word() != 0;
    const float quality = single(queries);
    const auto* state = admission_of(*snapshot);
    REQUIRE(state != nullptr);
    region_generations stamps{};
    region_read_refusal refusal{};
    REQUIRE(read_region_generations(version_lease(snapshot),
                                    {{rx, rz},
                                     0,
                                     smooth ? tile_channel::Cover : tile_channel::CoverFlat,
                                     state->lineage,
                                     binding_of(*snapshot)},
                                    stamps, refusal) == KHAOZ_OK);
    const auto channel =
        built<cover_channel>(*snapshot, product_need::catalog, {answer, {rx, rz}, 0},
                             [&](const product_view& view, std::uint64_t generation, region_coord region, std::int32_t,
                                 product_outcome& outcome) {
                                 return build_cover_channel(step.scope, view, generation, region, smooth, outcome);
                             });
    check_model_ranges(*channel);
    rows.count(1, channel->instances.size());
    rows.count(2, channel->layers.size());
    rows.count(3, channel->models.size());
    for (const auto& row : channel->instances)
        rows.add(tables.instances, [&](const auto& visit) { instance_fields(row, quality, visit); });
    for (const auto& row : channel->layers)
        rows.add(tables.layers, [&](const auto& visit) { layer_fields(row, visit); });
    for (const auto& key : channel->models)
        rows.add(tables.models, [&](const auto& visit) {
            visit(40, field_type::raw_utf16le, "key", text_of(channel->text_utf16le, key));
        });
}

void replay_batches(const tile_command& step, row_reader input, row_sink& sink) {
    replay_handover_versions(
        step, input, ground_world_bytes, read_planted_world,
        [&](const replay_versions& worlds, row_reader data) {
            manifest_frame rows;
            batch_tables tables(step.input.step);
            std::uint32_t answer = 0;
            for (const auto& world : worlds)
                for (row_reader queries(data.remaining()); !queries.remaining().empty(); ++answer)
                    answer_batch(step, world, queries, {rows, answer}, answer, tables);
            return rows.encode(step.input.step);
        },
        sink);
}

/// The addresses that a version with one layer gives to a region which it does not have.
void replay_lattices(const tile_command& step, row_reader& input, manifest_frame& rows) {
    constexpr std::uint8_t addresses = 0, empty = 1, refused = 2;
    text_table table(step.input.step, "lattices");
    const auto count = input.count(16);
    for (std::uint32_t answer = 0; answer < count; ++answer) {
        const auto rx = integer(input), rz = integer(input);
        const float tile_size = single(input);
        auto layer = test::cover::grass_on();
        layer.spacing = single(input);
        auto world = test::cover::planted_world({{0, 0}}, {layer});
        world.header.tile_size = tile_size;
        const auto lay = [&](const version& snapshot) {
            const auto view = product_view_of(snapshot, product_need::catalog);
            std::uint8_t state = refused;
            cover_lattice laid{0, 0, 0, 0};
            if (const auto block = refused_setting(step.scope, view, {rx, rz}))
                CHECK((block == tile_key(foliage_kind)));
            else {
                laid = required_row(lattice_over(step.scope, area_of(step.scope, view, {rx, rz}), layer.spacing));
                state = laid.last_x < laid.first_x ? empty : addresses;
            }
            return std::pair(state, laid);
        };
        test::product_document document;
        const auto publication = publish_trace_world(step, world, document);
        const auto [state, laid] = lay(*publication.snapshot);
        answer_rows(rows, answer).add(table, [&](const auto& visit) {
            visit(50, field_type::u8, "state", state);
            visit(51, field_type::i32, "first_x", laid.first_x);
            visit(52, field_type::i32, "last_x", laid.last_x);
            visit(53, field_type::i32, "first_z", laid.first_z);
            visit(54, field_type::i32, "last_z", laid.last_z);
        });
    }
}

vec3 read_vector(row_reader& input) {
    const float x = single(input), y = single(input), z = single(input);
    return {x, y, z};
}

/// The held matrices are the managed ones, so every element is equal.
void replay_transforms(const tile_command& step, row_reader& input, manifest_frame& rows) {
    constexpr std::array<std::array<std::string_view, 4>, 4> names{{{"m11", "m12", "m13", "m14"},
                                                                    {"m21", "m22", "m23", "m24"},
                                                                    {"m31", "m32", "m33", "m34"},
                                                                    {"m41", "m42", "m43", "m44"}}};
    text_table table(step.input.step, "matrices");
    const auto count = input.count(96);
    for (std::uint32_t answer = 0; answer < count; ++answer) {
        cover_instance row{};
        row.position = read_vector(input);
        row.normal = read_vector(input);
        row.scale = single(input);
        row.yaw_radians = single(input);
        world_matrix managed{};
        for (auto& line : managed.rows)
            for (auto& element : line)
                element = single(input);
        const auto matrix = cover_transform(step.scope, row);
        CHECK(matrix == managed);
        answer_rows(rows, answer).add(table, [&](const auto& visit) {
            for (std::uint32_t at = 0; at < 16; ++at)
                visit(60 + at, field_type::f32, names.at(at / 4).at(at % 4), matrix.rows.at(at / 4).at(at % 4));
        });
    }
}

} // namespace

void replay_cover_channels(const tile_command& step, row_sink& sink) {
    row_reader input(step.input.payload);
    const auto operation = input.word();
    manifest_frame rows;
    switch (operation) {
    case build_cover:
        REQUIRE(inventory_member(step.entry, "operation").string() == "build-cover");
        return replay_batches(step, input, sink);
    case lay_lattice:
        REQUIRE(inventory_member(step.entry, "operation").string() == "lay-lattice");
        replay_lattices(step, input, rows);
        break;
    default:
        REQUIRE(operation == transform_cover);
        REQUIRE(inventory_member(step.entry, "operation").string() == "transform-cover");
        replay_transforms(step, input, rows);
    }
    sink.append(step, rows.encode(step.input.step));
}

} // namespace khaoz::worlddata::tiles::trace

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;
namespace test = khaoz::test;
namespace cover = khaoz::test::cover;
using refused = region_read_refusal_reason;

constexpr float infinite = std::numeric_limits<float>::infinity(), largest = std::numeric_limits<float>::max(),
                smallest = std::numeric_limits<float>::denorm_min(),
                not_a_number = std::numeric_limits<float>::quiet_NaN();
constexpr region_coord home{0, 0}, west{-1, 0}, east{1, 0}, north{0, 1}, northeast{1, 1}, distant{3, 0},
    far_west{-3, 0};
constexpr std::size_t region_tiles = 4096;

constexpr block_key body_of(region_coord region) { return tile_key(region_kind, region); }

/// Changes the foliage past the writers, which let no null through.
version_lease redraft(const test::product_document& document, const std::function<void(foliage_rows&)>& change) {
    std::shared_ptr<khaoz::worlddata::document> writer;
    REQUIRE(acquire_document(document.token(), writer) == KHAOZ_OK);
    auto& drafted = writer->draft<tile_block<manifest>>(tile_key(foliage_kind), change_cause::edit).value;
    REQUIRE(drafted.foliage_layers.has_value());
    if (drafted.foliage_layers)
        change(*drafted.foliage_layers);
    return writer->publish();
}

/// The key that the check of one region gives. Nothing means that it passes.
std::optional<block_key> refused_key(const version_lease& snapshot, region_coord region) {
    const auto* state = admission_of(*snapshot);
    REQUIRE(state != nullptr);
    const region_read_request request{region, 0, tile_channel::Cover, state->lineage, binding_of(*snapshot)};
    std::optional<block_key> first;
    // A version remembers what it has proved, so it is asked twice.
    for (const bool again : {false, true}) {
        CAPTURE(again);
        region_read_refusal refusal{};
        region_generations stamps{};
        const auto status = read_region_generations(snapshot, request, stamps, refusal);
        const bool admitted = status == KHAOZ_OK;
        CHECK((admitted || status == KHAOZ_ERROR_INVALID_ARGUMENT));
        CHECK((refusal.reason == (admitted ? refused::None : refused::ManagedOnlyInputs)));
        CHECK(refusal.has_key != admitted);
        CHECK((refusal.request.region == (admitted ? home : region)));
        const auto key = refusal.has_key ? std::optional(refusal.offending_key) : std::nullopt;
        CHECK((!again || key == first));
        first = key;
    }
    return first;
}

std::optional<block_key> refused_key(const test::product_input& input, region_coord region = home) {
    test::product_document document;
    return refused_key(version_lease(document.publish_drafted(input).snapshot), region);
}

/// The change of a sound layer that has another one before it.
struct setting_case {
    std::string name;
    std::function<void(manifest_foliage&)> change;
    bool accepted = false;
};

void check_settings(const std::vector<setting_case>& cases) {
    for (const auto& [name, change, accepted] : cases) {
        CAPTURE(name);
        test::product_document document;
        static_cast<void>(document.publish(cover::planted_world({home}, {cover::grass_on()})));
        auto layer = cover::grass_on();
        change(layer);
        const auto key =
            refused_key(redraft(document, [&](foliage_rows& layers) { layers.emplace_back(layer); }), home);
        CHECK((key == (accepted ? std::nullopt : std::optional(tile_key(foliage_kind)))));
    }
}

auto raster(tile_dimensions size, std::size_t samples) {
    return [=](manifest_foliage& layer) {
        layer.width = size.x;
        layer.height = size.z;
        layer.density.emplace(samples, std::byte{255});
    };
}

auto models(std::vector<std::optional<foliage_archetype>> rows) {
    return [listed = std::move(rows)](manifest_foliage& layer) { layer.archetypes = listed; };
}

template <class Field> auto put(Field manifest_foliage::* field, const Field& value) {
    return [field, wanted = value](manifest_foliage& layer) { layer.*field = wanted; };
}

/// The corners are as far apart as the format allows, in no order.
test::product_input steepest_world(float tile_metres) {
    auto world = cover::planted_world({home}, {cover::grass_on()});
    world.header.tile_size = tile_metres;
    std::uint32_t state = 1;
    std::vector<std::int16_t> heights(region_tiles);
    for (auto& height : heights) {
        state = state * 1664525U + 1013904223U;
        height =
            (state >> 31U) != 0 ? std::numeric_limits<std::int16_t>::max() : std::numeric_limits<std::int16_t>::min();
    }
    world.residents.front().planes.front().heights.emplace(heights);
    return world;
}

/// How many smooth normals point down on and just beside both diagonals of every tile.
std::size_t downward_normals(const test::product_input& input) {
    test::product_document document;
    const auto snapshot = document.publish(input).snapshot;
    const khaoz::fp::FpScope scope;
    const auto view = product_view_of(*snapshot, product_need::catalog);
    const foliage_rows& layers = foliage_of(*snapshot);
    product_outcome outcome;
    const auto objects = collect_cover_objects(scope, view, layers, home, view.order, outcome);
    const cover_source source{required_row(layers.front()), objects.on(0), true};
    std::size_t downward = 0;
    for (std::size_t at = 0; at < region_tiles; ++at) {
        const std::size_t column = at % 64, row = at / 64;
        for (const planar_point on : {planar_point{0.25F, 0.25F}, planar_point{0.25F, 0.75F}, planar_point{0.5F, 0.5F}})
            for (const float beside : {-8e-6F, 0.0F, 8e-6F}) {
                const planar_point point{(static_cast<float>(column) + on.x) * view.geometry.tile_size,
                                         -(static_cast<float>(row) + on.z + beside) * view.geometry.tile_size};
                downward += cover_sampler(scope, view).sample(source, point, outcome).normal.y <= 0.0F ? 1U : 0U;
            }
    }
    REQUIRE_FALSE(outcome.failed());
    return downward;
}

/// Home, four of its neighbours, two regions outside its ring and a layer on each plane.
test::product_input wide_open_world() {
    return cover::planted_world({home, west, east, north, northeast, distant, far_west},
                                {cover::grass_on(), cover::grass_on(1)});
}

region_plane& plane_of(test::product_input& world, region_coord region, std::size_t plane = 0) {
    return std::ranges::find(world.residents, region, &test::region_draft::coord)->planes.at(plane);
}

void widen(test::product_input& world) { cover::layer_of(world).door_clearance = 100.0F; }

struct built_batch {
    std::shared_ptr<const cover_channel> channel;
    product_outcome outcome;
};

built_batch build(const std::shared_ptr<const version>& snapshot, region_coord region = home) {
    const khaoz::fp::FpScope scope;
    built_batch built;
    built.channel =
        build_cover_channel(scope, product_view_of(*snapshot, product_need::catalog), 1, region, true, built.outcome);
    return built;
}

/// Slopes, cuts and water that differ on both planes and go on past the region. The two sparse layers come first and
/// ask for the same tiles, one on each plane.
test::product_input uneven_world() {
    const auto spaced = [](std::int32_t plane, float spacing) {
        auto layer = cover::grass_on(plane);
        layer.spacing = spacing;
        layer.edge_fade = spacing < 1.0F ? 0.5F : 0.0F;
        return layer;
    };
    std::vector<region_coord> regions;
    for (std::int32_t rz = -1; rz <= 1; ++rz)
        for (std::int32_t rx = -1; rx <= 1; ++rx)
            regions.push_back({rx, rz});
    auto world = cover::planted_world(regions, {spaced(0, 9.0F), spaced(1, 9.0F), spaced(0, 0.5F), spaced(1, 0.5F)});
    std::uint32_t state = 1;
    const auto below = [&state](std::uint32_t limit) {
        state = state * 1664525U + 1013904223U;
        return (state >> 16U) % limit;
    };
    constexpr std::array<std::uint16_t, 4> overlays{0, 0, cover::soil_key, cover::water_key};
    for (auto& body : world.residents)
        for (auto& plane : body.planes) {
            std::vector<std::int16_t> heights(region_tiles);
            std::vector<std::uint16_t> overlay(region_tiles);
            std::vector<std::uint8_t> shape(region_tiles), rotation(region_tiles);
            for (std::size_t at = 0; at < region_tiles; ++at) {
                heights[at] = static_cast<std::int16_t>(below(300));
                overlay[at] = overlays.at(below(4));
                shape[at] = static_cast<std::uint8_t>(below(4));
                rotation[at] = static_cast<std::uint8_t>(below(4));
            }
            plane.heights.emplace(heights);
            plane.overlay.emplace(overlay);
            plane.overlay_shape.emplace(shape);
            plane.overlay_rotation.emplace(rotation);
        }
    return world;
}

/// SurfaceTransform of GroundCoverCandidateEvaluator.cs with every factor of its three products.
world_matrix managed_product(const khaoz::fp::FpScope& scope, const cover_instance& row) {
    const auto times = [](const world_matrix& left, const world_matrix& right) {
        world_matrix product{};
        for (std::size_t line = 0; line < 4; ++line)
            for (std::size_t column = 0; column < 4; ++column) {
                float sum = right.rows.at(0).at(column) * left.rows.at(line).at(0);
                for (std::size_t term = 1; term < 4; ++term)
                    sum = std::fma(right.rows.at(term).at(column), left.rows.at(line).at(term), sum);
                product.rows.at(line).at(column) = sum;
            }
        return product;
    };
    const float sine = math::sinf(row.yaw_radians), cosine = math::cosf(row.yaw_radians), size = row.scale;
    const auto &at = row.position, &up = row.normal;
    const vec3 reference = std::abs(up.y) > 0.999F ? vec3{0.0F, 0.0F, 1.0F} : vec3{0.0F, 1.0F, 0.0F};
    const auto right = normalize(scope, cross(scope, reference, up)),
               forward = normalize(scope, cross(scope, right, up));
    const world_matrix scaled{{{{size, 0, 0, 0}, {0, size, 0, 0}, {0, 0, size, 0}, {0, 0, 0, 1}}}};
    const world_matrix turned{{{{cosine, 0, -sine, 0}, {0, 1, 0, 0}, {sine, 0, cosine, 0}, {0, 0, 0, 1}}}};
    const world_matrix aligned{
        {{{right.x, right.y, right.z, 0}, {up.x, up.y, up.z, 0}, {forward.x, forward.y, forward.z, 0}, {0, 0, 0, 1}}}};
    const world_matrix moved{{{{1, 0, 0, 0}, {0, 1, 0, 0}, {0, 0, 1, 0}, {at.x, at.y, at.z, 1}}}};
    return times(times(times(scaled, turned), aligned), moved);
}

bool is_finite(const world_matrix& matrix) {
    return std::ranges::all_of(matrix.rows, [](const auto& row) {
        return std::ranges::all_of(row, [](float element) { return std::isfinite(element); });
    });
}

/// Tells a negative zero from a positive one. Every NaN is the same.
bool same_elements(const world_matrix& left, const world_matrix& right) {
    return std::ranges::equal(left.rows, right.rows, [](const auto& row, const auto& other) {
        return std::ranges::equal(row, other, [](float one, float two) {
            return std::bit_cast<std::uint32_t>(one) == std::bit_cast<std::uint32_t>(two) ||
                   (std::isnan(one) && std::isnan(two));
        });
    });
}

} // namespace

TEST_SUITE("tiles_cover_channel") {
    TEST_CASE("APlantMatrixHasTheBitsOfTheWholeProduct") {
        constexpr float turn = 6.2831855F;
        constexpr std::array scales{1.0F,     0.8F,   1000.0F, 0.0F,    -0.0F,    -1.5F,
                                    smallest, 1e-30F, 1.0e30F, largest, infinite, not_a_number};
        constexpr std::array yaws{0.0F, -0.0F, smallest, 0.7853982F, 1.5707964F, 2.5F,     3.1415927F,  4.0F,
                                  5.5F, turn,  -1.0F,    1e6F,       largest,    infinite, not_a_number};
        const float threshold = 0.999F;
        const std::vector<vec3> normals{{0.0F, 1.0F, 0.0F},
                                        {-0.0F, 1.0F, -0.0F},
                                        {0.0F, -1.0F, 0.0F},
                                        {0.0447F, threshold, 0.0F},
                                        {0.0447F, std::nextafter(threshold, 1.0F), 0.0F},
                                        {0.0F, threshold, -0.0447F},
                                        {0.70710677F, 0.70710677F, 0.0F},
                                        {0.0F, 0.70710677F, -0.70710677F},
                                        {-0.8017837F, 0.26726124F, 0.5345225F},
                                        {-0.43643578F, 0.8728716F, 0.21821789F},
                                        {3.0F, 4.0F, -5.0F},
                                        {smallest, 0.5F, -smallest},
                                        {0.0F, 0.0F, 0.0F},
                                        {largest, 1.0F, 0.0F},
                                        {infinite, 1.0F, 0.0F},
                                        {0.0F, not_a_number, 1.0F}};
        const std::vector<vec3> positions{{12.5F, 0.5F, -30.25F},
                                          {-0.0F, 0.0F, -smallest},
                                          {largest, -largest, 1.0F},
                                          {1.0F, infinite, 2.0F},
                                          {-infinite, 0.0F, not_a_number}};
        const khaoz::fp::FpScope scope;
        std::size_t finite = 0, different = 0;
        for (const float scale : scales)
            for (const float yaw : yaws)
                for (const auto& normal : normals)
                    for (const auto& position : positions) {
                        cover_instance row{};
                        row.position = position;
                        row.normal = normal;
                        row.scale = scale;
                        row.yaw_radians = yaw;
                        const auto whole = managed_product(scope, row);
                        finite += is_finite(whole) ? 1U : 0U;
                        different += same_elements(cover_transform(scope, row), whole) ? 0U : 1U;
                    }
        CHECK(different == 0);
        // Rows of both kinds.
        CHECK((finite > 1000 && finite + 1000 < scales.size() * yaws.size() * normals.size() * positions.size()));
    }

    TEST_CASE("APlantOfABatchIsTheSampleTakenAlone") {
        test::product_document document;
        const auto world = document.publish(uneven_world());
        const khaoz::fp::FpScope scope;
        const test::channels::row_source from(scope, *world.snapshot);
        const auto& layers = foliage_of(*world.snapshot);
        product_outcome outcome;
        const auto objects = collect_cover_objects(scope, from.view, layers, home, from.view.order, outcome);
        const auto expected = test::channels::plants_over(from, home);
        for (const bool smooth : {true, false}) {
            CAPTURE(smooth);
            const auto channel = build_cover_channel(scope, from.view, 1, home, smooth, outcome);
            REQUIRE((channel != nullptr));
            for (const auto& layer : channel->layers)
                CHECK(layer.instance_count > 0);
            std::vector<test::channels::plant_place> planted;
            std::size_t different = 0;
            for (const auto& row : channel->instances) {
                planted.push_back({row.layer, row.position.x, row.position.z});
                const auto& layer = required_row(layers.at(row.layer));
                const auto alone =
                    cover_sampler(scope, from.view)
                        .sample({layer, objects.on(layer.plane), smooth}, {row.position.x, row.position.z}, outcome);
                const auto normal = terrain::normalize_dotnet({alone.normal.x, alone.normal.y, alone.normal.z});
                different += row.position.y != alone.height || row.normal != vec3{normal.x, normal.y, normal.z};
            }
            CHECK((planted == expected));
            CHECK(different == 0);
        }
        CHECK_FALSE(outcome.failed());
    }

    TEST_CASE("ASampleReadsOnlyTheCornersOfItsTriangle") {
        // Tile 63, 63 is cut from southwest to northeast. Three of its corners belong to other regions, whose layers
        // end behind the heights that the cut itself needs.
        constexpr planar_point southeast{63.75F, -63.25F}, northwest{63.25F, -63.75F};
        const auto world_with = [](std::size_t northern_heights, std::size_t northeastern_heights) {
            auto world = wide_open_world();
            plane_of(world, north).heights.emplace(northern_heights);
            plane_of(world, northeast).heights.emplace(northeastern_heights);
            return world;
        };
        test::product_document document;
        const khaoz::fp::FpScope scope;
        const auto check = [&](const test::product_input& input, planar_point at,
                               std::optional<std::pair<region_coord, std::uint32_t>> missing) {
            CAPTURE(at.x);
            const auto snapshot = document.publish_drafted(input).snapshot;
            const auto view = product_view_of(*snapshot, product_need::catalog);
            const foliage_rows& layers = foliage_of(*snapshot);
            product_outcome searched;
            const auto objects = collect_cover_objects(scope, view, layers, home, view.order, searched);
            cover_sampler sampler(scope, view);
            for (const bool smooth : {false, true, true}) {
                CAPTURE(smooth);
                product_outcome outcome;
                static_cast<void>(sampler.sample({required_row(layers.front()), objects.on(0), smooth}, at, outcome));
                CHECK(outcome.failed() == (smooth && missing));
                if (smooth && missing) {
                    CHECK(outcome.kind == KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE);
                    CHECK((outcome.region == missing->first && outcome.index == missing->second));
                }
            }
        };
        // Only the normal of the northwestern corner asks for the second row of the northern region.
        const auto northern = world_with(64, region_tiles);
        check(northern, southeast, std::nullopt);
        check(northern, northwest, std::pair(north, 127U));
        // The triangle names the northeastern corner first.
        check(world_with(64, 1), northwest, std::pair(northeast, 1U));
    }

    TEST_CASE("ALayerIsCheckedAsItsConstructorDoes") {
        SUBCASE("names and planes") {
            check_settings({
                {"no id", put(&manifest_foliage::id, nullable_manifest_text{})},
                {"an empty id", put(&manifest_foliage::id, nullable_manifest_text{std::string{}})},
                {"a blank id", put(&manifest_foliage::id, nullable_manifest_text{std::string(" \t\xe2\x80\x83")})},
                {"blank units", put(&manifest_foliage::id, nullable_manifest_text{std::u16string{0x3000, 0x85}})},
                {"a lone surrogate", put(&manifest_foliage::id, nullable_manifest_text{std::u16string{0xd800}}), true},
                {"the last plane", put(&manifest_foliage::plane, 1), true},
                {"the plane behind it", put(&manifest_foliage::plane, 2)},
                {"a negative plane", put(&manifest_foliage::plane, -1)},
            });
        }
        SUBCASE("the raster") {
            check_settings({
                {"the farthest origin", put(&manifest_foliage::origin_x, -largest), true},
                {"no western origin", put(&manifest_foliage::origin_x, infinite)},
                {"no southern origin", put(&manifest_foliage::origin_z, not_a_number)},
                {"the smallest cell", put(&manifest_foliage::cell_size, smallest), true},
                {"no cell", put(&manifest_foliage::cell_size, 0.0F)},
                {"an endless cell", put(&manifest_foliage::cell_size, infinite)},
                {"one sample", raster({1, 1}, 1), true},
                {"no column", raster({0, 1}, 0)},
                {"no row", raster({1, 0}, 0)},
                {"two negative sides", raster({-1, -1}, 1)},
                {"the most samples", raster({4096, 4096}, 16'777'216), true},
                {"a row of samples more", raster({4096, 4097}, 16'781'312)},
                {"a sample too few", raster({3, 2}, 5)},
                {"a sample too many", raster({3, 2}, 7)},
                {"no samples", [](manifest_foliage& layer) { layer.density.reset(); }},
                {"a void underlay", [](manifest_foliage& layer) { layer.allowed_underlays = {cover::soil_key, 0}; }},
            });
        }
        SUBCASE("the plants") {
            check_settings({
                {"no spacing", put(&manifest_foliage::spacing, 0.0F)},
                {"a negative spacing", put(&manifest_foliage::spacing, -1.0F)},
                {"an endless spacing", put(&manifest_foliage::spacing, infinite)},
                {"the largest spacing", put(&manifest_foliage::spacing, largest), true},
                {"the smallest scale", put(&manifest_foliage::scale_min, smallest), true},
                {"no scale", put(&manifest_foliage::scale_min, 0.0F)},
                {"a scale out of order", put(&manifest_foliage::scale_max, std::nextafter(1.0F, 0.0F))},
                {"an endless scale", put(&manifest_foliage::scale_max, infinite)},
                {"the lowest root", put(&manifest_foliage::root_offset, -largest), true},
                {"no root", put(&manifest_foliage::root_offset, not_a_number)},
                {"a negative zero before doors", put(&manifest_foliage::door_clearance, -0.0F), true},
                {"a negative clearance", put(&manifest_foliage::door_clearance, -smallest)},
                {"an endless clearance", put(&manifest_foliage::door_clearance, infinite)},
                {"the widest fade", put(&manifest_foliage::edge_fade, largest), true},
                {"a negative fade", put(&manifest_foliage::edge_fade, -smallest)},
                {"an endless fade", put(&manifest_foliage::edge_fade, infinite)},
            });
        }
        SUBCASE("the models") {
            const auto weighing = [](float weight) { return cover::model_of(std::string("grass"), weight); };
            check_settings({
                {"no list", [](manifest_foliage& layer) { layer.archetypes.reset(); }},
                {"no model", models({})},
                {"a null model", models({weighing(1.0F), std::nullopt})},
                {"a model without a key", models({foliage_archetype{std::nullopt, 1.0F}})},
                {"a blank key", models({cover::model_of(std::string(" "))})},
                {"one key in two forms", models({cover::model_of(std::string("gr\xc3\xa4s")), weighing(1.0F),
                                                 cover::model_of(std::u16string{u'g', u'r', 0xe4, u's'})})},
                {"keys in two cases", models({weighing(1.0F), cover::model_of(std::string("Grass"))}), true},
                {"the smallest weight", models({weighing(smallest)}), true},
                {"no weight", models({weighing(0.0F)})},
                {"an endless weight", models({weighing(infinite)})},
                {"the largest weight", models({weighing(largest)}), true},
                {"two of them", models({weighing(largest), cover::model_of(std::string("fern"), largest)})},
            });
        }
        SUBCASE("a null layer") {
            test::product_document document;
            static_cast<void>(document.publish(wide_open_world()));
            const auto snapshot = redraft(document, [](foliage_rows& layers) { layers.emplace_back(); });
            CHECK((refused_key(snapshot, home) == tile_key(foliage_kind)));
            product_outcome outcome;
            const khaoz::fp::FpScope scope;
            const auto view = product_view_of(*snapshot, product_need::catalog);
            CHECK((build_cover_channel(scope, view, 1, home, true, outcome) == nullptr));
            CHECK(outcome.kind == KHAOZ_TILES_OUTCOME_INVALID_OPERATION);
        }
    }

    TEST_CASE("NoSmoothNormalPointsDownFromTheSmallestTileOn") {
        CHECK(downward_normals(steepest_world(0.01F)) == 0);
        // So the ground above has the points that make one.
        CHECK(downward_normals(steepest_world(0.001F)) != 0);
    }

    TEST_CASE("TheTileSizeComesBeforeTheLayers") {
        for (const auto& [metres, accepted] :
             std::array<std::pair<float, bool>, 7>{{{0.01F, true},
                                                    {std::nextafter(0.01F, 0.0F), false},
                                                    {1000.0F, true},
                                                    {std::nextafter(1000.0F, infinite), false},
                                                    {0.0F, false},
                                                    {-1.0F, false},
                                                    {not_a_number, false}}}) {
            CAPTURE(metres);
            for (const bool sound : {true, false}) {
                CAPTURE(sound);
                auto layer = cover::grass_on();
                layer.spacing = sound ? 100.0F : 0.0F;
                auto world = cover::planted_world({home}, {layer});
                world.header.tile_size = metres;
                const auto refused = refused_key(world);
                CHECK(refused.has_value() != (accepted && sound));
                if (refused)
                    CHECK((*refused == tile_key(accepted ? foliage_kind : geometry_kind)));
            }
        }
    }

    TEST_CASE("TheFirstUnreadableRegionIsNamedAfterTheSettings") {
        struct unreadable_case {
            std::string name;
            std::function<void(test::product_input&)> change;
            std::optional<region_coord> expected = std::nullopt;
        };
        const auto cut = [](region_coord region, auto layer, std::size_t plane = 0) {
            return
                [=](test::product_input& world) { (plane_of(world, region, plane).*layer).emplace(region_tiles - 1); };
        };
        const auto both = [](auto first, auto second) {
            return [=](test::product_input& world) {
                first(world);
                second(world);
            };
        };
        const auto only_above = [](test::product_input& world) {
            world.header.foliage_layers->erase(world.header.foliage_layers->begin());
        };
        const auto no_layers = [](test::product_input& world) { world.header.foliage_layers->clear(); };
        const auto broken_everywhere =
            both(cut(home, &region_plane::heights), [](test::product_input& world) { world.header.tile_size = 0.0F; });
        const std::vector<unreadable_case> cases{
            {"nothing", [](test::product_input&) {}},
            {"heights", cut(home, &region_plane::heights), home},
            {"underlay", cut(home, &region_plane::underlay), home},
            {"overlay", cut(home, &region_plane::overlay), home},
            {"shape", cut(home, &region_plane::overlay_shape), home},
            {"rotation", cut(home, &region_plane::overlay_rotation), home},
            {"settings on the plane of the second layer", cut(home, &region_plane::settings, 1), home},
            {"more values than tiles",
             [](test::product_input& world) { plane_of(world, home).settings.emplace(region_tiles + 1); }},
            {"heights under the only layer", both(only_above, cut(home, &region_plane::heights)), home},
            {"an underlay below the only layer", both(only_above, cut(home, &region_plane::underlay))},
            {"a neighbour", cut(northeast, &region_plane::overlay), northeast},
            {"a region outside the ring", cut(distant, &region_plane::overlay)},
            {"the same while every region counts", both(cut(distant, &region_plane::overlay), widen), distant},
            {"two regions of one column", both(cut(north, &region_plane::overlay), cut(home, &region_plane::overlay)),
             home},
            {"no layers", both(broken_everywhere, no_layers)},
        };
        for (const auto& [name, change, expected] : cases) {
            CAPTURE(name);
            auto world = wide_open_world();
            change(world);
            CHECK((refused_key(world) == (expected ? std::optional(body_of(*expected)) : std::nullopt)));
        }
        auto bad_layer = wide_open_world();
        cut(home, &region_plane::overlay)(bad_layer);
        cover::layer_of(bad_layer, 1).spacing = 0.0F;
        CHECK((refused_key(bad_layer) == tile_key(foliage_kind)));
    }

    TEST_CASE("TheRingIsEnoughOnlyInsideTheBound") {
        const auto names_every = [](const test::product_input& input, region_coord region) {
            test::product_document document;
            const auto world = document.publish(input);
            const khaoz::fp::FpScope scope;
            bool every = false;
            for (const auto channel : {tile_channel::Cover, tile_channel::CoverFlat}) {
                const auto inputs = inputs_of(scope, *world.snapshot, region, channel);
                CHECK((inputs.geometry && inputs.catalog && inputs.strays && inputs.foliage && !inputs.sources));
                every = inputs.regions.holds_every();
                const auto ring = ring_around(region);
                CHECK((every || std::ranges::equal(inputs.regions.named(), ring.named())));
            }
            return every;
        };
        const auto world = wide_open_world();
        for (const auto& [axis, every] : std::array<std::pair<std::int32_t, bool>, 4>{
                 {{32768, false}, {32769, true}, {-32768, false}, {-32769, true}}}) {
            CAPTURE(axis);
            CHECK(names_every(world, {axis, 0}) == every);
            CHECK(names_every(world, {0, axis}) == every);
        }
        auto wide = world;
        widen(wide);
        CHECK(names_every(wide, home));
        // No ring names the region that stores an object of another one.
        auto stray = world;
        std::ranges::find(stray.residents, distant, &test::region_draft::coord)
            ->objects.emplace_back(test::stored_object("oak", {900, 900, 0}));
        CHECK(names_every(stray, home));
    }

    TEST_CASE("ABatchOfUncheckedValuesFails") {
        const auto failure_of = [](auto change) {
            auto world = wide_open_world();
            change(world);
            test::product_document document;
            const auto built = build(document.publish_drafted(world).snapshot);
            CHECK((built.channel == nullptr));
            return built.outcome;
        };
        using world_input = test::product_input;
        CHECK(failure_of([](world_input& world) { cover::layer_of(world, 1).spacing = 0.0F; }).kind ==
              KHAOZ_TILES_OUTCOME_INVALID_OPERATION);
        CHECK(failure_of([](world_input& world) { world.header.tile_size = 0.0F; }).kind ==
              KHAOZ_TILES_OUTCOME_INVALID_OPERATION);
        const auto cut =
            failure_of([](world_input& world) { plane_of(world, home, 1).underlay.emplace(1, cover::soil_key); });
        CHECK(cut.kind == KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE);
        CHECK((cut.region == home && cut.plane == 1));
    }

    TEST_CASE("OneKeyInTwoFormsHasOneRange") {
        auto first = cover::grass_on(), second = cover::grass_on(1);
        models({cover::model_of(std::string("gr\xc3\xa4s")), cover::model_of(std::string("fern"))})(first);
        models({cover::model_of(std::string("fern")), cover::model_of(std::u16string{u'g', u'r', 0xe4, u's'})})(second);
        test::product_document document;
        const auto built = build(document.publish(cover::planted_world({home}, {first, second})).snapshot);
        REQUIRE((built.channel != nullptr));
        const auto keys = built.channel->models;
        REQUIRE(keys.size() == 4);
        CHECK(keys[0].offset_bytes == keys[3].offset_bytes);
        CHECK(keys[1].offset_bytes == keys[2].offset_bytes);
        CHECK(keys[0].offset_bytes != keys[1].offset_bytes);
        CHECK(built.channel->text_utf16le.size() == 16);
    }

    TEST_CASE("AHeldBatchIsCurrentAgainAfterARepair") {
        test::product_document document;
        auto world = wide_open_world();
        tile_product_cache cache;
        // Null for a refused read.
        const auto read = [&](bool wrong_binding = false) {
            const auto publication = document.publish_drafted(world);
            world.same_catalog = true;
            auto context = publication.context;
            if (wrong_binding)
                ++context.expected_binding;
            tile_region_products products;
            region_read_refusal refusal{};
            const auto status = read_region_products(cache, version_lease(publication.snapshot),
                                                     test::channels::request_of(context, home, 0, tile_channel::Cover),
                                                     products, refusal);
            CHECK((status == KHAOZ_OK) == (refusal.reason == refused::None));
            if (wrong_binding)
                CHECK(refusal.reason == refused::WrongCatalog);
            return products.cover;
        };
        const auto first = read();
        REQUIRE((first != nullptr));

        plane_of(world, distant).overlay.emplace(1);
        CHECK((read(true) == nullptr));
        CHECK((read() == first));

        auto& last = cover::layer_of(world, 1);
        last.spacing = 0.0F;
        CHECK((read() == nullptr));
        last.spacing = 2.0F;
        const auto repaired = read();
        REQUIRE((repaired != nullptr));
        CHECK(repaired->generation > first->generation);
        CHECK(std::ranges::equal(repaired->instances, first->instances));
        CHECK(std::ranges::equal(repaired->layers, first->layers));
    }
}
