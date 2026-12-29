#include "membership_bound_context.hpp"
#include "common/fp_scope.hpp"
#include "filled.hpp"

#include "membership_patch_geometry.hpp"
#include "space_geometry.hpp"
#include "space_links.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <limits>
#include <map>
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

membership_cold_failure count_failure(const map_effective_view& view, std::size_t read, std::string_view budget,
                                      std::size_t count, std::size_t limit) noexcept {
    space_refusal reason{work_capacity_exceeded};
    const auto key = view.reads[read].key;
    reason.detail.budget(budget)
        .surface_id(key.surface_id)
        .patch(key)
        .actual_count(static_cast<std::int64_t>(count))
        .limit(static_cast<std::int64_t>(limit));
    return {capacity_exceeded, reason};
}

/// Orders the opening cells of two demands. A demand without an opening comes before every other.
int compare_opening(const membership_bound_request& a, const membership_bound_request& b) noexcept {
    if (!a.opening || !b.opening)
        return static_cast<int>(a.opening.has_value()) - static_cast<int>(b.opening.has_value());
    const auto order = compare_record_ref(*a.opening, *b.opening);
    return order == 0 ? a.cell.slot - b.cell.slot : order;
}

using parents = std::array<membership_parent_vertices, max_cell_triangles>;

} // namespace

std::variant<std::size_t, membership_cold_failure> count_opening_surface_faces(const surface_patch_view& patch,
                                                                               std::int32_t slot) noexcept {
    const auto location = find_opening_cell(patch, slot);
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

namespace {

std::variant<std::size_t, membership_cold_failure>
make_opening_parents(const fp::FpScope& fp, const validated_ground& input, std::int32_t slot, parents& into) {
    const auto location = find_opening_cell(input.patch(), slot);
    if (const auto* failure = std::get_if<membership_cold_failure>(&location))
        return *failure;
    const auto local = *std::get_if<patch_cell>(&location);
    const auto anchored = submission_anchor_of(input);
    const auto* anchor = prepared_geometry_value(anchored);
    if (anchor == nullptr)
        return precision;
    const membership_patch_geometry geometry(fp, input, *anchor);
    std::size_t count = 0;
    if (!geometry.parents(local, into, count))
        return precision;
    return count;
}

} // namespace

std::variant<opening_surface_faces, membership_cold_failure> opening_surface_geometry(const fp::FpScope& fp,
                                                                                      const validated_ground& input,
                                                                                      std::int32_t slot,
                                                                                      const resource_pose* pose) {
    parents source;
    const auto parent_count = make_opening_parents(fp, input, slot, source);
    if (const auto* failure = std::get_if<membership_cold_failure>(&parent_count))
        return *failure;
    opening_surface_faces geometry;
    geometry.count = std::get<std::size_t>(parent_count);
    const bool flip = input.surface().frame.lattice.rows == row_direction::positive_z;
    for (std::size_t i = 0; i < geometry.count; ++i) {
        const auto& v = source[i].corners;
        const auto& b = v[flip ? 2 : 1];
        const auto& c = v[flip ? 1 : 2];
        if (!membership_normal(fp, v[0], b, c, true))
            return precision;
        auto& triangle = geometry.triangles[i];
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
    return geometry;
}

namespace {

std::variant<membership_prepared_triangles, membership_cold_failure>
build_plane(const fp::FpScope& fp, const opening_surface_faces& geometry) {
    membership_prepared_triangles result;
    auto bytes = std::numeric_limits<std::size_t>::max();
    const auto status = prepare_triangles(fp, std::span{geometry.triangles}.first(geometry.count), bytes, result);
    return status == membership_prepare_status::complete
               ? std::variant<membership_prepared_triangles, membership_cold_failure>(std::move(result))
               : std::variant<membership_prepared_triangles, membership_cold_failure>(precision);
}

struct captured_demand {
    record_ref ref;
    membership_cell_demand cell;
};

struct opening_selection {
    std::size_t read;
    cell_mask allowed;
    cell_mask selected;
    std::size_t faces = 0;
};

class opening_sources {
  public:
    const horizontal_opening* find(const map_effective_view& view, record_ref reference) {
        if (view.record_index) {
            const auto found = view.record(reference);
            return found.record == nullptr ? nullptr : std::get_if<horizontal_opening>(&found.record->value);
        }
        const auto* acquired = view.read(reference.anchor);
        if (acquired == nullptr || acquired->payload == nullptr)
            return nullptr;
        const auto index = static_cast<std::size_t>(acquired - view.reads.data());
        const auto [patch, inserted] = records_.try_emplace(index);
        if (inserted)
            for (const auto& row : acquired->payload->data().records)
                patch->second.try_emplace(row.id, std::get_if<horizontal_opening>(&row.value));
        const auto found = patch->second.find(reference.id);
        return found == patch->second.end() ? nullptr : found->second;
    }

  private:
    std::map<std::size_t, std::map<std::string_view, const horizontal_opening*>> records_;
};

membership_cold_failure opening_owner_failure(record_ref ref, patch_key_view key, std::int32_t slot,
                                              const horizontal_opening* opening) noexcept {
    const auto reason = opening == nullptr      ? reference_missing
                        : opening->patch != key ? authored_ownership_mismatch
                                                : space_opening_ownership_invalid;
    auto error = refusal(reason).record_id(ref.id).patch(key).slot_cell(slot).operation("PrepareBounds");
    if (reason == authored_ownership_mismatch)
        error.actual_anchor(opening->patch);
    return with_reason(error);
}

} // namespace

std::variant<patch_cell, membership_cold_failure> find_opening_cell(const surface_patch_view& patch,
                                                                    std::int32_t slot) noexcept {
    const auto local = patch_coordinates(patch, slot);
    const bool outside = slot < 0 || slot >= 4096;
    if (!outside && patch_has_cell(patch, local) && !patch_present(patch, local))
        return local;
    auto error = refusal(outside                         ? value_outside_range
                         : !patch_has_cell(patch, local) ? surface_address_out_of_patch
                                                         : space_opening_cells_invalid)
                     .patch(patch.key)
                     .slot_cell(slot)
                     .cell_x(local.x)
                     .cell_z(local.z)
                     .actual_integer(slot);
    if (outside)
        error.minimum_integer(0).maximum_integer(4095);
    return with_reason(error);
}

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
    if (validated.visit(index) != nullptr)
        return index;
    if (validated.count() >= limit)
        return count_failure(view, index, "MaxContextPatches", validated.count() + 1, limit);
    auto result = validate_ground(surface->ground, *live.payload);
    if (const auto* error = std::get_if<refusal>(&result))
        return with_reason(*error);
    validated.keep(index, std::get<validated_ground>(result));
    return index;
}

membership_cold_failure unprepared_membership(const map_effective_view& view, membership_cell_demand cell,
                                              std::string_view operation, std::optional<record_ref> opening) noexcept {
    auto detail =
        refusal(context_demand_unprepared).patch(view.reads[cell.read].key).slot_cell(cell.slot).operation(operation);
    if (opening)
        detail.record_id(opening->id);
    // The caller's mistake, never missing ground.
    return {membership_status::context_unprepared, with_reason(detail).reason()};
}

membership_cold_failure unprepared_patch(const map_effective_view& view, std::size_t read,
                                         std::string_view operation) noexcept {
    const auto detail = refusal(context_demand_unprepared).patch(view.reads[read].key).operation(operation);
    return {membership_status::context_unprepared, with_reason(detail).reason()};
}

std::variant<membership_bound_context, membership_cold_failure>
membership_bound_context::prepare(const map_effective_view& view, std::span<const membership_bound_request> requests,
                                  membership_context_limits limits, membership_patch_validation validated,
                                  membership_opening_mode opening_mode) try {
    const fp::FpScope fp;
    membership_bound_context result;
    result.view_ = &view;
    result.surfaces_by_id_ = order_surfaces(view);
    auto indexed = view;
    indexed.surfaces_by_id = result.surfaces_by_id_;
    result.validated_ = std::move(validated);
    result.validated_.grow(view.reads.size());
    result.patches_.resize(view.reads.size());
    std::vector<std::size_t> per_patch(view.reads.size());
    std::vector<std::size_t> encounter;
    std::vector<bool> encountered;
    if (limits.preparation || limits.progress.patch != nullptr)
        encountered.resize(view.reads.size());
    std::map<record_ref, opening_selection, record_reference_less> opening_requests;
    opening_sources sources;
    std::size_t opening_sets = 0;
    std::size_t count = 0;
    for (const auto& demand : requests) {
        const auto cell = demand.cell;
        if (!cell.valid_for(view))
            return membership_cold_failure{invalid, {}};
        const auto key = view.reads[cell.read].key;
        const auto patch_result =
            validate_membership_patch(indexed, key, result.validated_, limits.patches, "PrepareBounds");
        if (const auto* failure = std::get_if<membership_cold_failure>(&patch_result))
            return *failure;
        const auto& patch = *result.validated_.find(cell.read);
        auto& mask = result.patches_[cell.read].mask;
        const auto physical_faces =
            mask.contains(cell.slot) ? 0U : static_cast<std::size_t>(count_cell_faces(patch, cell.slot));
        auto opening_faces = std::size_t{0};
        if (demand.opening) {
            const auto reference = *demand.opening;
            auto selected = opening_requests.find(reference);
            if (selected == opening_requests.end()) {
                const auto* opening = sources.find(view, reference);
                if (opening == nullptr || opening->patch != key)
                    return opening_owner_failure(reference, key, cell.slot, opening);
                cell_mask allowed;
                for (const auto slot : opening->slot_cells)
                    static_cast<void>(allowed.add(slot));
                selected = opening_requests.emplace(reference, opening_selection{cell.read, allowed, {}}).first;
            }
            auto& slots = selected->second;
            if (slots.read != cell.read || !slots.allowed.contains(cell.slot)) {
                const auto* opening = sources.find(view, reference);
                return opening_owner_failure(reference, key, cell.slot, opening);
            }
            if (!slots.selected.contains(cell.slot)) {
                const auto measured = count_opening_surface_faces(patch.patch(), cell.slot);
                if (const auto* failure = std::get_if<membership_cold_failure>(&measured))
                    return *failure;
                opening_faces = std::get<std::size_t>(measured);
                slots.faces += opening_faces;
                static_cast<void>(slots.selected.add(cell.slot));
                ++opening_sets;
            }
        }
        count += physical_faces + opening_faces;
        per_patch[cell.read] += physical_faces;
        if (count > limits.faces)
            return count_failure(view, cell.read, "MaxContextFaces", count, limits.faces);
        if (per_patch[cell.read] > max_faces_per_patch)
            return count_failure(view, cell.read, "MaxFacesPerPatch", per_patch[cell.read], max_faces_per_patch);
        static_cast<void>(mask.add(cell.slot));
        if (!encountered.empty() && !encountered[cell.read]) {
            encountered[cell.read] = true;
            encounter.push_back(cell.read);
        }
    }
    if (limits.admit_only)
        return result;
    const auto compile = [&](std::size_t i) -> std::optional<membership_cold_failure> {
        auto& patch = result.patches_[i];
        if (!std::ranges::any_of(patch.mask.rows, [](auto row) { return row != 0; }))
            return std::nullopt;
        if (limits.compiled_faces != nullptr)
            *limits.compiled_faces += per_patch[i];
        if (const auto& progress = limits.progress; progress.patch != nullptr)
            progress.patch(progress.state, *result.validated_.find(i), patch.mask);
        if (const auto& preparation = limits.preparation; preparation)
            preparation.compile(preparation.workspace, {per_patch[i], 512U * per_patch[i]});
        auto shape = compile_ground(*result.validated_.find(i), {patch.mask});
        if (const auto* error = std::get_if<refusal>(&shape))
            return with_reason(*error);
        patch.shape.emplace(std::get<ground_shape>(std::move(shape)));
        const auto pose = pose_for(indexed.surface(view.reads[i].key.surface_id)->pose);
        auto world = transform_patch(fp, patch.shape->data(), pose_ptr(pose));
        if (const auto* issue = std::get_if<refusal>(&world))
            return with_reason(*issue);
        if (auto* transformed = std::get_if<std::optional<posed_patch>>(&world)) {
            if (*transformed)
                patch.world.emplace(std::move(**transformed));
        } else {
            return precision;
        }
        return std::nullopt;
    };
    if (!encountered.empty()) {
        for (const auto i : encounter)
            if (auto failure = compile(i))
                return *failure;
    } else {
        for (std::size_t i = 0; i < result.patches_.size(); ++i)
            if (auto failure = compile(i))
                return *failure;
    }
    result.face_count_ = count;
    if (opening_mode == membership_opening_mode::exact_triangles)
        result.exact_openings_.reserve(opening_sets);
    else
        result.openings_.reserve(opening_sets);
    for (const auto& [reference, request] : opening_requests) {
        if (limits.compiled_faces != nullptr)
            *limits.compiled_faces += request.faces;
        if (const auto& progress = limits.progress; progress.opening != nullptr)
            progress.opening(progress.state, request.faces);
        if (const auto& preparation = limits.preparation; preparation) {
            std::size_t cells = 0;
            for (const auto mask : request.selected.rows)
                cells += static_cast<std::size_t>(std::popcount(mask));
            preparation.compile(preparation.workspace, {4U * cells, 144U * request.faces});
        }
        const auto pose = pose_for(indexed.surface(view.reads[request.read].key.surface_id)->pose);
        for (std::size_t row = 0; row < request.selected.rows.size(); ++row) {
            auto bits = request.selected.rows[row];
            while (bits != 0) {
                const auto column = static_cast<std::size_t>(std::countr_zero(bits));
                const auto slot = static_cast<std::int32_t>(row * 64 + column);
                bits &= bits - 1;
                const auto source =
                    opening_surface_geometry(fp, *result.validated_.find(request.read), slot, pose_ptr(pose));
                if (const auto* failure = std::get_if<membership_cold_failure>(&source))
                    return *failure;
                const auto& geometry = std::get<opening_surface_faces>(source);
                if (opening_mode == membership_opening_mode::exact_triangles) {
                    result.exact_openings_.push_back(
                        {reference, {request.read, slot}, geometry.triangles, geometry.count});
                } else {
                    auto plane = build_plane(fp, geometry);
                    if (const auto* failure = std::get_if<membership_cold_failure>(&plane))
                        return *failure;
                    result.openings_.push_back(
                        {reference, {request.read, slot}, std::get<membership_prepared_triangles>(std::move(plane))});
                }
            }
        }
    }
    return result;
} catch (const std::bad_alloc&) {
    return membership_allocation_failure();
}

const validated_ground* membership_bound_context::validated(std::size_t read) const noexcept {
    return validated_.find(read);
}

const effective_surface* membership_bound_context::surface(std::string_view id) const noexcept {
    return find_surface(view_->surfaces, surfaces_by_id_, id);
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

std::span<const surface_triangle> membership_bound_context::opening_faces(record_ref ref,
                                                                          membership_cell_demand cell) const noexcept {
    const auto found =
        std::ranges::lower_bound(exact_openings_, captured_demand{ref, cell}, [](const auto& a, const auto& b) {
            const auto order = compare_record_ref(a.ref, b.ref);
            return order == 0 ? a.cell.slot < b.cell.slot : order < 0;
        });
    if (found == exact_openings_.end() || !same_ref(found->ref, ref) || found->cell != cell)
        return {};
    return std::span(found->triangles).first(found->count);
}

std::optional<membership_cold_failure> count_membership_point_faces(const membership_bound_context& context,
                                                                    std::span<const membership_bound_request> demands,
                                                                    std::size_t max_faces,
                                                                    membership_face_tally& tally) {
    const auto& view = context.view();
    if (std::ranges::any_of(demands, [&](const auto& demand) { return !demand.cell.valid_for(view); }))
        return membership_cold_failure{invalid, {}};
    tally.cells.build(demands.size(),
                      [&](std::size_t a, std::size_t b) { return demands[a].cell <=> demands[b].cell; });
    tally.openings.build(demands.size(),
                         [&](std::size_t a, std::size_t b) { return compare_opening(demands[a], demands[b]); });
    std::size_t total = 0;
    for (std::size_t i = 0; i < demands.size(); ++i) {
        const auto& demand = demands[i];
        const auto cell = demand.cell;
        const bool fresh_cell = tally.cells.fresh(i);
        const bool fresh_opening = demand.opening && tally.openings.fresh(i);
        if (!fresh_cell && !fresh_opening)
            continue;
        const auto* held = context.validated(cell.read);
        const auto* data = held == nullptr ? nullptr : &held->patch();
        const ground_surface* surface = nullptr;
        if (held == nullptr) {
            const auto key = view.reads[cell.read].key;
            const auto* found = context.surface(key.surface_id);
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
        }
        if (fresh_opening) {
            const auto measured = count_opening_surface_faces(*data, cell.slot);
            if (const auto* failure = std::get_if<membership_cold_failure>(&measured))
                return *failure;
            total += std::get<std::size_t>(measured);
        }
        if (total > max_faces)
            return count_failure(view, cell.read, "MaxInspectedFaces", total, max_faces);
    }
    return std::nullopt;
}

} // namespace khaoz::worlddata::map
