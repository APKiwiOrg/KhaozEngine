#include "map_prefab_inventory_trace.hpp"
#include "map_session_folder.hpp"
#include "worlddata/map/map_expansion.hpp"
#include "worlddata/map/scene_acquisition.hpp"
#include "worlddata/map/scene_dependency_store.hpp"
#include "worlddata/map/water_scoped.hpp"

#include <array>
#include <bit>
#include <iomanip>
#include <ostream>
#include <sstream>

namespace {

using namespace map_prefab_inventory_trace;

std::string exact_text(exact_value value) {
    auto result = std::to_string(value.numerator());
    if (value.denominator() != 1)
        result.append("/").append(std::to_string(value.denominator()));
    return result;
}

std::string marker_rows(const effective_product& product) {
    std::ostringstream text;
    bool first = true;
    for (const auto& marker : product.markers().markers) {
        if (!std::exchange(first, false))
            text << ';';
        const auto& row = *marker.value;
        text << row.payload_version << '|' << row.id << '|' << row.name << '|' << exact_text(marker.point.x) << ','
             << exact_text(marker.point.y) << ',' << exact_text(marker.point.z) << '|' << std::hex << std::setfill('0')
             << std::setw(8) << std::bit_cast<std::uint32_t>(marker.yaw) << std::dec << '|' << row.role << '|'
             << row.enabled << '|';
        bool first_tag = true;
        for (auto tag : row.tags) {
            if (!std::exchange(first_tag, false))
                text << ',';
            text << tag;
        }
        text << '|' << marker.instance.value_or("") << '|' << marker.height.value_or(effective_marker_height{}).mode
             << '|' << row.archetype_id.value_or("");
    }
    return text.str();
}

} // namespace

TEST_CASE("published marker fields survive in products expansions and acquired scenes" *
          doctest::test_suite("map_effective_product")) {
    const auto lines = map_session::lines_of("fixtures/map/published-markers.tsv");
    REQUIRE(lines.size() == 6);
    const auto map = map_trace::opened(open_map::from_memory(lines[0]));
    const auto lease = map->lease();
    const auto& root = lease.picture().root;
    const auto verified = verify_assets(source(*root, "rooms"));
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(verified));
    const auto assets = std::get<std::shared_ptr<const verified_assets>>(verified);
    auto enumeration = enumerate_effective_children(root, assets, {.root_digest = "markers"});
    REQUIRE(std::holds_alternative<std::shared_ptr<const effective_enumeration>>(enumeration));
    auto initial =
        build_effective_context(std::get<std::shared_ptr<const effective_enumeration>>(std::move(enumeration)));
    REQUIRE(std::holds_alternative<std::shared_ptr<const effective_context>>(initial));
    const auto product =
        build_effective_product(std::get<std::shared_ptr<const effective_context>>(std::move(initial)));
    REQUIRE(std::holds_alternative<std::shared_ptr<const effective_product>>(product));
    const auto& built = *std::get<std::shared_ptr<const effective_product>>(product);
    CHECK(built.annotation_digest() == lines[1]);
    CHECK(marker_rows(built) == lines[3]);

    const auto expanded = expand_map_document(map->lease(), assets);
    REQUIRE(std::holds_alternative<complete_map_expansion>(expanded));
    const auto& whole = *std::get<complete_map_expansion>(expanded).product;
    CHECK(whole.annotation_digest() == lines[2]);
    CHECK(marker_rows(whole) == lines[4]);

    const auto captured = scene_generation::capture(*map, assets);
    REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(captured));
    constexpr std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};
    const scene_scope scope{
        {{}, {-8, -8}, {16, 12}, {}, {}, roles, {}, {}}, {-8, -64, -8, 16, 32, 12}, scene_channels::annotations};
    const auto acquired = acquire_scene(*map, std::get<std::shared_ptr<const scene_generation>>(captured), scope);
    REQUIRE(acquired.scene);
    CHECK(marker_rows(acquired.scene->product()) == lines[5]);
}

TEST_CASE("neighboring water cells keep the native floor of a linked roof in the shared resolution" *
          doctest::test_suite("map_effective_product")) {
    const auto lines = map_session::lines_of("fixtures/map/scene-water-dependency-lifetime.tsv");
    REQUIRE(lines.size() == 2);
    const auto map = map_trace::opened(open_map::from_memory(lines[0]));
    const auto verified = verify_assets(source(*map->lease().picture().root, "rooms"));
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(verified));
    const auto capture = scene_generation::capture(*map, std::get<std::shared_ptr<const verified_assets>>(verified));
    REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(capture));
    constexpr std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};
    const scene_scope scope{{{}, {0.25F, 0.25F}, {3.75F, 1.75F}, {}, {}, roles, {}, {}},
                            {0.25, -128, 0.25, 3.75, 128, 1.75},
                            scene_channels::water};
    const auto scene = acquire_scene(*map, std::get<std::shared_ptr<const scene_generation>>(capture), scope);
    REQUIRE(scene.scene);
    const auto witness = std::make_shared<const scene_witness>(scene.witness);
    const auto prepared = compile_water_scoped(*map, *scene.scene, witness, {.scope = scope, .cell_size = 2});
    CHECK(prepared.status == scoped_scene_status::complete_for_scope);
    CHECK(prepared.acquired.size() == map_session::number_of<std::size_t>(lines[1]));
}

TEST_CASE("a resolution key retains the declared surface after the window is released" *
          doctest::test_suite("map_effective_product")) {
    const auto map = map_trace::opened(open_map::from_file("fixtures/map/maps/rooms/whole.json"));
    const auto verified = verify_assets(source(*map->lease().picture().root, "rooms"));
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(verified));
    const auto capture = scene_generation::capture(*map, std::get<std::shared_ptr<const verified_assets>>(verified));
    REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(capture));
    const auto generation = std::get<std::shared_ptr<const scene_generation>>(capture);
    scene_acquisition_admission admission({});
    scene_dependency_store dependencies(*generation, admission);
    const auto query = scene_query_key({});
    {
        const std::vector<std::string> names{"floor"};
        const std::array<std::string_view, 1> declared{names.front()};
        CHECK_FALSE(dependencies.same_resolution({}, declared, query));
    }
    const std::array<std::string_view, 1> declared{"floor"};
    CHECK(dependencies.same_resolution({}, declared, query));
}

TEST_CASE("resolution reuse requires the same owners surfaces limits and run" *
          doctest::test_suite("map_effective_product")) {
    const auto map = map_trace::opened(open_map::from_file("fixtures/map/maps/cave/whole.json"));
    const auto verified = verify_assets(source(*map->lease().picture().root, "cave"));
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(verified));
    const auto capture = scene_generation::capture(*map, std::get<std::shared_ptr<const verified_assets>>(verified));
    REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(capture));
    const auto generation = std::get<std::shared_ptr<const scene_generation>>(capture);
    scene_acquisition_admission admission({});
    scene_dependency_store dependencies(*generation, admission);
    const auto& owners = generation->contents().owners;
    const auto& surfaces = generation->lease().picture().surfaces;
    REQUIRE_FALSE(owners.empty());
    REQUIRE(surfaces.size() >= 2);
    const std::array<std::string_view, 1> selected{owners.begin()->first};
    const std::array first{surfaces[0].ground.id};
    const std::array other{surfaces[1].ground.id};
    const auto profile = scene_query_key({});
    space_query_limits limits{};
    limits.candidate_patches = 2;
    const auto changed = scene_query_key(limits);
    CHECK_FALSE(dependencies.same_resolution(selected, first, profile));
    CHECK(dependencies.same_resolution(selected, first, profile));
    CHECK_FALSE(dependencies.same_resolution({}, first, profile));
    CHECK_FALSE(dependencies.same_resolution({}, other, profile));
    CHECK_FALSE(dependencies.same_resolution({}, other, changed));
    CHECK(dependencies.same_resolution({}, other, changed));
    dependencies.break_resolution_run();
    CHECK_FALSE(dependencies.same_resolution({}, other, changed));
}
