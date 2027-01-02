#include "map_window_oracle.hpp"
#include "map_window_oracle_content.hpp"
#include "map_window_oracle_floor_paint.hpp"
#include "map_window_oracle_hidden_roofs.hpp"
#include "map_window_oracle_observations.hpp"
#include "map_window_oracle_paint.hpp"
#include "map_window_oracle_plants.hpp"
#include "map_window_oracle_raw.hpp"
#include "map_window_oracle_records.hpp"
#include "map_window_oracle_refusals.hpp"
#include "map_window_oracle_seats.hpp"
#include "map_window_oracle_water.hpp"

#include "worlddata/map/refusal_error.hpp"
#include "worlddata/map/scene_acquisition.hpp"
#include "worlddata/map/terrain_boundary.hpp"
#include "worlddata/map/terrain_canonical.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <bit>
#include <cstdint>
#include <iomanip>
#include <map>
#include <memory_resource>
#include <optional>
#include <set>
#include <span>
#include <sstream>
#include <string>
#include <string_view>
#include <tuple>
#include <utility>
#include <variant>
#include <vector>

namespace map_window_oracle {
namespace {

using status = scoped_scene_status;

const char* status_name(status value) {
    switch (value) {
    case status::complete_for_scope:
    case status::whole_world_complete:
        return "Complete";
    case status::incomplete:
        return "Incomplete";
    case status::missing:
        return "Missing";
    case status::corrupt:
        return "Corrupt";
    case status::stale:
        return "Stale";
    case status::capacity_exceeded:
        return "CapacityExceeded";
    case status::not_representable:
        return "NotRepresentable";
    case status::invalid:
        return "Invalid";
    case status::out_of_memory:
        return "OutOfMemory";
    }
    return "Unknown";
}

void add_patch(std::ostream& text, patch_key_view key) {
    text << key.surface_id << '/' << key.slot_x << '/' << key.slot_z;
}

std::string describe(const scene_acquisition_result& answer) {
    std::ostringstream text;
    text << status_name(answer.status);
    if (answer.detail) {
        const auto& detail = *answer.detail;
        text << " reason=" << static_cast<unsigned>(detail.reason) << " operation=" << detail.operation().view()
             << " field=" << detail.field_path().view() << " surface=" << detail.surface_id().view()
             << " record=" << detail.record_id().view();
    }
    if (answer.capacity)
        text << " budget=" << answer.capacity->budget().view() << " count=" << answer.capacity->actual_count()
             << " limit=" << answer.capacity->limit();
    return text.str();
}

std::string joined(const std::set<std::string>& rows) {
    std::string text;
    for (const auto& row : rows)
        text.append(text.empty() ? "" : ", ").append(row);
    return text;
}

std::string describe(const window_case& window) {
    const auto& surfaces = window.scope.surfaces;
    const auto& draw = window.scope.draw;
    std::ostringstream text;
    text << "map=" << window.map << " seed=" << window.seed
         << " channels=" << static_cast<unsigned>(window.scope.channels) << " frame=" << surfaces.frame.x << ','
         << surfaces.frame.z << std::setprecision(17) << " window=(" << surfaces.minimum.x << ',' << surfaces.minimum.z
         << ")-(" << surfaces.maximum.x << ',' << surfaces.maximum.z << ") draw=(" << draw.min_x << ',' << draw.min_y
         << ',' << draw.min_z << ")-(" << draw.max_x << ',' << draw.max_y << ',' << draw.max_z << ')';
    return text.str();
}

void add_record(std::ostream& text, const space_record_read& row) {
    text << row.reference.id << '@';
    add_patch(text, row.reference.anchor);
    if (row.pose)
        text << " pose=(" << row.pose->x << ',' << row.pose->y << ',' << row.pose->z << ',' << row.pose->yaw_radians
             << ',' << row.pose->scale << ')';
}

bool same_record(const space_record_read& left, const space_record_read& right) {
    if (compare_record_ref(left.reference, right.reference) != 0 || left.pose.has_value() != right.pose.has_value())
        return false;
    if (!left.pose)
        return true;
    const auto bits = [](const space_pose& value) {
        return std::tuple{std::bit_cast<std::uint64_t>(value.x), std::bit_cast<std::uint64_t>(value.y),
                          std::bit_cast<std::uint64_t>(value.z), std::bit_cast<std::uint64_t>(value.yaw_radians),
                          std::bit_cast<std::uint64_t>(value.scale)};
    };
    return bits(*left.pose) == bits(*right.pose);
}

void add_face(std::ostream& text, const terrain_canonical_face* face) {
    const auto& row = *face;
    text << row.key.owner << " primitive=" << row.key.primitive << '/' << static_cast<unsigned>(row.key.parent) << '/'
         << row.key.child << '/' << static_cast<unsigned>(row.key.side);
    if (row.key.patch) {
        text << " patch=";
        add_patch(text, *row.key.patch);
    }
    for (const auto& point : row.triangle) {
        text << " (" << point.x.numerator() << '/' << point.x.denominator() << ',' << point.y.numerator() << '/'
             << point.y.denominator() << ',' << point.z.numerator() << '/' << point.z.denominator() << ')';
    }
    text << " paint=" << row.paint.underlay << '/' << row.paint.overlay << '/' << row.paint.overlay_covers << '/'
         << row.paint.feather;
}

bool same_face(const terrain_canonical_face* left, const terrain_canonical_face* right) {
    const auto value = [](const terrain_canonical_face& row) {
        return std::tuple{row.key,
                          row.role,
                          row.a,
                          row.b,
                          row.c,
                          row.triangle,
                          std::bit_cast<std::uint32_t>(row.normal.x),
                          std::bit_cast<std::uint32_t>(row.normal.y),
                          std::bit_cast<std::uint32_t>(row.normal.z),
                          row.anchor.x,
                          row.anchor.y,
                          row.anchor.z,
                          row.paint.underlay,
                          row.paint.overlay,
                          row.paint.overlay_covers,
                          row.paint.feather};
    };
    return value(*left) == value(*right);
}

template <typename Rows, typename Same, typename Format>
std::optional<std::string> first_difference(std::string_view kind, const Rows& narrow, const Rows& whole, Same same,
                                            Format format) {
    std::size_t index = 0;
    while (index < narrow.size() && index < whole.size() && same(narrow[index], whole[index]))
        ++index;
    if (index == narrow.size() && index == whole.size())
        return std::nullopt;
    std::ostringstream text;
    text << std::setprecision(17) << kind << '[' << index << "] narrow(" << narrow.size() << ")=";
    if (index < narrow.size())
        format(text, narrow[index]);
    else
        text << "<absent>";
    text << " whole(" << whole.size() << ")=";
    if (index < whole.size())
        format(text, whole[index]);
    else
        text << "<absent>";
    return text.str();
}

terrain_canonical_result terrain(const scoped_scene& scene) {
    const scene_acquisition_admission admission(scene.limits());
    return capture_terrain(scene.surface_view(), admission);
}

using wall_faces_result = std::variant<std::pmr::vector<terrain_canonical_face>, refusal>;

wall_faces_result authored_wall_faces(const scoped_scene& whole, std::span<const record_ref> walls) {
    auto& memory = *std::pmr::new_delete_resource();
    std::pmr::vector<terrain_canonical_face> result(&memory);
    if (walls.empty())
        return result;
    const auto context = whole.product().context().source();
    const authored_topology raw(context, whole.surface_view().scope);
    const auto& view = raw.view();
    const khaoz::fp::FpScope fp;
    const scene_acquisition_admission admission(whole_limits());
    auto work = admission.begin();
    const auto chain = [&](record_ref ref) {
        const auto row = view.record(ref);
        return row.record ? std::get_if<boundary_chain>(&row.record->value) : nullptr;
    };
    terrain_wall_sources sources(work, memory, walls.size());
    for (const auto& ref : walls) {
        const auto row = view.record(ref);
        const auto& strip = std::get<wall_strip>(row.record->value);
        sources.add(chain(strip.lower_chain));
        sources.add(chain(strip.upper_chain));
    }
    try {
        sources.index();
        for (const auto& ref : walls) {
            const auto row = view.record(ref);
            const auto& strip = std::get<wall_strip>(row.record->value);
            const auto* lower = chain(strip.lower_chain);
            const auto* upper = chain(strip.upper_chain);
            if (!lower || !upper)
                return refusal(refusal_reason::reference_missing).record_id(ref.id);
            auto scratch = work.subscope();
            capture_terrain_wall(fp, view, ref.id, strip, *lower, *upper, sources, scratch, result, memory);
        }
    } catch (const refusal_error& error) {
        return error.detail;
    }
    return result;
}

std::optional<std::string> missing_wall_face(std::span<const terrain_canonical_face> expected,
                                             const terrain_canonical& scene) {
    for (const auto& row : expected) {
        const auto at = std::ranges::lower_bound(scene.rows, row.key, {}, [](const auto* face) { return face->key; });
        if (at == scene.rows.end() || (*at)->key != row.key || !same_face(&row, *at)) {
            std::ostringstream detail;
            detail << "authored wall face ";
            add_face(detail, &row);
            return detail.str();
        }
    }
    return std::nullopt;
}

std::optional<std::string> missing_ground_faces(std::span<const ground_cell_faces> expected,
                                                const terrain_canonical& scene) {
    using cell_key = std::pair<patch_key_view, std::int32_t>;
    const auto before = [](const cell_key& left, const cell_key& right) {
        const auto patch_order = key_compare(left.first, right.first);
        return patch_order == 0 ? left.second < right.second : patch_order < 0;
    };
    std::map<cell_key, std::int64_t, decltype(before)> counts(before);
    for (const auto* face : scene.rows)
        if (face->key.patch)
            ++counts[{*face->key.patch, face->key.primitive}];
    for (const auto& cell : expected) {
        const auto at = counts.find({cell.patch, cell.cell});
        const auto actual = at == counts.end() ? 0 : at->second;
        if (actual != cell.faces) {
            std::ostringstream detail;
            detail << "authored ground ";
            add_patch(detail, cell.patch);
            detail << " cell=" << cell.cell << " faces=" << actual << '/' << cell.faces;
            return detail.str();
        }
    }
    return std::nullopt;
}

bool intersects_window(const space_patch_read& patch, const effective_surface& floor, const scene_scope& scope) {
    const auto rectangle = patch.payload->data().rectangle;
    const auto x = patch.key.slot_x * slot_cells_per_side + rectangle.min_x;
    const auto z = patch.key.slot_z * slot_cells_per_side + rectangle.min_z;
    effective_transform pose{0, 0, 0, 0, 1};
    if (floor.pose)
        pose = {floor.pose->x, floor.pose->y, floor.pose->z, floor.pose->yaw_radians, floor.pose->scale};
    const auto bounds = scene_rectangle({x, z, x + rectangle.width, z + rectangle.depth}, floor.ground.frame, pose);
    const auto* box = std::get_if<scene_box>(&bounds);
    if (!box)
        return true;
    const double x_offset = scope.surfaces.frame.x * 128.0;
    const double z_offset = scope.surfaces.frame.z * 128.0;
    return box->min_x <= x_offset + scope.surfaces.maximum.x && box->max_x >= x_offset + scope.surfaces.minimum.x &&
           box->min_z <= z_offset + scope.surfaces.maximum.z && box->max_z >= z_offset + scope.surfaces.minimum.z;
}

struct surface_views {
    map_effective_view narrow;
    map_effective_view whole;
};

auto outside_rim_patches(const surface_views& views, const scene_scope& scope) {
    std::vector<patch_key_view> result;
    for (const auto& patch : views.whole.reads) {
        if (patch.aside || !patch.payload)
            continue;
        const auto* seen = views.narrow.read(patch.key);
        if (seen && !seen->aside && seen->payload)
            continue;
        if (const auto* floor = views.whole.surface(patch.key.surface_id);
            floor && !intersects_window(patch, *floor, scope))
            result.push_back(patch.key);
    }
    return result;
}

auto visible_faces(const terrain_canonical& terrain, const map_effective_view& view, const scene_box& window,
                   std::span<const patch_key_view> outside = {}) {
    const khaoz::fp::FpScope fp;
    std::vector<const terrain_canonical_face*> rows;
    for (const auto* face : terrain.rows) {
        if (const auto* patch = face->key.patch ? view.read(*face->key.patch) : nullptr) {
            if (patch->aside || std::ranges::find(outside, patch->key) != outside.end())
                continue;
        } else {
            const auto outside_axis = [&](auto coordinate, std::array<double, 2> interval) {
                const auto before = [&](const auto& point) { return (point.*coordinate).to_double(fp) < interval[0]; };
                const auto after = [&](const auto& point) { return (point.*coordinate).to_double(fp) > interval[1]; };
                return std::ranges::all_of(face->triangle, before) || std::ranges::all_of(face->triangle, after);
            };
            if (outside_axis(&exact_point::x, {window.min_x, window.max_x}) ||
                outside_axis(&exact_point::z, {window.min_z, window.max_z}))
                continue;
        }
        rows.push_back(face);
    }
    return rows;
}

auto off_window_walls(const terrain_canonical& faces, std::span<const terrain_canonical_face* const> visible) {
    std::vector<std::string_view> visible_ids;
    for (const auto* row : visible)
        if (row->role == terrain_face_role::wall)
            visible_ids.push_back(row->key.owner);
    std::ranges::sort(visible_ids);
    std::vector<std::string_view> outside_ids;
    for (const auto* row : faces.rows)
        if (row->role == terrain_face_role::wall && !std::ranges::binary_search(visible_ids, row->key.owner))
            outside_ids.push_back(row->key.owner);
    std::ranges::sort(outside_ids);
    const auto duplicates = std::ranges::unique(outside_ids);
    outside_ids.erase(duplicates.begin(), duplicates.end());
    return outside_ids;
}

auto wall_dependencies(const map_effective_view& view, std::span<const std::string_view> removed) {
    std::vector<record_ref> unused;
    std::vector<record_ref> required;
    for (const auto& row : view.records) {
        const auto found = view.record(row.reference);
        if (!found.record)
            continue;
        if (const auto* wall = std::get_if<wall_strip>(&found.record->value)) {
            auto& list = std::ranges::binary_search(removed, row.reference.id) ? unused : required;
            list.push_back(wall->lower_chain);
            list.push_back(wall->upper_chain);
        }
        if (const auto* portal = std::get_if<cave_portal>(&found.record->value)) {
            required.push_back(portal->band_bottom);
            if (portal->band_top)
                required.push_back(*portal->band_top);
        }
    }
    const auto before = [](record_ref left, record_ref right) { return compare_record_ref(left, right) < 0; };
    std::ranges::sort(required, before);
    std::erase_if(unused, [&](auto reference) { return std::ranges::binary_search(required, reference, before); });
    return unused;
}

struct record_projection {
    std::span<const patch_key_view> rim_only;
    std::span<const std::string_view> outside_walls;
    const map_effective_view& other;
    const map_effective_view* narrow = nullptr;
};

auto scene_records(const map_effective_view& view, const record_projection& projection) {
    std::vector<space_record_read> result;
    std::vector<record_ref> unused_exteriors;
    const auto unused_chains = wall_dependencies(view, projection.outside_walls);
    const auto same_record_ref = [](record_ref left, record_ref right) { return compare_record_ref(left, right) == 0; };
    for (const auto& row : view.records) {
        const auto found = view.record(row.reference);
        const auto* patch =
            projection.narrow ? projection.narrow->read(row.reference.anchor) : view.read(row.reference.anchor);
        const bool unavailable = !patch || patch->aside;
        if (unavailable && !projection.other.record_witness(row.reference.id) &&
            (std::ranges::binary_search(projection.outside_walls, row.reference.id) ||
             std::ranges::any_of(unused_chains, [&](auto ref) { return same_record_ref(ref, row.reference); })))
            continue;
        const auto* footprint = found.record ? std::get_if<space_footprint>(&found.record->value) : nullptr;
        if (footprint && row.reference.anchor == footprint->lattice &&
            std::ranges::find(projection.rim_only, footprint->lattice) != projection.rim_only.end()) {
            unused_exteriors.push_back(footprint->space);
            continue;
        }
        result.push_back(row);
    }
    std::erase_if(result, [&](const auto& row) {
        if (!projection.narrow || projection.other.record_witness(row.reference.id) ||
            std::ranges::find_if(unused_exteriors, [&](const auto& candidate) {
                return compare_record_ref(candidate, row.reference) == 0;
            }) == unused_exteriors.end())
            return false;
        const auto found = view.record(row.reference);
        const auto* space = found.record ? std::get_if<space_record>(&found.record->value) : nullptr;
        return space && space->kind == space_kind::exterior && !space->parent && !space->alias_of &&
               space->walls.empty() && space->portals.empty() && space->links.empty();
    });
    return result;
}

std::string record_contract_errors(const open_map& map, const std::shared_ptr<const scene_generation>& source,
                                   const scene_scope& scope, const scene_acquisition_result& answer,
                                   acquisition acquire, const effective_source_input* atlas) {
    std::ostringstream errors;
    check_closed(errors, answer, atlas);
    for (const auto& role : scope.surfaces.roles) {
        auto filtered = scope;
        filtered.surfaces.roles = std::span(&role, 1);
        const auto subset = acquire(map, source, filtered);
        check_closed(errors, subset, atlas);
        check_roles(errors, answer, subset, role, atlas);
    }
    return errors.str();
}

} // namespace

scene_box window_with_rim(const map_effective_view& view) {
    double margin = 0;
    for (const auto& floor : view.surfaces) {
        const auto cell = floor.ground.frame.lattice.cell_unit_metres;
        const auto scale = floor.pose ? floor.pose->scale : 1;
        margin = std::max(margin, scale * cell.numerator / cell.denominator);
    }
    const double x = view.scope.frame.x * 128.0;
    const double z = view.scope.frame.z * 128.0;
    return {x + view.scope.minimum.x - margin, 0, z + view.scope.minimum.z - margin,
            x + view.scope.maximum.x + margin, 0, z + view.scope.maximum.z + margin};
}

comparison compare_window(const open_map& map, const std::shared_ptr<const scene_generation>& source,
                          const window_case& window, acquisition_methods methods) {
    const auto expected = methods.whole(map, source, window.scope);
    const auto actual = methods.narrow(map, source, window.scope);
    const auto atlas = expected.scene ? std::optional(expected.scene->product().context().source()) : std::nullopt;
    const auto* complete_input = atlas ? &*atlas : nullptr;
    const auto actual_contract =
        record_contract_errors(map, source, window.scope, actual, methods.narrow, complete_input);
    const auto expected_contract =
        record_contract_errors(map, source, window.scope, expected, methods.whole, complete_input);
    if (!actual_contract.empty() || !expected_contract.empty())
        return {outcome::difference,
                describe(window) + " narrow=[" + actual_contract + "] whole=[" + expected_contract + ']'};
    if (!expected.scene) {
        const bool valid = valid_window_refusal(expected.status) &&
                           (!expected.detail || valid_window_refusal(expected.detail->reason));
        const bool matching = valid && actual.status == expected.status &&
                              (!actual.detail || valid_window_refusal(actual.detail->reason)) &&
                              (!actual.detail || !expected.detail || actual.detail->reason == expected.detail->reason);
        const auto state = matching ? outcome::whole_refusal
                           : valid && actual.status == status::capacity_exceeded && expected.status != actual.status
                               ? outcome::narrow_limit
                               : outcome::difference;
        return {state,
                describe(window) + " status narrow=" + describe(actual) + " whole=" + describe(expected),
                {},
                std::string("scene ") + status_name(expected.status)};
    }
    if (actual.status == status::capacity_exceeded)
        return {outcome::narrow_limit, describe(window) + ' ' + describe(actual)};
    if (!actual.scene)
        return {.result = outcome::difference,
                .description = describe(window) + " status narrow=" + describe(actual) + " whole=" + describe(expected),
                .narrow_reference_corrupt = actual.status == status::corrupt && actual.detail &&
                                            actual.detail->reason == refusal_reason::reference_missing};
    const auto narrow_view = actual.scene->surface_view();
    const auto whole_view_snapshot = expected.scene->surface_view();
    const auto outside = outside_rim_patches({narrow_view, whole_view_snapshot}, window.scope);
    auto authored = compare_authored_topology(*actual.scene, *expected.scene, window);
    if (!authored.missing.empty())
        return {outcome::difference, describe(window) + authored.missing};
    terrain_cut_count cut;
    compared_content compared;
    hidden_roofs_seen hidden_roofs;
    std::vector<std::string> matching_refusals;
    std::string refused_windows;
    const auto keep_matching_refusal = [&](const comparison& answer) {
        if (answer.result != outcome::whole_refusal)
            return false;
        matching_refusals.push_back(answer.whole_problem);
        refused_windows += (refused_windows.empty() ? describe(window) : "") + ' ' + answer.description;
        return true;
    };
    const auto with_cut = [&](comparison answer) {
        answer.cut = cut;
        answer.compared = compared;
        answer.visible_roofs = joined(hidden_roofs.visible_from_beside);
        answer.undrawn_roof_cells = joined(hidden_roofs.undrawn_cells);
        if (authored.unread_wall && (answer.result == outcome::equal || answer.result == outcome::paint_outside)) {
            std::ostringstream text;
            text << describe(window) << " unread wall or stairs " << authored.unread_wall->id << '@';
            add_patch(text, authored.unread_wall->anchor);
            answer.unread_wall_at_other_floor = authored.unread_wall_ground == wall_ground::other_floor;
            text << (answer.unread_wall_at_other_floor ? " at ground of another floor only" : " over no ground");
            answer.unread_wall = text.str();
        }
        if (answer.result == outcome::equal || answer.result == outcome::paint_outside ||
            answer.result == outcome::whole_refusal)
            for (const auto& reason : matching_refusals) {
                if (!answer.whole_problem.empty())
                    answer.whole_problem += '\n';
                answer.whole_problem += reason;
            }
        if (answer.result == outcome::equal)
            answer.description = refused_windows;
        return answer;
    };
    std::ostringstream missing;
    const auto has_record = [](const map_effective_view& view, std::string_view id) {
        const auto* row = view.record_witness(id);
        return row && view.record(row->reference).record != nullptr;
    };
    for (const auto id : window.expected_records) {
        if (!has_record(narrow_view, id))
            missing << " missing required narrow record " << id << ';';
        if (!has_record(whole_view_snapshot, id))
            missing << " missing required whole record " << id << ';';
    }
    if (!missing.str().empty())
        return with_cut({outcome::difference, describe(window) + missing.str()});
    std::optional<comparison> outside_paint;
    std::vector<std::string_view> narrow_hidden_walls;
    std::vector<std::string_view> whole_hidden_walls;
    const auto asks = [&](scene_channels channel) {
        return (static_cast<unsigned>(window.scope.channels) & static_cast<unsigned>(channel)) != 0;
    };
    if (asks(scene_channels::terrain)) {
        const auto narrow_terrain = terrain(*actual.scene);
        const auto whole_terrain = terrain(*expected.scene);
        const auto* narrow_error = std::get_if<refusal>(&narrow_terrain);
        if (const auto* error = std::get_if<refusal>(&whole_terrain)) {
            const auto reason = std::to_string(static_cast<unsigned>(error->reason));
            const auto same =
                narrow_error && narrow_error->reason == error->reason && valid_window_refusal(error->reason);
            if (!same)
                return with_cut({outcome::difference,
                                 describe(window) + " whole terrain refused reason=" + reason,
                                 {},
                                 "terrain " + reason});
            keep_matching_refusal(
                {outcome::whole_refusal, "terrain refused reason=" + reason, {}, "terrain " + reason});
        } else if (narrow_error) {
            const auto state = narrow_error->reason == refusal_reason::work_capacity_exceeded ? outcome::narrow_limit
                                                                                              : outcome::difference;
            return {state, describe(window) + " narrow terrain refused reason=" +
                               std::to_string(static_cast<unsigned>(narrow_error->reason)) +
                               " budget=" + std::string(narrow_error->budget().view())};
        } else {
            const auto& narrow_faces = std::get<terrain_canonical>(narrow_terrain);
            const auto& whole_faces = std::get<terrain_canonical>(whole_terrain);
            if (const auto missing_face = missing_ground_faces(authored.ground, narrow_faces))
                return with_cut({outcome::difference, describe(window) + " narrow " + *missing_face});
            if (const auto missing_face = missing_ground_faces(authored.ground, whole_faces))
                return with_cut({outcome::difference, describe(window) + " whole " + *missing_face});

            const auto raw_walls = authored_wall_faces(*expected.scene, authored.walls);
            if (const auto* failure = std::get_if<refusal>(&raw_walls))
                return with_cut({outcome::difference, describe(window) + " authored wall refused reason=" +
                                                          std::to_string(static_cast<unsigned>(failure->reason))});
            const auto& faces = std::get<std::pmr::vector<terrain_canonical_face>>(raw_walls);
            if (const auto missing_face = missing_wall_face(faces, narrow_faces))
                return with_cut({outcome::difference, describe(window) + " narrow lacks " + *missing_face});
            if (const auto missing_face = missing_wall_face(faces, whole_faces))
                return with_cut({outcome::difference, describe(window) + " whole lacks " + *missing_face});

            const auto footprint = window_with_rim(whole_view_snapshot);
            const auto displayed_narrow = visible_faces(narrow_faces, narrow_view, footprint);
            const auto displayed_whole = visible_faces(whole_faces, whole_view_snapshot, footprint, outside);
            if (const auto unpainted = compare_floor_paint(*expected.scene, window.scope.surfaces,
                                                           {displayed_narrow, displayed_whole}, compared))
                return with_cut({outcome::difference, describe(window) + *unpainted});
            if (const auto delta =
                    first_difference("terrain face", displayed_narrow, displayed_whole, same_face, add_face))
                return {outcome::difference, describe(window) + ' ' + *delta};
            compared[compared_kind::walls] = compared_walls(displayed_narrow, window.scope.surfaces);
            narrow_hidden_walls = off_window_walls(narrow_faces, displayed_narrow);
            whole_hidden_walls = off_window_walls(whole_faces, displayed_whole);
            if (auto paint_delta = compare_paint(*actual.scene, *expected.scene, footprint, outside, cut, faces)) {
                paint_delta->description = describe(window) + ' ' + paint_delta->description;
                if (!keep_matching_refusal(*paint_delta)) {
                    if (paint_delta->result != outcome::paint_outside)
                        return with_cut(std::move(*paint_delta));
                    outside_paint = std::move(paint_delta);
                }
            }
            compared[compared_kind::triangles] = cut.narrow_triangles;
        }
    }
    if (asks(scene_channels::terrain) || asks(scene_channels::rooms)) {
        if (auto link = compare_visible_links({narrow_view, whole_view_snapshot}, window.scope.surfaces, compared))
            return with_cut({outcome::difference, describe(window) + ' ' + *link});
    }
    const auto narrow_records = scene_records(narrow_view, {{}, narrow_hidden_walls, whole_view_snapshot});
    const auto whole_records =
        scene_records(whole_view_snapshot, {outside, whole_hidden_walls, narrow_view, &narrow_view});
    if (const auto delta = first_difference("held record", narrow_records, whole_records, same_record, add_record))
        return with_cut({outcome::difference, describe(window) + ' ' + *delta});
    if (auto seats = compare_authored_seats(*actual.scene, *expected.scene, window.scope))
        return with_cut({outcome::difference, describe(window) + ' ' + *seats});
    if (auto observation = compare_observations(*actual.scene, *expected.scene, window.scope, compared);
        observation && !keep_matching_refusal(*observation)) {
        observation->description = describe(window) + ' ' + observation->description;
        return with_cut(std::move(*observation));
    }
    if (std::ranges::find(matching_refusals, "rooms NotRepresentable") == matching_refusals.end()) {
        auto hidden = compare_hidden_roofs(map, *actual.scene, *expected.scene, window.scope, hidden_roofs);
        compared[compared_kind::hidden_roofs] = hidden_roofs.in_window;
        compared[compared_kind::roofs_hidden_from_beside] = hidden_roofs.from_beside;
        compared[compared_kind::drawn_roof_cells] = hidden_roofs.drawn_cells;
        if (hidden && !keep_matching_refusal(*hidden)) {
            hidden->description = describe(window) + ' ' + hidden->description;
            return with_cut(std::move(*hidden));
        }
    }
    if (auto water_delta = compare_water(map, actual, expected, window.scope, compared);
        water_delta && !keep_matching_refusal(*water_delta)) {
        water_delta->description = describe(window) + ' ' + water_delta->description;
        return with_cut(std::move(*water_delta));
    }
    if (auto plant_delta = compare_plants(map, source, window, compared);
        plant_delta && !keep_matching_refusal(*plant_delta)) {
        plant_delta->description = describe(window) + ' ' + plant_delta->description;
        return with_cut(std::move(*plant_delta));
    }
    if (outside_paint)
        return with_cut(std::move(*outside_paint));
    if (!outside.empty()) {
        std::ostringstream text;
        text << describe(window) << " rim-only";
        for (const auto patch : outside) {
            text << ' ';
            add_patch(text, patch);
        }
        return with_cut({outcome::rim_only, text.str()});
    }
    if (!matching_refusals.empty() && std::ranges::none_of(compared.rows, [](auto count) { return count != 0; }))
        return with_cut({outcome::whole_refusal, describe(window) + ' ' + matching_refusals.front()});
    return with_cut({outcome::equal, {}});
}

} // namespace map_window_oracle
