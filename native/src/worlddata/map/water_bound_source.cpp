#include "water_bound_source.hpp"

#include "map_text.hpp"
#include "membership_patch_geometry.hpp"
#include "scene_bound_preparation.hpp"
#include "water_bound_plan.hpp"

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <tuple>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;
using status = space_refinement_status;

bool ordered_face(const water_bound_face& a, const water_bound_face& b) {
    if (const auto order = ordinal_compare(a.key.owner, b.key.owner); order != 0)
        return order < 0;
    if (const auto order = key_compare(a.key.patch, b.key.patch); order != 0)
        return order < 0;
    return std::tie(a.key.cell, a.key.parent, a.key.child, a.key.side) <
           std::tie(b.key.cell, b.key.parent, b.key.child, b.key.side);
}

water_bound_gap context_failure(const membership_cold_failure& failed) {
    require_memory(failed);
    if (const auto& error = failed.reason(); error) {
        switch (failed.status()) {
        case membership_status::capacity_exceeded:
            return {status::capacity_exceeded, *error, "context faces"};
        case membership_status::missing_geometry:
            return {status::missing_geometry, *error, "missing bound geometry"};
        case membership_status::not_representable:
            return {status::not_representable, *error, "overflow"};
        default:
            return {status::invalid, *error, "invalid bound geometry"};
        }
    }
    return {status::not_representable, space_refusal(reason::geometry_not_representable), "overflow"};
}

void append_physical(water_bound_faces& output, const ground_shape_view& shape, patch_key_view key, std::int32_t slot) {
    const auto& rect = shape.rectangle;
    const auto x = slot % slot_cells_per_side - rect.min_x;
    const auto z = slot / slot_cells_per_side - rect.min_z;
    if (x < 0 || z < 0 || x >= rect.width || z >= rect.depth)
        return;
    const auto offset = static_cast<std::size_t>(z * rect.width + x);
    for (auto index = shape.first_face[offset]; index < shape.first_face[offset + 1]; ++index) {
        const auto& face = shape.faces[index];
        output.faces.push_back({{key.surface_id, key, face.slot_cell, face.parent, face.child, boundary_side::front},
                                {shape.exact[face.a], shape.exact[face.b], shape.exact[face.c]}});
    }
}

bool append_opening(water_bound_faces& output, const membership_bound_context& context, record_ref opening,
                    membership_cell_demand cell) {
    const auto faces = context.opening_faces(opening, cell);
    const auto patch = context.view().reads[cell.read].key;
    for (std::size_t i = 0; i < faces.size(); ++i)
        output.faces.push_back({{opening.id, patch, static_cast<std::uint16_t>(cell.slot), static_cast<std::uint8_t>(i),
                                 0, boundary_side::front},
                                faces[i]});
    return !faces.empty();
}

} // namespace

bound_source_result read_water_bound_plan(const membership_bound_context& context, const water_bound_plan& plan) {
    water_bound_faces output;
    for (const auto& request : plan.cells) {
        if (const auto& opening = request.opening; opening) {
            if (!append_opening(output, context, *opening, request.cell))
                return context_failure(unprepared_membership(context.view(), request.cell, "Opening", opening));
        } else if (const auto* patch = context.physical(request.cell)) {
            append_physical(output, *patch, context.view().reads[request.cell.read].key, request.cell.slot);
        } else {
            return context_failure(unprepared_membership(context.view(), request.cell, "Faces"));
        }
    }
    output.compatibility = plan.compatibility;
    std::ranges::sort(output.faces, ordered_face);
    std::ranges::sort(output.compatibility, [](const auto& a, const auto& b) {
        const auto order = key_compare(a.patch, b.patch);
        return order == 0 ? a.slot < b.slot : order < 0;
    });
    return output;
}

bound_source_result read_water_bound_faces(const fp::FpScope& scope, const map_effective_view& view,
                                           const water_bound_request& request, const space_refinement_limits& limits,
                                           water_work_meter* meter, scene_acquisition_admission::workspace* scene) {
    water_bound_planner planner(view, limits, meter);
    auto collected = planner.plan(scope, request);
    if (auto* gap = std::get_if<water_bound_gap>(&collected))
        return std::move(*gap);
    const auto& plan = std::get<water_bound_plan>(collected);
    if (plan.cells.empty())
        return water_bound_faces{{}, plan.compatibility};

    const membership_context_limits context_limits{static_cast<std::size_t>(limits.context_patches),
                                                   static_cast<std::size_t>(limits.context_faces), nullptr, false,
                                                   scene_bound_preparation(scene)};
    auto prepared =
        membership_bound_context::prepare(view, plan.cells, context_limits, std::move(planner).take_validation(),
                                          membership_opening_mode::exact_triangles);
    if (const auto* failure = std::get_if<membership_cold_failure>(&prepared))
        return context_failure(*failure);
    return read_water_bound_plan(std::get<membership_bound_context>(prepared), plan);
}

} // namespace khaoz::worlddata::map
