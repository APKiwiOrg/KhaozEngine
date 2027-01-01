#include "map_window_oracle_paint.hpp"

#include "map_window_oracle_clip.hpp"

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

bool outside_building(const scene_generation& generation, std::string_view paint_id, const space_scope& scope) {
    const auto& contents = generation.contents();
    const auto surface = contents.rows.find({"Surface", paint_id});
    if (surface == contents.rows.end() || !surface->second.owner)
        return false;
    const auto owner = contents.owners.find(surface->second.owner.value_or(""));
    if (owner == contents.owners.end() || !owner->second.instance || owner->second.resources.empty())
        return false;
    std::optional<scene_box> building;
    for (const auto key : owner->second.resources) {
        const auto resource = contents.rows.find(key);
        if (resource == contents.rows.end() || !resource->second.bounds ||
            (key.kind != "Placement" && key.kind != "Surface"))
            return false;
        const auto bounds = resource->second.bounds.value_or(scene_box{});
        building = building ? scene_union(*building, bounds) : bounds;
    }
    if (!building)
        return false;
    const double x = scope.frame.x * 128.0;
    const double z = scope.frame.z * 128.0;
    return building->max_x < x + scope.minimum.x || building->min_x > x + scope.maximum.x ||
           building->max_z < z + scope.minimum.z || building->min_z > z + scope.maximum.z;
}

struct omitted_paint {
    std::vector<std::string_view> ids;
    outside_paint_pieces pieces;
};

omitted_paint outside_paint_ids(const scoped_scene& narrow, const scoped_scene& whole, const prepared_mesh& given) {
    std::vector<std::pair<std::string_view, patch_key_view>> eligible;
    std::vector<std::string_view> ineligible;
    const auto contains_paint = [&](std::string_view id) {
        return std::ranges::any_of(narrow.product().paint_regions(), [&](const auto& target) {
            return std::ranges::any_of(target.regions, [&](const auto& region) { return region.paint_id == id; });
        });
    };
    for (const auto& regions : whole.product().paint_regions())
        for (const auto& region : regions.regions) {
            const patch_key_view key{regions.target, region.slot_x, region.slot_z};
            const bool drawn = std::ranges::any_of(
                given.model.parts, [&](const auto& part) { return part.sheet.patch == key && part.face_count != 0; });
            if (!drawn)
                continue;
            if (!contains_paint(region.paint_id) &&
                outside_building(whole.generation(), region.paint_id, given.input.acquired.scope))
                eligible.emplace_back(region.paint_id, key);
            else
                ineligible.push_back(region.paint_id);
        }
    std::ranges::sort(ineligible);
    std::erase_if(eligible, [&](const auto& row) { return std::ranges::binary_search(ineligible, row.first); });
    omitted_paint result;
    std::vector<patch_key_view> patches;
    for (const auto& [id, key] : eligible) {
        result.ids.push_back(id);
        patches.push_back(key);
    }
    std::ranges::sort(result.ids);
    const auto repeated = std::ranges::unique(result.ids);
    result.ids.erase(repeated.begin(), repeated.end());
    std::ranges::sort(patches, surface_detail::key_less{});
    const auto duplicate = std::ranges::unique(patches);
    patches.erase(duplicate.begin(), duplicate.end());
    for (const auto patch : patches)
        if (has_ground_area(given.input, patch))
            ++result.pieces.partial;
        else
            ++result.pieces.zero;
    return result;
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

} // namespace

std::optional<comparison> compare_paint(const scoped_scene& narrow, const scoped_scene& whole, const scene_box& window,
                                        std::span<const patch_key_view> outside, terrain_cut_count& cut) {
    const auto expected = mesh(whole, whole.product().paint_regions());
    const auto actual = mesh(narrow, narrow.product().paint_regions());
    if (const auto* error = std::get_if<refusal>(&expected)) {
        const auto* narrow_error = std::get_if<refusal>(&actual);
        const auto reason = std::to_string(static_cast<unsigned>(error->reason));
        const auto same = narrow_error && narrow_error->reason == error->reason;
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
    const auto scope = narrow.surface_view().scope;
    const auto narrow_cut = measure_terrain_cut({narrow_mesh.input, narrow_mesh.model}, scope);
    const auto whole_cut = measure_terrain_cut({whole_mesh.input, whole_mesh.model}, scope);
    cut = {true, narrow_cut.triangles, whole_cut.triangles};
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
    const auto given = window_rows(narrow_mesh.model, window, {});
    const auto wanted = window_rows(whole_mesh.model, window, outside);
    const auto first = mesh_difference(given, wanted);
    if (!first)
        return std::nullopt;
    const auto inside = inside_paint_difference(
        {{narrow_mesh.input, narrow_mesh.model}, {whole_mesh.input, whole_mesh.model}}, narrow.surface_view().scope);
    if (inside)
        return comparison{outcome::difference, *inside + " (" + first->description + ')'};
    const auto omitted = outside_paint_ids(narrow, whole, narrow_mesh);
    if (!matches_without_outside_paint(whole, given, window, omitted.ids, outside))
        return comparison{outcome::difference, "mesh difference outside is not explained by omitted building paint (" +
                                                   first->description + ')'};
    std::ostringstream detail;
    detail << "paint-outside (" << first->description << ") narrow-placement-ids=";
    for (const auto& placement : narrow.product().seating().placements)
        detail << placement.id << ' ';
    detail << " whole-only-paint-ids=";
    for (const auto id : omitted.ids)
        detail << id << ' ';
    detail << " partial=" << omitted.pieces.partial << " zero-area=" << omitted.pieces.zero;
    return comparison{outcome::paint_outside, detail.str(), omitted.pieces};
}

} // namespace map_window_oracle
