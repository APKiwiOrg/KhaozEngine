#include "map_window_oracle_paint.hpp"

#include "worlddata/map/terrain_window.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <bit>
#include <cstdint>
#include <functional>
#include <iomanip>
#include <span>
#include <sstream>
#include <tuple>
#include <variant>
#include <vector>

namespace map_window_oracle {
namespace {

terrain_window_result mesh(const scoped_scene& scene) {
    const auto view = scene.surface_view();
    auto input = prepare_terrain_window(view, scene.product().paint_regions(), scene.limits());
    if (const auto* failure = std::get_if<refusal>(&input))
        return *failure;
    return mesh_terrain_window(std::get<terrain_window_input>(input));
}

auto vertex_bits(const terrain_vertex& row) {
    const auto bits = [](float value) { return std::bit_cast<std::uint32_t>(value); };
    return std::tuple{bits(row.position.x), bits(row.position.y), bits(row.position.z), bits(row.normal.x),
                      bits(row.normal.y),   bits(row.normal.z),   bits(row.blend)};
}

auto part_coordinates(const terrain_window_part& part) {
    return std::tuple{part.anchor.x, part.anchor.y, part.anchor.z, part.vertex_count, part.face_count};
}

template <typename Rows, typename Same, typename Describe>
std::optional<comparison> compare_rows(std::string_view kind, const Rows& narrow, const Rows& whole, Same same,
                                       Describe describe) {
    const auto first = std::ranges::mismatch(narrow, whole, same);
    if (first.in1 == narrow.end() && first.in2 == whole.end())
        return std::nullopt;
    std::ostringstream text;
    text << kind << '[' << first.in1 - narrow.begin() << "] narrow(" << narrow.size() << ")=";
    if (first.in1 != narrow.end())
        describe(text, *first.in1);
    else
        text << "<absent>";
    text << " whole(" << whole.size() << ")=";
    if (first.in2 != whole.end())
        describe(text, *first.in2);
    else
        text << "<absent>";
    return comparison{outcome::difference, text.str()};
}

struct painted_rows {
    std::vector<terrain_window_part> parts;
    std::vector<terrain_vertex> vertices;
    std::vector<terrain_triangle_row> triangles;
    std::vector<std::uint32_t> indices;
};

painted_rows window_rows(const terrain_window_mesh& mesh, const scene_box& window,
                         std::span<const patch_key_view> outside) {
    painted_rows rows;
    for (const auto& part : mesh.parts) {
        if (part.sheet.patch && std::ranges::find(outside, *part.sheet.patch) != outside.end())
            continue;
        const auto& bounds = part.bounds;
        if (!part.sheet.patch && (bounds[3] < window.min_x || bounds[0] > window.max_x || bounds[5] < window.min_z ||
                                  bounds[2] > window.max_z))
            continue;
        rows.parts.push_back(part);
        const auto vertices = std::span(mesh.mesh.vertices).subspan(part.vertex_first, part.vertex_count);
        const auto triangles = std::span(mesh.mesh.triangles).subspan(part.face_first, part.face_count);
        const auto indices = std::span(mesh.mesh.indices).subspan(3 * part.face_first, 3 * part.face_count);
        rows.vertices.insert(rows.vertices.end(), vertices.begin(), vertices.end());
        rows.triangles.insert(rows.triangles.end(), triangles.begin(), triangles.end());
        rows.indices.insert(rows.indices.end(), indices.begin(), indices.end());
    }
    return rows;
}

} // namespace

std::optional<comparison> compare_paint(const scoped_scene& narrow, const scoped_scene& whole, const scene_box& window,
                                        std::span<const patch_key_view> outside) {
    const auto expected = mesh(whole);
    if (const auto* error = std::get_if<refusal>(&expected))
        FAIL("Whole terrain mesh refused, reason " << static_cast<unsigned>(error->reason)
                                                   << " budget=" << error->budget().view());
    const auto actual = mesh(narrow);
    if (const auto* error = std::get_if<refusal>(&actual)) {
        std::ostringstream text;
        text << "terrain mesh refused, reason " << static_cast<unsigned>(error->reason)
             << " budget=" << error->budget().view();
        return comparison{error->reason == refusal_reason::work_capacity_exceeded ? outcome::narrow_limit
                                                                                  : outcome::difference,
                          text.str()};
    }
    const auto given = window_rows(std::get<terrain_window_mesh>(actual), window, {});
    const auto wanted = window_rows(std::get<terrain_window_mesh>(expected), window, outside);
    if (auto delta = compare_rows(
            "paint part", given.parts, wanted.parts,
            [](const auto& left, const auto& right) {
                return left.sheet == right.sheet && part_coordinates(left) == part_coordinates(right);
            },
            [](std::ostream& text, const auto& part) {
                text << part.sheet.owner << '@' << part.anchor.x << ',' << part.anchor.y << ',' << part.anchor.z
                     << " faces=" << part.face_count << " vertices=" << part.vertex_count;
            }))
        return delta;
    if (auto delta = compare_rows(
            "paint triangle", given.triangles, wanted.triangles,
            [](const auto& left, const auto& right) {
                return left.face == right.face && left.underlay == right.underlay && left.overlay == right.overlay;
            },
            [](std::ostream& text, const auto& row) {
                text << row.face.owner << " primitive=" << row.face.primitive << " material=" << row.underlay << '/'
                     << row.overlay;
            }))
        return delta;
    if (auto delta = compare_rows(
            "paint vertex", given.vertices, wanted.vertices,
            [](const auto& left, const auto& right) { return vertex_bits(left) == vertex_bits(right); },
            [](std::ostream& text, const auto& row) {
                text << std::hexfloat << row.position.x << ',' << row.position.y << ',' << row.position.z
                     << " blend=" << row.blend;
            }))
        return delta;
    return compare_rows("paint index", given.indices, wanted.indices, std::equal_to<>{},
                        [](std::ostream& text, std::uint32_t index) { text << index; });
}

} // namespace map_window_oracle
