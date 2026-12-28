#include "membership_bound_context.hpp"
#include "common/fp_scope.hpp"
#include "filled.hpp"

#include "membership_patch_geometry.hpp"
#include "space_geometry.hpp"
#include "space_links.hpp"

#include <algorithm>
#include <array>
#include <limits>
#include <new>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

using enum membership_status;
using enum refusal_reason;
const membership_cold_failure capacity{capacity_exceeded, {}};
const membership_cold_failure precision{not_representable, {}};

bool same_ref(record_ref a, record_ref b) noexcept { return a.anchor == b.anchor && a.id == b.id; }

membership_cold_failure with_reason(const refusal& cause) noexcept {
    space_refusal reason{cause.reason};
    reason.detail = cause;
    return {project_membership_refusal(reason), reason};
}

membership_cold_failure count_failure(const map_effective_view& view, membership_cell_demand cell,
                                      std::string_view budget, std::size_t count, std::size_t limit) noexcept {
    space_refusal reason{work_capacity_exceeded};
    reason.detail.budget(budget)
        .patch(view.reads[cell.read].key)
        .slot_cell(cell.slot)
        .actual_count(static_cast<std::int64_t>(count))
        .limit(static_cast<std::int64_t>(limit));
    return {capacity_exceeded, reason};
}

using parents = std::array<membership_parent_vertices, max_cell_triangles>;

std::variant<patch_cell, membership_cold_failure> opening_cell(const surface_patch_view& patch,
                                                               std::int32_t slot) noexcept {
    const auto local = patch_coordinates(patch, slot);
    if (slot < 0 || slot >= 4096 || !patch_has_cell(patch, local) || patch_present(patch, local)) {
        const auto reason = slot < 0 || slot >= 4096        ? value_outside_range
                            : !patch_has_cell(patch, local) ? surface_address_out_of_patch
                                                            : space_opening_cells_invalid;
        auto error = refusal(reason)
                         .patch(patch.key)
                         .slot_cell(slot)
                         .cell_x(local.x)
                         .cell_z(local.z)
                         .actual_integer(slot)
                         .field_path("SlotCells");
        if (reason == value_outside_range)
            error.minimum_integer(0).maximum_integer(4095);
        return with_reason(error);
    }
    return local;
}

std::variant<std::size_t, membership_cold_failure> opening_count(const surface_patch_view& patch,
                                                                 std::int32_t slot) noexcept {
    const auto location = opening_cell(patch, slot);
    if (const auto* failure = std::get_if<membership_cold_failure>(&location))
        return *failure;
    const auto cell = *std::get_if<patch_cell>(&location);
    const auto& value = patch.cells[static_cast<std::size_t>(cell.z) * static_cast<std::size_t>(patch.rectangle.width) +
                                    static_cast<std::size_t>(cell.x)];
    const auto split = split_sw_ne(heights_of(patch, cell.x, cell.z), {value.cut, value.rotation, value.topology});
    if (const auto* error = std::get_if<refusal>(&split))
        return with_reason(*error);
    cell_triangles triangles;
    return triangulate(value.overlay == 0 ? std::uint8_t{0} : value.cut, value.rotation, *std::get_if<bool>(&split),
                       triangles);
}

std::variant<std::size_t, membership_cold_failure>
make_opening_parents(const fp::FpScope& fp, const validated_ground& input, std::int32_t slot, parents& into) noexcept {
    const auto location = opening_cell(input.patch(), slot);
    if (const auto* failure = std::get_if<membership_cold_failure>(&location))
        return *failure;
    const auto local = *std::get_if<patch_cell>(&location);
    const auto anchor = submission_anchor_of(input);
    if (!std::holds_alternative<submission_anchor>(anchor))
        return precision;
    const membership_patch_geometry geometry(fp, input, *std::get_if<submission_anchor>(&anchor));
    std::size_t count = 0;
    if (!geometry.parents(local, into, count))
        return precision;
    return count;
}

std::variant<membership_prepared_triangles, membership_cold_failure>
build_plane(const fp::FpScope& fp, const validated_ground& input, std::int32_t slot, const resource_pose* pose) {
    parents source;
    const auto parent_count = make_opening_parents(fp, input, slot, source);
    if (const auto* failure = std::get_if<membership_cold_failure>(&parent_count))
        return *failure;
    std::array<std::array<exact_point, 3>, max_cell_triangles> triangles;
    const bool flip = input.surface().frame.lattice.rows == row_direction::positive_z;
    const auto count = std::get<std::size_t>(parent_count);
    for (std::size_t i = 0; i < count; ++i) {
        const auto& v = source[i].corners;
        const auto& b = v[flip ? 2 : 1];
        const auto& c = v[flip ? 1 : 2];
        if (!membership_normal(fp, v[0], b, c, true))
            return precision;
        auto& triangle = triangles[i];
        triangle = {v[0].exact, b.exact, c.exact};
        if (pose != nullptr)
            for (auto& point : triangle) {
                const auto world = pose->point(fp, point);
                if (const auto* issue = std::get_if<refusal>(&world))
                    return with_reason(*issue);
                const auto* placed = std::get_if<exact_point>(&world);
                if (placed == nullptr)
                    return precision;
                point = *placed;
            }
    }
    membership_prepared_triangles result;
    auto bytes = std::numeric_limits<std::size_t>::max();
    const auto status = prepare_triangles(fp, std::span{triangles}.first(count), bytes, result);
    return status == membership_prepare_status::complete
               ? std::variant<membership_prepared_triangles, membership_cold_failure>(std::move(result))
               : std::variant<membership_prepared_triangles, membership_cold_failure>(precision);
}

struct captured_demand {
    record_ref ref;
    membership_cell_demand cell;
};

membership_cold_failure opening_owner_failure(record_ref ref, patch_key_view key, std::int32_t slot,
                                              const horizontal_opening* opening) noexcept {
    const auto reason = opening == nullptr      ? reference_missing
                        : opening->patch != key ? authored_ownership_mismatch
                                                : space_opening_ownership_invalid;
    return with_reason(refusal(reason).record_id(ref.id).patch(key).slot_cell(slot).operation("PrepareBounds"));
}

} // namespace

std::variant<std::size_t, membership_cold_failure>
validate_membership_patch(const map_effective_view& view, patch_key_view key, membership_patch_validation& validated,
                          std::size_t limit, std::string_view operation) {
    const auto* surface = view.surface(key.surface_id);
    const auto* row = view.read(key);
    const auto live = view.patch(key);
    if (surface == nullptr || row == nullptr || live.status != surface_patch_status::present ||
        live.payload == nullptr) {
        space_refusal reason{surface == nullptr ? reference_missing : patch_unavailable};
        reason.detail.surface_id(key.surface_id).patch(key).operation(operation);
        if (surface != nullptr)
            reason.patch_status = live.status;
        return membership_cold_failure{missing_geometry, reason};
    }
    const auto index = static_cast<std::size_t>(row - view.reads.data());
    if (validated[index])
        return index;
    const auto count =
        static_cast<std::size_t>(std::ranges::count_if(validated, [](const auto& patch) { return patch.has_value(); }));
    if (count >= limit)
        return count_failure(view, {index, 0}, "MaxContextPatches", count + 1, limit);
    auto result = validate_ground(surface->ground, *live.payload);
    if (const auto* error = std::get_if<refusal>(&result))
        return with_reason(*error);
    validated[index] = std::get<validated_ground>(result);
    return index;
}

membership_cold_failure unprepared_membership(const map_effective_view& view, membership_cell_demand cell,
                                              std::string_view operation, std::optional<record_ref> opening) noexcept {
    auto detail =
        refusal(context_demand_unprepared).patch(view.reads[cell.read].key).slot_cell(cell.slot).operation(operation);
    if (opening)
        detail.record_id(opening->id);
    // The caller's mistake, never missing ground.
    return {membership_status::context_unprepared, with_reason(detail).reason};
}

std::variant<membership_bound_context, membership_cold_failure>
membership_bound_context::prepare(const map_effective_view& view, std::span<const membership_bound_request> requests,
                                  membership_context_limits limits, membership_patch_validation validated) try {
    const fp::FpScope fp;
    membership_bound_context result;
    result.view_ = &view;
    result.validated_ = std::move(validated);
    result.validated_.resize(view.reads.size());
    result.patches_.resize(view.reads.size());
    std::vector<std::size_t> per_patch(view.reads.size());
    std::vector<captured_demand> opening_requests;
    std::size_t count = 0;
    for (const auto& demand : requests) {
        const auto cell = demand.cell;
        if (!cell.valid_for(view))
            return membership_cold_failure{invalid, {}};
        const auto key = view.reads[cell.read].key;
        const auto patch_result =
            validate_membership_patch(view, key, result.validated_, limits.patches, "PrepareBounds");
        if (const auto* failure = std::get_if<membership_cold_failure>(&patch_result))
            return *failure;
        const auto& patch = filled(result.validated_[cell.read]);
        auto& mask = result.patches_[cell.read].mask;
        const auto physical_faces =
            mask.contains(cell.slot) ? 0U : static_cast<std::size_t>(count_cell_faces(patch, cell.slot));
        auto opening_faces = std::size_t{0};
        bool new_opening = false;
        if (demand.opening) {
            const auto found = view.record(*demand.opening);
            const auto* opening =
                found.record == nullptr ? nullptr : std::get_if<horizontal_opening>(&found.record->value);
            if (opening == nullptr || opening->patch != key ||
                std::ranges::find(opening->slot_cells, cell.slot) == opening->slot_cells.end())
                return opening_owner_failure(*demand.opening, key, cell.slot, opening);
            new_opening = std::ranges::none_of(opening_requests, [&](const auto& row) {
                return same_ref(row.ref, *demand.opening) && row.cell.slot == cell.slot;
            });
            if (new_opening) {
                const auto measured = opening_count(patch.patch(), cell.slot);
                if (const auto* failure = std::get_if<membership_cold_failure>(&measured))
                    return *failure;
                opening_faces = std::get<std::size_t>(measured);
            }
        }
        count += physical_faces + opening_faces;
        per_patch[cell.read] += physical_faces;
        if (count > limits.faces)
            return count_failure(view, cell, "MaxContextFaces", count, limits.faces);
        if (per_patch[cell.read] > max_faces_per_patch)
            return count_failure(view, cell, "MaxFacesPerPatch", per_patch[cell.read], max_faces_per_patch);
        static_cast<void>(mask.add(cell.slot));
        if (new_opening)
            opening_requests.push_back({*demand.opening, cell});
    }
    for (std::size_t i = 0; i < result.patches_.size(); ++i) {
        auto& patch = result.patches_[i];
        if (!std::ranges::any_of(patch.mask.rows, [](auto row) { return row != 0; }))
            continue;
        auto shape = compile_ground(filled(result.validated_[i]), {patch.mask});
        if (const auto* error = std::get_if<refusal>(&shape))
            return with_reason(*error);
        patch.shape.emplace(std::get<ground_shape>(std::move(shape)));
        const auto pose = pose_for(view.surface(view.reads[i].key.surface_id)->pose);
        auto world = transform_patch(fp, patch.shape->data(), pose_ptr(pose));
        if (const auto* issue = std::get_if<refusal>(&world))
            return with_reason(*issue);
        if (auto* transformed = std::get_if<std::optional<posed_patch>>(&world)) {
            if (*transformed)
                patch.world.emplace(std::move(**transformed));
        } else {
            return precision;
        }
    }
    std::ranges::sort(opening_requests, [](const auto& a, const auto& b) {
        const auto order = compare_record_ref(a.ref, b.ref);
        return order == 0 ? a.cell.slot < b.cell.slot : order < 0;
    });
    result.openings_.reserve(opening_requests.size());
    for (const auto& request : opening_requests) {
        const auto pose = pose_for(view.surface(view.reads[request.cell.read].key.surface_id)->pose);
        auto plane = build_plane(fp, filled(result.validated_[request.cell.read]), request.cell.slot, pose_ptr(pose));
        if (const auto* failure = std::get_if<membership_cold_failure>(&plane))
            return *failure;
        result.openings_.push_back(
            {request.ref, request.cell, std::get<membership_prepared_triangles>(std::move(plane))});
    }
    return result;
} catch (const std::bad_alloc&) {
    return membership_allocation_failure();
}

const validated_ground* membership_bound_context::validated(std::size_t read) const noexcept {
    if (read >= validated_.size())
        return nullptr;
    const auto& slot = validated_[read];
    return slot ? &*slot : nullptr;
}

const ground_shape_view* membership_bound_context::local(membership_cell_demand cell) const noexcept {
    const auto& patch = patches_[cell.read];
    return patch.shape && patch.mask.contains(cell.slot) ? &patch.shape->data() : nullptr;
}

const ground_shape_view* membership_bound_context::physical_patch(std::size_t read) const noexcept {
    const auto& patch = patches_[read];
    if (patch.world)
        return &patch.world->data();
    return patch.shape ? &patch.shape->data() : nullptr;
}

const ground_shape_view* membership_bound_context::physical(membership_cell_demand cell) const noexcept {
    return patches_[cell.read].mask.contains(cell.slot) ? physical_patch(cell.read) : nullptr;
}

const membership_prepared_triangles* membership_bound_context::opening(record_ref ref,
                                                                       membership_cell_demand cell) const noexcept {
    const auto found =
        std::ranges::lower_bound(openings_, captured_demand{ref, cell}, [](const auto& a, const auto& b) {
            const auto order = compare_record_ref(a.ref, b.ref);
            return order == 0 ? a.cell.slot < b.cell.slot : order < 0;
        });
    return found != openings_.end() && same_ref(found->ref, ref) && found->cell == cell ? &found->triangles : nullptr;
}

std::optional<membership_cold_failure> count_membership_point_faces(const membership_bound_context& context,
                                                                    std::span<const membership_bound_request> demands,
                                                                    std::size_t max_faces,
                                                                    membership_face_tally& tally) {
    const auto& view = context.view();
    tally.cells.clear();
    tally.openings.clear();
    if (std::ranges::any_of(demands, [&](const auto& demand) { return !demand.cell.valid_for(view); }))
        return membership_cold_failure{invalid, {}};
    std::size_t total = 0;
    for (const auto& demand : demands) {
        const auto cell = demand.cell;
        const bool fresh_cell = std::ranges::find(tally.cells, cell) == tally.cells.end();
        const bool fresh_opening = demand.opening && std::ranges::none_of(tally.openings, [&](const auto& seen) {
                                       return same_ref(*seen.opening, *demand.opening) && seen.cell.slot == cell.slot;
                                   });
        if (!fresh_cell && !fresh_opening)
            continue;
        const auto* held = context.validated(cell.read);
        const auto* data = held == nullptr ? nullptr : &held->patch();
        const ground_surface* surface = nullptr;
        if (held == nullptr) {
            const auto key = view.reads[cell.read].key;
            const auto* found = view.surface(key.surface_id);
            if (found == nullptr)
                return with_reason(refusal(reference_missing).surface_id(key.surface_id));
            surface = &found->ground;
            const auto acquired = view.patch(key);
            if (acquired.status != surface_patch_status::present || acquired.payload == nullptr) {
                space_refusal reason{patch_unavailable};
                reason.detail.patch(key).slot_cell(cell.slot);
                reason.patch_status = acquired.status;
                return membership_cold_failure{missing_geometry, reason};
            }
            data = &acquired.payload->data();
        }
        if (fresh_cell) {
            const auto measured = held == nullptr
                                      ? count_acquired_cell_faces(*surface, *data, cell.slot)
                                      : std::variant<std::int64_t, refusal>{count_cell_faces(*held, cell.slot)};
            if (const auto* failure = std::get_if<refusal>(&measured))
                return with_reason(*failure);
            total += static_cast<std::size_t>(std::get<std::int64_t>(measured));
            tally.cells.push_back(cell);
        }
        if (fresh_opening) {
            const auto measured = opening_count(*data, cell.slot);
            if (const auto* failure = std::get_if<membership_cold_failure>(&measured))
                return *failure;
            total += std::get<std::size_t>(measured);
            tally.openings.push_back(demand);
        }
        if (total > max_faces)
            return count_failure(view, cell, "MaxInspectedFaces", total, max_faces);
    }
    return std::nullopt;
}

} // namespace khaoz::worlddata::map
