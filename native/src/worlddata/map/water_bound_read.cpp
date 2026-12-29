#include "water_bound_read.hpp"

#include "map_text.hpp"
#include "paint_clip.hpp"
#include "refusal_error.hpp"
#include "water_bound_chunks.hpp"
#include "water_diagnostics.hpp"

#include <algorithm>
#include <limits>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

using status = space_refinement_status;
using reason = refusal_reason;

water_bound_read unread(std::optional<std::string_view> surface, std::string detail) {
    water_bound_read result;
    result.surface = surface;
    result.status = status::missing_geometry;
    space_refusal finding(reason::reference_missing);
    if (surface)
        finding.detail.surface_id(*surface);
    result.gap = water_bound_gap{status::missing_geometry, std::move(finding), std::move(detail)};
    return result;
}

void gap(water_bound_read& result, patch_key_view patch, surface_patch_status observed, bool missing_payload) {
    if (result.gap)
        return;
    result.status = status::missing_geometry;
    space_refusal finding(reason::patch_unavailable);
    finding.detail.patch(patch).surface_id(patch.surface_id);
    finding.patch_status = observed;
    auto detail = "patch " + water_patch_name(patch) + ": " + std::string(water_patch_status(observed));
    if (missing_payload)
        detail += " without payload";
    result.gap = water_bound_gap{status::missing_geometry, std::move(finding), std::move(detail)};
}

bool failed(water_bound_read& result, water_bound_gap failure) {
    result.status = failure.status;
    result.gap = std::move(failure);
    result.geometry = {};
    return false;
}

membership_rect rectangle(const ground_frame& frame, lattice_rect cells) {
    exact_xz first, last;
    if (frame_world(frame, {cells.min_x, cells.min_z, 1}, first) != exact_status::ok ||
        frame_world(frame, {cells.max_x, cells.max_z, 1}, last) != exact_status::ok)
        throw paint::precision_error{};
    return {{std::min(first.x, last.x), std::min(first.z, last.z)},
            {std::max(first.x, last.x), std::max(first.z, last.z)}};
}

water_bound_gap cell_capacity(patch_key_view patch, std::int32_t limit, water_bound_chunk chunk) {
    space_refusal error(reason::work_capacity_exceeded);
    error.detail.budget("MaxSourceFacesPerBound")
        .actual_count(-chunk.faces)
        .limit(limit)
        .patch(patch)
        .surface_id(patch.surface_id);
    return {status::capacity_exceeded, std::move(error), "water bound read: source faces in one cell"};
}

} // namespace

water_bound_read read_water_bound(const fp::FpScope& scope, const map_effective_view& view,
                                  const water_bound_request& request, const space_refinement_limits& limits,
                                  water_work_meter& meter, bool upper) {
    const horizontal_opening* opening = nullptr;
    const auto& bound = request.bound;
    if (bound.kind == bound_kind::horizontal_opening) {
        if (const auto& reference = bound.opening; reference) {
            const auto row = view.record(*reference);
            if (row.record != nullptr)
                opening = std::get_if<horizontal_opening>(&row.record->value);
        }
        if (opening == nullptr)
            return unread(std::nullopt,
                          "opening '" + std::string(bound.opening ? bound.opening->id : "") + "' is unavailable");
    }
    cell_mask opening_slots;
    if (opening != nullptr)
        for (const auto slot : opening->slot_cells)
            static_cast<void>(opening_slots.add(slot));
    const auto legacy = bound.kind == bound_kind::legacy_exterior_v1;
    const auto fallback = legacy ? std::optional(request.footprint.lattice.surface_id) : std::nullopt;
    const auto id = opening != nullptr ? std::optional(opening->patch.surface_id)
                    : bound.surface_id ? bound.surface_id
                                       : fallback;
    const auto* surface = id ? view.surface(*id) : nullptr;
    if (surface == nullptr)
        return unread(id, "surface '" + std::string(id.value_or("")) + "' is unavailable");

    const auto& frame = surface->ground.frame;
    const auto found = cell_range(frame, request.area.minimum, request.area.maximum);
    const auto* range = std::get_if<lattice_rect>(&found);
    if (range == nullptr)
        throw paint::precision_error{};
    water_bound_read result;
    result.frame = frame;
    result.surface = surface->ground.id;
    const auto traversal = water_bound_candidates(*range);
    if (!traversal.cells)
        return result;
    meter.charge_bound_traversal(traversal);
    const auto first_x = floor_slot(range->min_x);
    const auto first_z = floor_slot(range->min_z);
    const auto last_x = floor_slot(range->max_x - 1);
    const auto last_z = floor_slot(range->max_z - 1);

    for (auto sz = first_z; sz <= last_z; ++sz) {
        for (auto sx = first_x; sx <= last_x; ++sx) {
            const patch_key_view key{surface->ground.id, sx, sz};
            if (opening != nullptr && key != opening->patch)
                continue;
            const auto observed = view.patch(key);
            if (observed.status == surface_patch_status::known_empty)
                continue;
            if (observed.status != surface_patch_status::present || observed.payload == nullptr) {
                gap(result, key, observed.status, observed.status == surface_patch_status::present);
                continue;
            }

            result.patches.push_back(key);
            const auto stop = [](std::int64_t slot) {
                constexpr auto max = std::numeric_limits<std::int64_t>::max();
                const auto bound = signed_product(slot + 1, slot_cells_per_side);
                return fits_int64(bound) ? low_int64(bound) : max;
            };
            const lattice_rect inside{std::max(range->min_x, sx * slot_cells_per_side),
                                      std::max(range->min_z, sz * slot_cells_per_side),
                                      std::min(range->max_x, stop(sx)), std::min(range->max_z, stop(sz))};
            const auto& patch = observed.payload->data();
            const auto faces = [&](lattice_cell position) {
                const auto slot = slot_cell(position.x, position.z);
                if (opening != nullptr) {
                    if (!opening_slots.contains(slot))
                        return std::int64_t{0};
                    const auto counted = count_membership_opening_faces(patch, slot);
                    if (const auto* error = std::get_if<membership_cold_failure>(&counted)) {
                        require_memory(*error);
                        if (const auto& problem = error->reason(); problem)
                            reject(problem->detail);
                        throw paint::precision_error{};
                    }
                    return static_cast<std::int64_t>(std::get<std::size_t>(counted));
                }
                const auto counted = count_acquired_cell_faces(surface->ground, patch, slot);
                if (const auto* refusal = std::get_if<khaoz::worlddata::map::refusal>(&counted))
                    reject(*refusal);
                return std::get<std::int64_t>(counted);
            };

            water_bound_chunks(inside, limits.source_faces_per_bound, faces, [&](const water_bound_chunk& chunk) {
                if (chunk.faces < 0)
                    return failed(result, cell_capacity(key, limits.source_faces_per_bound, chunk));
                if (chunk.faces == 0 && !legacy)
                    return true;
                std::optional<scene_acquisition_admission::workspace> chunk_work;
                if (auto* scene = meter.scene())
                    chunk_work.emplace(scene->subscope());
                auto* preparation = chunk_work ? &*chunk_work : nullptr;
                meter.charge_read(chunk.faces, preparation);
                auto read = read_water_bound_faces(
                    scope, view, {request.footprint_id, request.footprint, bound, rectangle(frame, chunk.bounds)},
                    limits, nullptr, preparation);
                if (auto* failure = std::get_if<water_bound_gap>(&read)) {
                    if (failure->status != status::missing_geometry)
                        return failed(result, std::move(*failure));
                    if (!result.gap) {
                        result.status = status::missing_geometry;
                        result.gap = std::move(*failure);
                    }
                    return true;
                }
                auto& contents = std::get<water_bound_faces>(read);
                auto& output = result.geometry;
                if (auto* scene = meter.scene())
                    scene->reserve(224U * contents.faces.size() + 40U * contents.compatibility.size());
                if (upper)
                    meter.count_upper_faces(static_cast<std::int32_t>(contents.faces.size()));
                else
                    meter.count_lower_faces(static_cast<std::int32_t>(contents.faces.size()));
                output.faces.insert(output.faces.end(), contents.faces.begin(), contents.faces.end());
                output.compatibility.insert(output.compatibility.end(), contents.compatibility.begin(),
                                            contents.compatibility.end());
                return true;
            });
            if (result.status != status::complete && result.status != status::missing_geometry)
                return result;
        }
    }
    return result;
}

} // namespace khaoz::worlddata::map
