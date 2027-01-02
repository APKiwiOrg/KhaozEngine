#include "map_window_oracle_paint.hpp"

#include "map_window_oracle_clip.hpp"
#include "map_window_oracle_paint_bounds.hpp"
#include "map_window_oracle_paint_cut.hpp"
#include "map_window_oracle_refusals.hpp"

#include "worlddata/map/scoped_scene.hpp"
#include "worlddata/map/terrain_window.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <bit>
#include <cstdint>
#include <functional>
#include <iomanip>
#include <map>
#include <span>
#include <sstream>
#include <tuple>
#include <utility>
#include <variant>
#include <vector>

namespace map_window_oracle {
namespace {

struct prepared_mesh {
    terrain_window_input input;
    terrain_window_mesh model;
};

std::variant<prepared_mesh, refusal> mesh(const scoped_scene& scene, std::span<const paint_region_set> paint) {
    const auto view = scene.surface_view();
    auto input = prepare_terrain_window(view, paint, scene.limits());
    if (const auto* failure = std::get_if<refusal>(&input))
        return *failure;
    auto& prepared = std::get<terrain_window_input>(input);
    auto result = mesh_terrain_window(prepared);
    if (const auto* failure = std::get_if<refusal>(&result))
        return *failure;
    return prepared_mesh{std::move(prepared), std::get<terrain_window_mesh>(std::move(result))};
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

std::optional<comparison> mesh_difference(const painted_rows& given, const painted_rows& wanted) {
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

constexpr std::string_view outside_paint_rule = "A window may lack only the paint of things that lie wholly outside of "
                                                "it, and only on ground that lies outside of it. "
                                                "Everything else has to be equal.";

struct omitted_paint {
    std::vector<std::string_view> ids;
    std::vector<std::string_view> unpacked;
};

bool outside_region(const paint_region& region, const space_scope& scope) {
    const khaoz::fp::FpScope fp;
    const double x = scope.frame.x * 128.0;
    const double z = scope.frame.z * 128.0;
    const auto before_x = [&](const exact_point& point) { return point.x.to_double(fp) < x + scope.minimum.x; };
    const auto after_x = [&](const exact_point& point) { return point.x.to_double(fp) > x + scope.maximum.x; };
    const auto before_z = [&](const exact_point& point) { return point.z.to_double(fp) < z + scope.minimum.z; };
    const auto after_z = [&](const exact_point& point) { return point.z.to_double(fp) > z + scope.maximum.z; };
    return std::ranges::all_of(region.polygon, before_x) || std::ranges::all_of(region.polygon, after_x) ||
           std::ranges::all_of(region.polygon, before_z) || std::ranges::all_of(region.polygon, after_z);
}

omitted_paint omitted_paint_ids(const scoped_scene& narrow, const scoped_scene& whole, const space_scope& scope) {
    std::map<std::string_view, bool> candidates;
    for (const auto& regions : whole.product().paint_regions())
        for (const auto& region : regions.regions) {
            auto [entry, added] = candidates.try_emplace(region.paint_id, true);
            if (entry->second)
                entry->second = outside_region(region, scope);
        }
    for (const auto& regions : narrow.product().paint_regions())
        for (const auto& region : regions.regions)
            if (auto entry = candidates.find(region.paint_id); entry != candidates.end())
                entry->second = false;
    omitted_paint result;
    for (const auto& [id, outside] : candidates) {
        if (!outside)
            continue;
        const auto owner = outside_paint_owner(whole, id, scope);
        if (owner == paint_owner_kind::unknown)
            continue;
        result.ids.push_back(id);
        if (owner == paint_owner_kind::unpacked)
            result.unpacked.push_back(id);
    }
    return result;
}

auto affected_faces(std::span<const paint_region_set> paint, std::span<const std::string_view> omitted) {
    std::vector<terrain_face_key> result;
    for (const auto& rows : paint)
        for (const auto& region : rows.regions)
            if (std::ranges::binary_search(omitted, region.paint_id))
                result.push_back({rows.target, patch_key_view{rows.target, region.slot_x, region.slot_z},
                                  region.primitive, region.parent, region.child, boundary_side::front});
    std::ranges::sort(result);
    const auto duplicate = std::ranges::unique(result);
    result.erase(duplicate.begin(), duplicate.end());
    return result;
}

outside_paint_pieces affected_pieces(std::span<const terrain_face_key> affected, const omitted_paint& omitted,
                                     const prepared_mesh& narrow, const prepared_mesh& whole) {
    outside_paint_pieces counts;
    for (const auto id : omitted.ids)
        counts.unpacked += std::ranges::binary_search(omitted.unpacked, id);
    for (const auto& key : affected) {
        if (!key.patch)
            continue;
        const auto* read = narrow.input.acquired.read(*key.patch);
        if (read && read->payload && !read->aside &&
            std::ranges::find(narrow.model.mesh.triangles, key, &terrain_triangle_row::face) ==
                narrow.model.mesh.triangles.end())
            ++counts.held_without_triangles;
        else if (has_ground_area(whole.input, key))
            ++counts.cut;
        else if (has_ground_contact(whole.input, key))
            ++counts.touch;
        else
            ++counts.separated;
    }
    return counts;
}

bool matches_without_outside_paint(const scoped_scene& whole, const painted_rows& narrow, const scene_box& window,
                                   std::span<const std::string_view> omitted, std::span<const patch_key_view> outside) {
    if (omitted.empty())
        return false;
    const auto regions = whole.product().paint_regions();
    std::vector<paint_region_set> filtered(regions.begin(), regions.end());
    for (auto& target : filtered)
        std::erase_if(target.regions,
                      [&](const auto& row) { return std::ranges::binary_search(omitted, row.paint_id); });
    const auto control = mesh(whole, filtered);
    const auto* prepared = std::get_if<prepared_mesh>(&control);
    return prepared && !mesh_difference(narrow, window_rows(prepared->model, window, outside));
}

std::optional<std::string> missing_rendered_wall(const terrain_window_mesh& mesh,
                                                 std::span<const terrain_canonical_face> walls) {
    for (const auto& wall : walls) {
        if (terrain_base_material(wall.paint) == 0)
            continue;
        if (std::ranges::find(mesh.mesh.triangles, wall.key, &terrain_triangle_row::face) == mesh.mesh.triangles.end())
            return "wall " + std::string(wall.key.owner) + " face " + std::to_string(wall.key.primitive) +
                   " is absent from the drawn mesh";
    }
    return std::nullopt;
}

} // namespace

std::optional<comparison> compare_paint(const scoped_scene& narrow, const scoped_scene& whole, const scene_box& window,
                                        std::span<const patch_key_view> outside, terrain_cut_count& cut,
                                        std::span<const terrain_canonical_face> walls) {
    const auto expected = mesh(whole, whole.product().paint_regions());
    const auto actual = mesh(narrow, narrow.product().paint_regions());
    if (const auto* error = std::get_if<refusal>(&expected)) {
        const auto* narrow_error = std::get_if<refusal>(&actual);
        const auto reason = std::to_string(static_cast<unsigned>(error->reason));
        const auto same = narrow_error && narrow_error->reason == error->reason && valid_window_refusal(error->reason);
        return comparison{same ? outcome::whole_refusal : outcome::difference,
                          "whole mesh refused reason=" + reason,
                          {},
                          "mesh " + reason};
    }
    if (const auto* error = std::get_if<refusal>(&actual)) {
        std::ostringstream text;
        text << "terrain mesh refused, reason " << static_cast<unsigned>(error->reason)
             << " budget=" << error->budget().view();
        return comparison{error->reason == refusal_reason::work_capacity_exceeded ? outcome::narrow_limit
                                                                                  : outcome::difference,
                          text.str()};
    }
    const auto& narrow_mesh = std::get<prepared_mesh>(actual);
    const auto& whole_mesh = std::get<prepared_mesh>(expected);
    if (const auto missing = missing_rendered_wall(narrow_mesh.model, walls))
        return comparison{outcome::difference, "narrow " + *missing};
    if (const auto missing = missing_rendered_wall(whole_mesh.model, walls))
        return comparison{outcome::difference, "whole " + *missing};

    const auto scope = narrow.surface_view().scope;
    const auto narrow_cut = measure_terrain_cut({narrow_mesh.input, narrow_mesh.model}, scope);
    const auto whole_cut = measure_terrain_cut({whole_mesh.input, whole_mesh.model}, scope);
    cut = {true,
           narrow_cut.triangles,
           whole_cut.triangles,
           narrow_cut.soft_patches,
           whole_cut.soft_patches,
           std::max(narrow_cut.used_position_roundoff, whole_cut.used_position_roundoff)};
    const auto missing_draw = [](const terrain_cut_area& area) {
        return area.expects_triangles && area.triangles == 0;
    };
    if (missing_draw(narrow_cut) || missing_draw(whole_cut)) {
        std::ostringstream text;
        text << "empty terrain cut narrow=" << narrow_cut.drawn << '/' << narrow_cut.expected_drawable
             << " whole=" << whole_cut.drawn << '/' << whole_cut.expected_drawable
             << " material-hidden narrow=" << narrow_cut.material_hidden << " whole=" << whole_cut.material_hidden;
        return comparison{outcome::difference, text.str()};
    }
    if (narrow_cut.coverage_problem)
        return comparison{outcome::difference, "narrow " + *narrow_cut.coverage_problem};
    if (whole_cut.coverage_problem)
        return comparison{outcome::difference, "whole " + *whole_cut.coverage_problem};
    const auto given = window_rows(narrow_mesh.model, window, {});
    const auto wanted = window_rows(whole_mesh.model, window, outside);
    const auto first = mesh_difference(given, wanted);
    if (!first)
        return std::nullopt;
    const rendered_windows rendered{{narrow_mesh.input, narrow_mesh.model}, {whole_mesh.input, whole_mesh.model}};
    if (const auto inside = inside_material_area_difference(rendered, scope))
        return comparison{outcome::difference, *inside + " (" + first->description + ')'};
    auto omitted = omitted_paint_ids(narrow, whole, scope);
    if (!matches_without_outside_paint(whole, given, window, omitted.ids, outside))
        return comparison{outcome::difference, std::string(outside_paint_rule) +
                                                   " Mesh difference fails the removal control (" + first->description +
                                                   ')'};
    std::size_t candidate = 0;
    while (candidate < omitted.ids.size()) {
        const auto removed = omitted.ids[candidate];
        omitted.ids.erase(omitted.ids.begin() + static_cast<std::ptrdiff_t>(candidate));
        if (matches_without_outside_paint(whole, given, window, omitted.ids, outside))
            continue;
        omitted.ids.insert(omitted.ids.begin() + static_cast<std::ptrdiff_t>(candidate), removed);
        ++candidate;
    }
    const auto affected = affected_faces(whole.product().paint_regions(), omitted.ids);
    const auto clipped = compare_cut_mesh(rendered, scope, affected);
    if (clipped.difference)
        return comparison{outcome::difference, *clipped.difference + " (" + first->description + ')'};
    auto counts = affected_pieces(affected, omitted, narrow_mesh, whole_mesh);
    counts.rounded_plain = clipped.rounded_plain ? 1 : 0;
    counts.used = clipped.used;
    std::ostringstream detail;
    detail << "paint-outside (" << first->description << ") narrow-placement-ids=";
    for (const auto& placement : narrow.product().seating().placements)
        detail << placement.id << ' ';
    detail << " whole-only-paint-ids=";
    for (const auto id : omitted.ids)
        detail << id << ' ';
    detail << " cut=" << counts.cut << " touched=" << counts.touch
           << " held-without-triangles=" << counts.held_without_triangles << " unpacked=" << counts.unpacked
           << " disjoint=" << counts.separated << " rounded-plain=" << counts.rounded_plain
           << " position-limit=" << counts.used.position << " height-limit=" << counts.used.height;
    return comparison{outcome::paint_outside, detail.str(), counts};
}

} // namespace map_window_oracle
