#include "map_open_folder.hpp"
#include "map_prefab_inventory_trace.hpp"
#include "map_window_oracle_fixture.hpp"
#include "map_window_oracle_maps.hpp"
#include "map_window_oracle_raw.hpp"
#include "map_window_oracle_windows.hpp"
#include "worlddata/map/terrain_window.hpp"

#include <doctest/doctest.h>

#include <array>
#include <filesystem>
#include <fstream>
#include <set>
#include <string>

namespace {

using namespace map_window_oracle;

std::string sample(const map_effective_view& view, const effective_product& product, float x, float z) {
    const auto input = prepare_terrain_window(view, product.paint_regions(), whole_limits());
    if (const auto* error = std::get_if<refusal>(&input))
        return "prepare-refused:" + std::to_string(static_cast<unsigned>(error->reason));
    const auto output = mesh_terrain_window(std::get<terrain_window_input>(input));
    if (const auto* error = std::get_if<refusal>(&output))
        return "mesh-refused:" + std::to_string(static_cast<unsigned>(error->reason));
    const auto& scene = std::get<terrain_window_mesh>(output);
    std::set<std::string> matches;
    for (const auto& part : scene.parts) {
        if (!part.sheet.patch)
            continue;
        for (std::size_t index = part.face_first; index < part.face_first + part.face_count; ++index) {
            std::array<std::pair<double, double>, 3> points;
            for (std::size_t corner = 0; corner < points.size(); ++corner) {
                const auto& at = scene.mesh.vertices[part.vertex_first + scene.mesh.indices[3 * index + corner]];
                points[corner] = {static_cast<double>(part.anchor.x) + at.position.x,
                                  static_cast<double>(part.anchor.z) + at.position.z};
            }
            const auto side = [&](std::size_t i, std::size_t j) {
                const auto a = points[i];
                const auto b = points[j];
                return (b.first - a.first) * (z - a.second) - (b.second - a.second) * (x - a.first);
            };
            const auto a = side(0, 1), b = side(1, 2), c = side(2, 0);
            if ((a >= 0 && b >= 0 && c >= 0) || (a <= 0 && b <= 0 && c <= 0)) {
                const auto& triangle = scene.mesh.triangles[index];
                matches.insert(std::string(triangle.face.owner) + ':' + std::to_string(triangle.underlay) + '/' +
                               std::to_string(triangle.overlay));
            }
        }
    }
    if (matches.empty())
        return "empty";
    std::string result;
    for (const auto& material : matches)
        result += (result.empty() ? "" : ",") + material;
    return result;
}

std::string narrow_sample(const scene_acquisition_result& result, float x, float z) {
    if (!result.scene)
        return "scene:" + std::to_string(static_cast<unsigned>(result.status));
    return sample(result.scene->surface_view(), result.scene->product(), x, z);
}

} // namespace

TEST_CASE("a window holds the paint of a moved floor where it lies" *
          doctest::test_suite("map_window_oracle_moved_paint")) {
    const auto check = [&](std::string_view name, std::string_view document, const scene_scope& scope) {
        CAPTURE(name);
        save_sample(name, document);
        const auto map = map_trace::opened(open_map::from_memory(document));
        check_fully_equal(compare_window(*map, capture_fixture(*map, {}), {name, 0, scope},
                                         {.narrow = narrow_scene, .whole = whole_scene}));
    };
    const auto turned = make_turned_paint_map();
    check("seed-turned-paint.json", turned.document, scope_for(-46, -1, -44, 1, scene_channels::terrain));
    const auto moved = map_prefab_inventory_trace::file("fixtures/map/window-oracle/paint-on-moved-floor.json");
    std::ifstream inputs("fixtures/map/window-oracle/moved-paint-windows.tsv");
    REQUIRE(inputs.good());
    std::string label;
    float x, z;
    while (inputs >> label >> x >> z)
        if (label.ends_with("-moved"))
            check(label, moved, scope_for(x - .125F, z - .125F, x + .125F, z + .125F, scene_channels::terrain));
}

TEST_CASE("unposed paint should show on its moved target" * doctest::test_suite("map_window_oracle_moved_paint")) {
    const std::filesystem::path root("fixtures/map/window-oracle");
    const auto map = map_trace::opened(open_map::from_file((root / "paint-on-moved-floor.json").string()));
    const auto source = capture_fixture(*map, {});
    const auto product = whole_product(source, whole_query(), false);
    std::ifstream inputs(root / "moved-paint-windows.tsv");
    REQUIRE(inputs.good());
    std::string label;
    float x, z;
    std::size_t windows = 0, narrow_missed = 0, whole_missed = 0;
    constexpr std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};
    while (inputs >> label >> x >> z) {
        CAPTURE(label);
        ++windows;
        const scene_scope scope{{{}, {x - .125F, z - .125F}, {x + .125F, z + .125F}, {}, {}, roles, {}, {}},
                                {x - .125F, -64, z - .125F, x + .125F, 32, z + .125F},
                                scene_channels::terrain};
        const authored_topology raw(product->context().source(), scope.surfaces);
        const auto view = product->bind_building_intent(raw.view());
        const auto wanted = label.ends_with("-moved") ? label.substr(0, label.size() - 6) + "-floor:3/0" : "empty";
        REQUIRE(sample(view, *product, x, z) == wanted);
        const auto narrow = narrow_sample(narrow_scene(*map, source, scope), x, z);
        const auto whole = narrow_sample(whole_scene(*map, source, scope), x, z);
        narrow_missed += narrow != wanted;
        whole_missed += whole != wanted;
        CHECK(narrow == wanted);
        CHECK(whole == wanted);
    }
    CHECK(windows == 6);
    MESSAGE("moved-target paint windows=" << windows << " narrow mismatches=" << narrow_missed
                                          << " whole mismatches=" << whole_missed);
}
