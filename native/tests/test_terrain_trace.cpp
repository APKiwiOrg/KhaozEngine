#include "khaoz/khaoz_terrain.h"
#include "worldstore_test_document.hpp"

#include <array>
#include <bit>
#include <cmath>
#include <cstdint>
#include <fstream>
#include <iomanip>
#include <limits>
#include <sstream>
#include <string>
#include <string_view>
#include <vector>

namespace {

constexpr float infinity = std::numeric_limits<float>::infinity();
constexpr float largest = std::numeric_limits<float>::max();
constexpr uint32_t field_channels = static_cast<uint32_t>(KHAOZ_TERRAIN_HEIGHT) | KHAOZ_TERRAIN_NORMAL |
                                    KHAOZ_TERRAIN_WEIGHTS | KHAOZ_TERRAIN_WATER_LEVEL;
constexpr uint32_t ground_channels =
    static_cast<uint32_t>(KHAOZ_TERRAIN_GROUND_HEIGHT) | KHAOZ_TERRAIN_GROUND_NORMAL | KHAOZ_TERRAIN_GROUND_WALKABLE;

uint32_t read_word(std::istream& input) {
    uint32_t word = 0;
    for (uint32_t shift = 0; shift < 32; shift += 8) {
        const int byte = input.get();
        REQUIRE(byte != std::char_traits<char>::eof());
        word |= static_cast<uint32_t>(byte) << shift;
    }
    return word;
}

struct trace_input {
    int32_t seed{};
    float x{};
    float z{};
    float west{};
    float east{};
    float edited_east{};
    float slope{};
    float ray_origin_y{};
    float ray_distance{};
    float cover_spacing{};
    float density{};
};

trace_input load_input() {
    std::ifstream input("fixtures/terrain/terrain.trace", std::ios::binary);
    REQUIRE(input.good());
    REQUIRE(read_word(input) == 0x3154454bu);
    const auto read_float = [&] { return std::bit_cast<float>(read_word(input)); };
    const trace_input result{std::bit_cast<int32_t>(read_word(input)),
                             read_float(),
                             read_float(),
                             read_float(),
                             read_float(),
                             read_float(),
                             read_float(),
                             read_float(),
                             read_float(),
                             read_float(),
                             read_float()};
    REQUIRE(input.get() == std::char_traits<char>::eof());
    return result;
}

class trace_rows {
  public:
    trace_rows() {
        REQUIRE(expected_.good());
        REQUIRE(bytes_.good());
        std::string digest;
        REQUIRE(static_cast<bool>(std::getline(expected_, digest)));
    }

    void step(std::string_view name) { step_ = name; }

    void scalar(std::string_view field, float value) {
        word(field, std::isnan(value) ? 0x7fc00000u : std::bit_cast<uint32_t>(value));
    }

    void word(std::string_view field, uint32_t value) {
        std::ostringstream actual;
        actual << step_ << ' ' << field << ' ' << std::setfill('0') << std::setw(8) << std::hex << value;
        std::string expected;
        REQUIRE_MESSAGE(static_cast<bool>(std::getline(expected_, expected)), "Missing expected row: ", actual.str());
        REQUIRE_MESSAGE(expected == actual.str(), "Expected ", expected, ", got ", actual.str());
        for (uint32_t shift = 0; shift < 32; shift += 8)
            bytes_.put(static_cast<char>((value >> shift) & 0xffu));
    }

    void vector(std::string_view field, khaoz_terrain_vec3 value) {
        const std::string name(field);
        scalar(name + ".x", value.x);
        scalar(name + ".y", value.y);
        scalar(name + ".z", value.z);
    }

    void placement(const khaoz_terrain_placement& value) {
        word("model", value.id_index);
        vector("position", {value.x, value.y, value.z});
        scalar("scale", value.scale);
        scalar("yaw", value.yaw);
        word("variant", static_cast<uint32_t>(value.variant));
    }

    void finish() {
        REQUIRE(expected_.get() == std::char_traits<char>::eof());
        bytes_.close();
        REQUIRE(bytes_.good());
    }

  private:
    std::ifstream expected_{"fixtures/terrain/terrain.expected"};
    std::ofstream bytes_{"terrain.actual.bin", std::ios::binary};
    std::string_view step_;
};

void set_config(khaoz_worldstore_token token, const trace_input& input) {
    const std::array bands{khaoz_terrain_biome_band{-infinity, 0.5f, 3, 2, 1, {}},
                           khaoz_terrain_biome_band{-0.5f, infinity, 7, 1, 0, {}}};
    const khaoz_terrain_feature ridge{KHAOZ_TERRAIN_RIDGE, {.ridge = {0, 0, 3, 4, 3, 2, 0, 0}}};
    khaoz_terrain_config_desc desc{};
    desc.byte_size = sizeof(desc);
    desc.abi_version = khaoz_native_abi_version();
    desc.seed = input.seed;
    desc.detail_octaves = 4;
    desc.water_level = -3;
    desc.biome_blend = 1;
    desc.gentle_frequency = 0.02f;
    desc.gentle_amplitude = 1.5f;
    desc.detail_frequency = 0.03f;
    desc.bands = bands.data();
    desc.band_count = static_cast<uint32_t>(bands.size());
    desc.features = &ridge;
    desc.feature_count = 1;
    REQUIRE(khaoz_terrain_set_config(token, &desc) == KHAOZ_OK);
}

void load_sculpt(khaoz_worldstore_token token, const trace_input& input) {
    std::array<khaoz_terrain_sculpt_tile, 2> tiles{};
    tiles[0].tile_x = -1;
    tiles[0].tile_z = -1;
    tiles[0].deltas[1023] = input.west;
    tiles[1].deltas[0] = input.east;
    khaoz_terrain_sculpt_patch_desc patch{};
    patch.byte_size = sizeof(patch);
    patch.abi_version = khaoz_native_abi_version();
    patch.cell_size = 0.5f;
    patch.upserts = tiles.data();
    patch.upsert_count = static_cast<uint32_t>(tiles.size());
    REQUIRE(khaoz_terrain_patch_sculpt(token, &patch) == KHAOZ_OK);
}

void edit_sculpt(khaoz_worldstore_token token, const trace_input& input) {
    const khaoz_terrain_tile_coord removal{-1, -1};
    khaoz_terrain_sculpt_tile tile{};
    tile.deltas[0] = input.edited_east;
    khaoz_terrain_sculpt_patch_desc patch{};
    patch.byte_size = sizeof(patch);
    patch.abi_version = khaoz_native_abi_version();
    patch.cell_size = 0.5f;
    patch.removals = &removal;
    patch.removal_count = 1;
    patch.upserts = &tile;
    patch.upsert_count = 1;
    REQUIRE(khaoz_terrain_patch_sculpt(token, &patch) == KHAOZ_OK);
}

void sample_field(trace_rows& trace, khaoz_worldstore_token token, const trace_input& input) {
    khaoz_terrain_field_sample sample{};
    REQUIRE(khaoz_terrain_sample_field(token, input.x, input.z, field_channels, &sample) == KHAOZ_OK);
    trace.scalar("height", sample.height);
    trace.scalar("water", sample.water_level);
    trace.vector("normal", sample.normal);
    trace.word("biome", sample.weights.dominant);
    for (std::size_t i = 0; i < std::size(sample.weights.shares); ++i)
        trace.scalar("share" + std::to_string(i), sample.weights.shares[i]);
}

void sample_ground(trace_rows& trace, khaoz_worldstore_token token, const trace_input& input) {
    khaoz_terrain_ground_sample sample{};
    REQUIRE(khaoz_terrain_ground(token, input.x, input.z, input.slope, ground_channels, &sample) == KHAOZ_OK);
    trace.scalar("height", sample.height);
    trace.vector("normal", sample.normal);
    trace.word("walkable", sample.walkable);
}

void raycast(trace_rows& trace, khaoz_worldstore_token token, const trace_input& input) {
    khaoz_terrain_ray_desc ray{};
    ray.byte_size = sizeof(ray);
    ray.abi_version = khaoz_native_abi_version();
    ray.origin = {input.x, input.ray_origin_y, input.z};
    ray.direction = {0.125f, -1, 0.0625f};
    ray.max_distance = input.ray_distance;
    ray.step = 0.25f;
    ray.bisect_iterations = 24;
    khaoz_terrain_ray_hit hit{};
    REQUIRE(khaoz_terrain_raycast(token, &ray, &hit) == KHAOZ_OK);
    trace.word("hit", hit.hit);
    trace.vector("position", hit.position);
}

void scatter(trace_rows& trace, khaoz_worldstore_token token, const trace_input& input) {
    const std::array kinds{khaoz_terrain_prop_kind{0, 3}, khaoz_terrain_prop_kind{1, 1}};
    const std::array rules{khaoz_terrain_biome_rule{1, {}, 1, 0, 2}, khaoz_terrain_biome_rule{0, {}, 1, 0, 2}};
    khaoz_terrain_scatter_desc desc{};
    desc.byte_size = sizeof(desc);
    desc.abi_version = khaoz_native_abi_version();
    desc.seed = input.seed;
    desc.cell_size = 2;
    desc.jitter = 0.25f;
    desc.scale_min = 0.8f;
    desc.scale_max = 1.35f;
    desc.min_x = -2;
    desc.min_z = -1;
    desc.max_x = 2;
    desc.max_z = 1;
    desc.kinds = kinds.data();
    desc.kind_count = static_cast<uint32_t>(kinds.size());
    desc.biomes = rules.data();
    desc.biome_count = static_cast<uint32_t>(rules.size());

    khaoz_worldstore_lease_info info{};
    REQUIRE(khaoz_worldstore_lease_current(token, &info) == KHAOZ_OK);
    std::array<khaoz_terrain_placement, 2> placements{};
    khaoz_worldstore_change_counts counts{};
    const auto status =
        khaoz_terrain_scatter(info.lease, &desc, placements.data(), static_cast<uint32_t>(placements.size()), &counts);
    REQUIRE(khaoz_worldstore_release_lease(info.lease) == KHAOZ_OK);
    REQUIRE(status == KHAOZ_OK);
    trace.word("count", counts.written);
    for (uint32_t i = 0; i < counts.written; ++i)
        trace.placement(placements[i]);
}

void cover(trace_rows& trace, const trace_input& input) {
    khaoz_terrain_candidate candidate{};
    REQUIRE(khaoz_terrain_cover_candidate(-2, 1, input.seed, input.cover_spacing, &candidate) == KHAOZ_OK);
    trace.scalar("world.x", candidate.world_x);
    trace.scalar("world.z", candidate.world_z);
    trace.scalar("jitter.x", candidate.jitter_x);
    trace.scalar("jitter.z", candidate.jitter_z);
    constexpr std::array<std::string_view, 5> names{"channel.density", "channel.model", "channel.scale", "channel.yaw",
                                                    "channel.rank"};
    for (std::size_t i = 0; i < names.size(); ++i) {
        float value{};
        REQUIRE(khaoz_terrain_cover_channel(candidate.x, candidate.z, candidate.seed, static_cast<int32_t>(i) + 2,
                                            &value) == KHAOZ_OK);
        trace.scalar(names[i], value);
    }

    const std::array weights{3.0f, 1.0f};
    khaoz_terrain_cover_desc desc{};
    desc.byte_size = sizeof(desc);
    desc.abi_version = khaoz_native_abi_version();
    desc.scale_min = 0.5f;
    desc.scale_max = 2;
    desc.root_offset = 0.25f;
    desc.total_weight = 4;
    desc.model_weights = weights.data();
    desc.model_count = static_cast<uint32_t>(weights.size());
    const khaoz_terrain_cover_surface surface{1, {}, 2, input.density, {0.125f, 2, -0.25f}};
    khaoz_terrain_cover_decision decision{};
    REQUIRE(khaoz_terrain_cover_decide(&desc, &candidate, &surface, &decision) == KHAOZ_OK);
    trace.word("decision", decision.kind);
    if (decision.kind == KHAOZ_TERRAIN_COVER_ACCEPTED)
        trace.placement({decision.model_index, decision.position.x, decision.position.y, decision.position.z,
                         decision.scale, decision.yaw, 0});
    trace.scalar("rank", decision.rank);
}

} // namespace

TEST_SUITE("terrain_trace") {
    TEST_CASE("TerrainTraceMatchesGolden") {
        const trace_input input = load_input();
        trace_rows trace;
        const khaoz::test::OwnedWorldDocument document;
        set_config(document.token, input);
        load_sculpt(document.token, input);

        trace.step("noise");
        trace.scalar("value", khaoz_terrain_value_noise(input.x, input.z, input.seed));
        trace.scalar("fbm", khaoz_terrain_fbm(input.x, input.z, input.seed, 4, 2, 0.5f));
        trace.scalar("nan", khaoz_terrain_smooth_step(-largest, largest, largest));
        trace.step("field");
        sample_field(trace, document.token, input);
        trace.step("collision");
        sample_ground(trace, document.token, input);
        trace.step("raycast");
        raycast(trace, document.token, input);
        trace.step("scatter");
        scatter(trace, document.token, input);
        trace.step("cover");
        cover(trace, input);
        edit_sculpt(document.token, input);
        trace.step("edited-seam");
        sample_field(trace, document.token, input);
        trace.finish();
    }
}
