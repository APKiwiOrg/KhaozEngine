#include "placement_cell_scene.hpp"

#include "common/fp_scope.hpp"
#include "membership_prism_piece.hpp"
#include "membership_record_index.hpp"
#include "paint_clip.hpp"
#include "scene_generation.hpp"
#include "space_geometry.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <limits>
#include <new>
#include <stdexcept>

namespace khaoz::worlddata::map {
namespace {

using status = scoped_scene_status;
using reason = refusal_reason;

constexpr std::array cell_surface_roles{surface_role::support_floor, surface_role::ceiling,
                                        surface_role::paint_override};
constexpr float world_frame_grid = 128.0F;

std::int16_t nearest_frame(double middle) noexcept {
    const auto frame = std::nearbyint(static_cast<float>(middle) / world_frame_grid);
    constexpr auto low = std::numeric_limits<std::int16_t>::min();
    constexpr auto high = std::numeric_limits<std::int16_t>::max();
    return static_cast<std::int16_t>(std::clamp(frame, static_cast<float>(low), static_cast<float>(high)));
}

float outward_lower(double position) noexcept {
    const auto local = static_cast<float>(position);
    return local > position ? std::nextafter(local, -std::numeric_limits<float>::infinity()) : local;
}

float outward_upper(double position) noexcept {
    const auto local = static_cast<float>(position);
    return local < position ? std::nextafter(local, std::numeric_limits<float>::infinity()) : local;
}

space_scope roof_scope(scene_box bounds, const space_query_limits& limits) noexcept {
    const membership_frame frame{nearest_frame(bounds.min_x / 2 + bounds.max_x / 2),
                                 nearest_frame(bounds.min_z / 2 + bounds.max_z / 2)};
    const double x = static_cast<double>(frame.x) * world_frame_grid,
                 z = static_cast<double>(frame.z) * world_frame_grid;
    return {frame,
            {outward_lower(bounds.min_x - x), outward_lower(bounds.min_z - z)},
            {outward_upper(bounds.max_x - x), outward_upper(bounds.max_z - z)},
            {},
            {},
            cell_surface_roles,
            {},
            limits};
}

scene_channels placement_channels(bool roof) noexcept {
    return static_cast<scene_channels>(static_cast<unsigned>(scene_channels::placements) |
                                       static_cast<unsigned>(scene_channels::annotations) |
                                       (roof ? static_cast<unsigned>(scene_channels::rooms) : 0U));
}

scene_box union_xz(scene_box initial, scene_box included) noexcept {
    return {std::min(initial.min_x, included.min_x), 0, std::min(initial.min_z, included.min_z),
            std::max(initial.max_x, included.max_x), 0, std::max(initial.max_z, included.max_z)};
}

bool same_xz(scene_box first, scene_box second) noexcept {
    return first.min_x == second.min_x && first.min_z == second.min_z && first.max_x == second.max_x &&
           first.max_z == second.max_z;
}

scene_box required_geometry(scene_box bounds, const scene_witness& witness, const scene_generation& source) {
    const auto& metadata = source.contents().rows;
    for (const auto& key : witness.required)
        if (key.kind == "Patch" || key.kind == "Record" || key.kind == "Surface") {
            const auto row = metadata.find({key.kind, key.id});
            if (row != metadata.end())
                bounds = union_xz(bounds, row->second.bounds);
        }
    return bounds;
}

scene_box prism_bounds(const fp::FpScope& fp, const water_domain& domain, const resource_pose* pose) {
    std::optional<scene_box> bounds;
    const ground_frame frame{domain.frame, 0};
    const auto pieces = domain.rects.size() + domain.rings.size();
    for (std::size_t rank = 0; rank < pieces; ++rank) {
        const membership_prism_piece piece{domain, rank};
        for (std::size_t index = 0; index < piece.size(); ++index) {
            exact_xz point{};
            if (frame_world(frame, piece.address(index), point) != exact_status::ok)
                throw paint::precision_error{};
            if (pose != nullptr)
                point = paint::take(pose->xz(fp, point));
            const auto x = point.x.to_double(fp), z = point.z.to_double(fp);
            const scene_box corner{x, 0, z, x, 0, z};
            bounds = bounds ? union_xz(*bounds, corner) : corner;
        }
    }
    if (!bounds)
        reject(refusal(reason::water_domain_empty).operation("PlacementCell.RoomDomain"));
    return *bounds;
}

void fail(scene_acquisition_result& result, status state, std::optional<refusal> detail = {}) noexcept {
    result.scene.reset();
    result.witness.complete_for_scope = false;
    result.witness.whole_world_complete = false;
    result.witness.known_empty.clear();
    result.status = state;
    if (detail && detail->reason == reason::out_of_memory)
        result.status = status::out_of_memory;
    result.detail = std::move(detail);
}

void enlarge(const fp::FpScope& fp, scene_box& bounds, scene_acquisition_result& acquired) {
    const auto view = acquired.scene->surface_view();
    auto measured =
        membership_record_index::build(view, static_cast<std::size_t>(acquired.scene->limits().demand.prepared_bytes));
    if (const auto* error = std::get_if<membership_prepare_failure>(&measured)) {
        require_memory(*error);
        fail(acquired, status::capacity_exceeded, refusal(reason::work_capacity_exceeded).budget("MaxPreparedBytes"));
        return;
    }
    const auto records = std::get<membership_record_index>(std::move(measured));
    const auto ordered = records.witness_order();
    for (std::size_t i = 0; i < ordered.size(); ++i) {
        const auto* record = ordered[i];
        if (record == nullptr) {
            fail(acquired, status::incomplete,
                 refusal(reason::patch_unavailable)
                     .record_id(view.records[i].reference.id)
                     .patch(view.records[i].reference.anchor));
            return;
        }
        if (const auto* prism = std::get_if<prism_domain>(&record->value)) {
            const auto pose = pose_for(view.records[i].pose);
            bounds = union_xz(bounds, prism_bounds(fp, prism->footprint, pose_ptr(pose)));
        }
    }
}

void cumulative_capacity(std::optional<refusal>& detail, placement_scene_usage held) {
    if (!detail || !detail->has(refusal_field::budget))
        return;
    std::int64_t prior = 0;
    if (detail->budget().view() == "MaxPatchScopes")
        prior = held.patch_scopes;
    else if (detail->budget().view() == "MaxPreparedBytes")
        prior = static_cast<std::int64_t>(held.retained_bytes);
    if (prior == 0)
        return;
    if (detail->has(refusal_field::limit))
        detail->limit(detail->limit() + prior);
    if (detail->has(refusal_field::actual_count)) {
        const auto asked = detail->actual_count();
        const auto room = std::numeric_limits<std::int64_t>::max() - asked;
        detail->actual_count(asked + std::min(room, prior));
    }
}

scene_acquisition_result take_scene(const open_map& map, const scoped_scene& window, const scene_scope& scope,
                                    placement_scene_usage used) {
    auto limits = window.limits();
    const auto retained = static_cast<std::uint64_t>(limits.demand.prepared_bytes);
    used.retained_bytes = std::min(retained, used.retained_bytes);
    limits.demand.prepared_bytes -= static_cast<std::int64_t>(used.retained_bytes);
    limits.patch_scopes = std::max(0, limits.patch_scopes - used.patch_scopes);
    auto result = acquire_scene(map, window.generation_owner(), scope, limits);
    cumulative_capacity(result.detail, used);
    cumulative_capacity(result.capacity, used);
    return result;
}

} // namespace

placement_cell_scene_result acquire_placement_cell(const open_map& map, const scoped_scene& window,
                                                   const placement_cell_key& key,
                                                   placement_scene_usage usage) noexcept {
    placement_cell_scene_result answer;
    auto& acquired = answer.acquired;
    try {
        const fp::FpScope fp;
        const auto tile_size = window.generation().lease().picture().root->tile_size();
        auto bounds = paint::take(placement_cell_coverage(key, tile_size));
        const bool roof = key.cohort == 1;
        const auto base = window.acquisition().view().scope;
        scene_scope scope{roof ? roof_scope(bounds, base.limits) : base, bounds, placement_channels(roof)};
        acquired = take_scene(map, window, scope, usage);
        auto scopes = acquired.work.patch_scopes;
        if (roof && acquired.scene) {
            const auto initial = acquired.scene;
            const auto initial_bytes = acquired.work.retained_bytes;
            bounds = required_geometry(bounds, acquired.witness, window.generation());
            for (;;) {
                auto expanded = bounds;
                enlarge(fp, expanded, acquired);
                if (!acquired.scene || (same_xz(expanded, bounds) && answer.reacquisitions != 0))
                    break;
                bounds = expanded;
                scope.surfaces = roof_scope(bounds, base.limits);
                auto held = usage;
                held.retained_bytes += initial_bytes;
                if (initial != acquired.scene)
                    held.retained_bytes += acquired.work.retained_bytes;
                held.patch_scopes += scopes;
                ++answer.reacquisitions;
                acquired = take_scene(map, window, scope, held);
                scopes += acquired.work.patch_scopes;
                if (!acquired.scene)
                    break;
            }
        }
        acquired.work.patch_scopes = scopes;
    } catch (const refusal_error& error) {
        fail(acquired, status::invalid, error.detail);
    } catch (const paint::precision_error&) {
        fail(acquired, status::not_representable, refusal(reason::geometry_not_representable));
    } catch (const std::bad_alloc&) {
        fail(acquired, status::out_of_memory, refusal(reason::out_of_memory));
    } catch (const std::length_error&) {
        fail(acquired, status::out_of_memory, refusal(reason::out_of_memory));
    }
    return answer;
}

} // namespace khaoz::worlddata::map
