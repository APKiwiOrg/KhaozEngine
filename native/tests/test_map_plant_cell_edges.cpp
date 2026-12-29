#include "common/fp_scope.hpp"
#include "map_ground_trace.hpp"
#include "worlddata/map/patch_storage.hpp"
#include "worlddata/map/plant_ground.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cmath>
#include <fstream>
#include <limits>
#include <map>
#include <memory>
#include <ostream>
#include <string>
#include <string_view>
#include <vector>

namespace {
namespace map = khaoz::worlddata::map;
namespace foliage = map::foliage;

constexpr std::string_view edge_floor = "yard";
constexpr map::patch_key_view topology_key{edge_floor, 0, 0};
constexpr map::record_ref outer_ref{"outside", topology_key}, inner_ref{"inside", topology_key},
    mouth_ref{"portal", topology_key}, hole_ref{"opening", topology_key}, shaft_ref{"link", topology_key};
constexpr std::array<std::int32_t, 1> link_cells{5 * 64 + 3};
constexpr std::array<map::water_rect, 1> wall_room{{{1, 1, 5, 3}}};
constexpr std::array<map::lattice_vertex, 2> mouth_vertices{{{edge_floor, {3, 3, 1}}, {edge_floor, {4, 3, 1}}}};
constexpr std::array<map::chain_vertex, 2> support_band{{{mouth_vertices[0], {}}, {mouth_vertices[1], {}}}};
constexpr std::array<map::boundary_ref, 1> near_portal{{{mouth_ref, map::boundary_side::front}}};
constexpr std::array<map::boundary_ref, 1> far_portal{{{mouth_ref, map::boundary_side::back}}};
constexpr std::array<map::record_ref, 1> edge_links{shaft_ref}, edge_openings{hole_ref};
constexpr map::surface_edge_ref seam_edge{topology_key, {edge_floor, {1, 4, 1}}, {edge_floor, {3, 4, 1}}};

struct edge_layout {
    int min_x;
    int min_z;
    int size;
    bool reverse = false;
};

class edge_scene {
  public:
    edge_scene(edge_layout layout, std::string_view name) {
        const int scale = name == "negative-coordinates" || name == "far-from-origin" ? 2 : 1;
        frame_ = {
            {{1, scale}, {1, 100}, layout.reverse ? map::row_direction::negative_z : map::row_direction::positive_z},
            0};
        surface_ = {{edge_floor, frame_}, {}, {}};
        const int first_x = layout.min_x * scale, end_x = (layout.min_x + layout.size) * scale;
        const int first_z = (layout.reverse ? -layout.min_z - layout.size : layout.min_z) * scale;
        const int end_z = first_z + layout.size * scale;
        for (auto sz = map::floor_slot(first_z); sz <= map::floor_slot(end_z - 1); ++sz)
            for (auto sx = map::floor_slot(first_x); sx <= map::floor_slot(end_x - 1); ++sx) {
                const auto px = static_cast<int>(sx * 64), pz = static_cast<int>(sz * 64);
                const auto x = std::max(first_x, px), z = std::max(first_z, pz);
                add_patch({edge_floor, sx, sz},
                          {x - px, z - pz, std::min(end_x, px + 64) - x, std::min(end_z, pz + 64) - z}, name);
            }
        for (const auto& patch : patches_) {
            reads_.push_back({patch.data().key, map::surface_patch_status::present, &patch, {}});
            for (const auto& row : patch.data().records)
                records_.push_back({{row.id, patch.data().key}, {}});
        }
        view_.surfaces = {&surface_, 1};
        view_.reads = reads_;
        view_.records = records_;
        view_.lists_every_surface = true;
        view_.scope.minimum = {static_cast<float>(layout.min_x - 4), static_cast<float>(layout.min_z - 4)};
        view_.scope.maximum = {static_cast<float>(layout.min_x + layout.size + 4),
                               static_cast<float>(layout.min_z + layout.size + 4)};

        layer_.support = {foliage::support_kind::surface, edge_floor};
        if (name == "seam-line")
            layer_.support = {foliage::support_kind::space, outer_ref.id, 1.0F, 2.0F, 2.0F};
        layer_.origin_x = static_cast<float>(layout.min_x);
        layer_.origin_z = static_cast<float>(layout.min_z);
        layer_.cell_size = 0.25F;
        layer_.width = layer_.depth = layout.size * 4;
        layer_.spacing = 0.5F;
        layer_.sampling = {"legacy-tile", 1, 0};
        layer_.materials = {{1, "ground", foliage::material_kind::ordinary}};
        samples_.fill(std::byte{255});
        for (int z = 0; z < layout.size / 8; ++z)
            for (int x = 0; x < layout.size / 8; ++x) {
                layer_.chunks.push_back({{x, z}, {}, layer_.chunks.size()});
                resident_.push_back(&samples_);
            }
    }

    [[nodiscard]] foliage::coord key(map::float_xz point) const noexcept {
        const auto owner = [](float value, float origin) {
            const auto estimate = static_cast<int>(std::floor((static_cast<double>(value) - origin) / 8.0));
            return value < static_cast<float>(origin + 8.0 * estimate) ? estimate - 1 : estimate;
        };
        return {owner(point.x, layer_.origin_x), owner(point.z, layer_.origin_z)};
    }

    [[nodiscard]] map::plant_chunk_view chunk(foliage::coord key) const {
        map::plant_chunk_view result{{.blockers = 0, .masks = 0}};
        result.effective = &view_;
        result.layer = &layer_;
        result.densities = resident_;
        result.chunk = key;
        result.declared_floors = declared_;
        return result;
    }

  private:
    void decorate(map::patch_storage& data, std::string_view name) {
        if (name != "room-wall-line" && name != "portal-line" && name != "opening-and-link" && name != "seam-line")
            return;
        const bool portal = name == "portal-line", link = name == "opening-and-link";
        data.records.push_back({"outside", map::space_record{map::space_kind::exterior,
                                                             {},
                                                             {},
                                                             {},
                                                             {},
                                                             portal ? std::span<const map::boundary_ref>{near_portal}
                                                                    : std::span<const map::boundary_ref>{},
                                                             link ? std::span<const map::record_ref>{edge_links}
                                                                  : std::span<const map::record_ref>{}}});
        data.records.push_back(
            {"inside",
             map::space_record{
                 name == "room-wall-line" ? map::space_kind::room : map::space_kind::exterior,
                 name == "room-wall-line" ? std::optional{outer_ref} : std::nullopt,
                 {},
                 {},
                 {},
                 portal ? std::span<const map::boundary_ref>{far_portal} : std::span<const map::boundary_ref>{},
                 link ? std::span<const map::record_ref>{edge_links} : std::span<const map::record_ref>{}}});
        for (int z = 0; z < 8; ++z)
            for (int x = 0; x < 8; ++x)
                (portal && z >= 3 ? far_ : near_).push_back(z * 64 + x);
        const map::bound_ref lower{map::bound_kind::support_floor, edge_floor, {}},
            upper{map::bound_kind::open_top, {}, {}};
        data.records.push_back({"ground", map::space_footprint{outer_ref, topology_key, near_, lower, upper}});
        if (portal) {
            data.records.push_back({"far", map::space_footprint{inner_ref, topology_key, far_, lower, upper}});
            data.records.push_back(
                {"band", map::boundary_chain{map::chain_kind::surface_edge, topology_key, support_band}});
            data.records.push_back(
                {"portal", map::cave_portal{outer_ref, inner_ref, mouth_vertices, {"band", topology_key}, {}}});
        }
        if (link) {
            data.records.push_back({"opening", map::horizontal_opening{topology_key, link_cells}});
            data.records.push_back({"link", map::vertical_link{inner_ref, outer_ref, edge_openings, {}, {}}});
        }
        if (name == "room-wall-line")
            data.records.push_back(
                {"prism",
                 map::prism_domain{
                     inner_ref, outer_ref, "instance", "storey", {frame_.lattice, wall_room, {}}, 0.0F, 2.0F}});
        if (name == "seam-line")
            data.records.push_back({"seam", map::surface_seam{seam_edge, seam_edge, {}}});
    }

    void add_patch(map::patch_key_view key, map::patch_rectangle area, std::string_view name) {
        auto data = std::make_unique<map::patch_storage>(*std::pmr::get_default_resource(), 1U << 20U);
        const auto width = static_cast<std::size_t>(area.width), depth = static_cast<std::size_t>(area.depth);
        const auto count = width * depth, corners = (width + 1) * (depth + 1), words = (count + 63) / 64;
        auto* heights = data->allocate<std::int32_t>(corners);
        for (std::size_t i = 0; i < corners; ++i) {
            const auto x = key.slot_x * 64 + area.min_x + static_cast<std::int64_t>(i % (width + 1));
            heights[i] = name == "tiny-coordinates" ? 100 + static_cast<std::int32_t>(x) : 100;
        }
        auto* cells = data->allocate<map::surface_cell>(count);
        std::fill_n(cells, count, map::surface_cell{1, 0, 0, 0, 0, 0});
        auto* presence = data->allocate<std::uint64_t>(words);
        std::fill_n(presence, words, std::uint64_t{0});
        for (std::size_t i = 0; i < count; ++i)
            presence[i / 64] |= 1ULL << (i % 64);
        if (name == "opening-and-link" && key == topology_key) {
            const auto hole =
                static_cast<std::size_t>(5 - area.min_z) * width + static_cast<std::size_t>(3 - area.min_x);
            presence[hole / 64] &= ~(1ULL << (hole % 64));
        }
        data->view = {key, area, {heights, corners}, {cells, count}, {presence, words}, {}, {}, {}};
        if (key == topology_key)
            decorate(*data, name);
        patches_.push_back(map::patch_storage::finish(std::move(data)));
    }

    map::ground_frame frame_{};
    map::effective_surface surface_{};
    map::map_effective_view view_{};
    foliage::layer layer_{};
    foliage::density samples_{};
    std::array<std::string_view, 1> declared_{edge_floor};
    std::vector<const foliage::density*> resident_;
    std::vector<std::int32_t> near_, far_;
    std::vector<map::surface_patch> patches_;
    std::vector<map::space_patch_read> reads_;
    std::vector<map::space_record_read> records_;
};

struct ready_chunk {
    ready_chunk(const khaoz::fp::FpScope& fp, const edge_scene& scene, foliage::coord address)
        : view(scene.chunk(address)), warm(map::plant_ground::prepare(fp, view)),
          cold(map::plant_ground::prepare(fp, view, false)) {}
    map::plant_chunk_view view;
    std::variant<map::plant_ground, map::plant_failure> warm;
    std::variant<map::plant_ground, map::plant_failure> cold;
};

void write_point(map_ground_tests::words& words, const map::plant_surface_point& value) {
    const auto text = [&](std::string_view string) {
        words.add(string.size());
        words.text(string);
    };
    words.add(static_cast<int>(value.status));
    words.add(static_cast<int>(value.reason));
    text(value.owner.value_or("-"));
    words.add(value.face ? 1 : 0);
    if (value.face) {
        text(value.face->patch.surface_id);
        words.add(value.face->patch.slot_x);
        words.add(value.face->patch.slot_z);
        words.add(value.face->slot_cell);
        words.add(value.face->parent);
        words.add(value.face->child);
    }
    words.add(value.height);
    words.add(value.normal);
    words.add(value.density);
    words.add(value.material);
    text(value.space.value_or("-"));
}

std::string bits(const map::plant_surface_point& value) {
    map_ground_tests::words words;
    write_point(words, value);
    return words.digest();
}

map::plant_surface_point sample(const khaoz::fp::FpScope& fp, const ready_chunk& chunk, bool warmed,
                                map::float_xz point, map::plant_worker& worker) {
    const auto& value = warmed ? chunk.warm : chunk.cold;
    if (const auto* ground = std::get_if<map::plant_ground>(&value))
        return ground->sample(fp, point.x, point.z, worker);
    return map::plant_refused(std::get<map::plant_failure>(value));
}

float step(float value, int direction) {
    if (direction == 0)
        return value;
    if (value == 0)
        return std::ldexp(static_cast<float>(direction), -61);
    constexpr auto infinity = std::numeric_limits<float>::infinity();
    return std::nextafter(value, direction < 0 ? -infinity : infinity);
}

std::array<float, 3> adjacent(float value) {
    return value == 0 ? std::array{-std::ldexp(1.0F, -70), 0.0F, std::ldexp(1.0F, -70)}
                      : std::array{step(value, -1), value, step(value, 1)};
}

void check_row(std::ifstream& fixture, const std::string& actual) {
    std::string expected;
    REQUIRE(std::getline(fixture, expected));
    if (expected.ends_with('\r'))
        expected.pop_back();
    CHECK(actual == expected);
}

struct ownership_case {
    edge_layout layout;
    map::float_xz point;
    int dx;
    int dz;
    bool hit;
};

struct line_case {
    std::string_view name;
    map::float_xz point;
    edge_layout layout;
};
} // namespace

TEST_SUITE("map_plants") {
    TEST_CASE("a warmed boundary cell agrees with the managed and exact projections") {
        constexpr std::array<ownership_case, 13> cases{{
            {{16, 16, 8}, {19.0F, 17.5F}, 0, 0, true},
            {{16, 16, 8}, {19.0F, 17.5F}, -1, 0, false},
            {{16, 16, 8}, {19.0F, 19.0F}, 0, 0, true},
            {{16, 16, 8}, {19.0F, 19.0F}, 1, -1, false},
            {{-8, -8, 8}, {-5.0F, -5.0F}, 0, 0, true},
            {{-8, -8, 8}, {-5.0F, -5.0F}, -1, 1, false},
            {{16, 16, 8, true}, {19.0F, 19.0F}, 0, -1, true},
            {{16, 16, 8, true}, {19.0F, 19.0F}, 0, 0, true},
            {{16, 16, 8, true}, {19.0F, 19.0F}, 0, 1, false},
            {{32000, -32000, 8}, {32003.0F, -31997.0F}, 0, 0, true},
            {{32000, -32000, 8}, {32003.0F, -31997.0F}, 0, -1, false},
            {{-2, 0, 8}, {0.0F, 1.5F}, 1, 0, true},
            {{-2, 0, 8}, {0.0F, 1.5F}, -1, 0, false},
        }};
        std::ifstream fixture("fixtures/map/plant-cell-ownership.tsv");
        REQUIRE(fixture.is_open());
        std::string header;
        REQUIRE(std::getline(fixture, header));
        const khaoz::fp::FpScope fp;
        for (std::size_t index = 0; index < cases.size(); ++index) {
            const auto [layout, point, dx, dz, hit] = cases[index];
            INFO(index);
            const edge_scene scene(layout, "flat");
            const ready_chunk chunk(fp, scene, {0, 0});
            map::plant_cell_metrics metrics;
            map::plant_worker worker, exact;
            worker.cell_metrics = &metrics;
            const map::float_xz inside{point.x + 0.25F, std::floor(point.z) + (layout.reverse ? -0.25F : 0.25F)};
            const map::float_xz edge{step(point.x, dx), step(point.z, dz)};
            const auto first = sample(fp, chunk, true, inside, worker);
            REQUIRE(first.status == map::plant_status::complete);
            CHECK(metrics.checks[static_cast<std::size_t>(map::plant_cell_check::constant)] == 1);
            const auto second = sample(fp, chunk, true, edge, worker);
            CHECK(metrics.hits == (hit ? 1U : 0U));
            CHECK(bits(first) == bits(sample(fp, chunk, false, inside, exact)));
            CHECK(bits(second) == bits(sample(fp, chunk, false, edge, exact)));
            map_ground_tests::words words;
            write_point(words, first);
            write_point(words, second);
            check_row(fixture, std::to_string(index) + "\t" + std::to_string(metrics.hits) + "\t" + words.digest());
        }
        CHECK(!std::getline(fixture, header));
    }

    TEST_CASE("line and corner samples agree with managed and exact selection") {
        constexpr std::array<line_case, 8> cases{{
            {"chunk-border", {8.0F, 8.0F}, {0, 0, 16}},
            {"negative-coordinates", {-1.0F, -1.0F}, {-8, -8, 16}},
            {"room-wall-line", {2.5F, 3.0F}, {0, 0, 8}},
            {"portal-line", {3.5F, 3.0F}, {0, 0, 8}},
            {"opening-and-link", {3.0F, 5.0F}, {0, 0, 8}},
            {"seam-line", {2.0F, 4.0F}, {0, 0, 8}},
            {"far-from-origin", {32000.5F, -31999.5F}, {32000, -32000, 8}},
            {"tiny-coordinates", {0.0F, 1.0F}, {-8, 0, 16}},
        }};
        std::ifstream fixture("fixtures/map/plant-cell-lines.tsv");
        REQUIRE(fixture.is_open());
        std::string header;
        REQUIRE(std::getline(fixture, header));
        const khaoz::fp::FpScope fp;
        for (const auto& example : cases) {
            INFO(example.name);
            const edge_scene scene(example.layout, example.name);
            std::map<std::pair<int, int>, std::unique_ptr<ready_chunk>> chunks;
            map::plant_cell_metrics metrics;
            map::plant_worker worker, exact;
            worker.cell_metrics = &metrics;
            map_ground_tests::words words;
            for (const auto x : adjacent(example.point.x))
                for (const auto z : adjacent(example.point.z)) {
                    const auto key = scene.key({x, z});
                    auto& stored = chunks[{key.x, key.z}];
                    if (!stored) {
                        stored = std::make_unique<ready_chunk>(fp, scene, key);
                        REQUIRE(std::holds_alternative<map::plant_ground>(stored->warm));
                        REQUIRE(std::holds_alternative<map::plant_ground>(stored->cold));
                    }
                    const auto first = sample(fp, *stored, true, {x, z}, worker);
                    const auto second = sample(fp, *stored, true, {x, z}, worker);
                    const auto cold = sample(fp, *stored, false, {x, z}, exact);
                    CHECK(bits(first) == bits(cold));
                    CHECK(bits(second) == bits(cold));
                    write_point(words, first);
                }
            CHECK(metrics.questions > 0);
            CHECK((metrics.hits != 0) == (example.name == "chunk-border"));
            check_row(fixture, std::string(example.name) + "\t" + std::to_string(metrics.hits) + "\t" + words.digest());
        }
        CHECK(!std::getline(fixture, header));
    }
}
