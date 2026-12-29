#include "prism_coverage_bound.hpp"

#include "filled.hpp"
#include "membership_demands.hpp"
#include "membership_patch_geometry.hpp"
#include "paint_work.hpp"
#include "prism_coverage.hpp"
#include "space_geometry.hpp"

#include <algorithm>
#include <bit>
#include <limits>

namespace khaoz::worlddata::map::prism_coverage {
namespace {

using enum refusal_reason;

space_refusal from(const refusal& detail) {
    space_refusal result{detail.reason};
    result.detail = detail;
    if (result.detail.reason == out_of_memory)
        throw std::bad_alloc{};
    return result;
}

refusal count_pass(std::string_view name, std::size_t asked, std::int64_t limit) {
    constexpr auto maximum = std::numeric_limits<std::int64_t>::max();
    return refusal(work_capacity_exceeded)
        .budget(name)
        .actual_count(static_cast<std::int64_t>(std::min(asked, static_cast<std::size_t>(maximum))))
        .limit(limit);
}

[[nodiscard]] bool too_many(std::size_t count, std::int32_t limit) {
    return limit < 0 || count > static_cast<std::size_t>(limit);
}

std::size_t cell_count(lattice_rect range) {
    const auto width = static_cast<std::uint64_t>(range.max_x) - static_cast<std::uint64_t>(range.min_x);
    const auto depth = static_cast<std::uint64_t>(range.max_z) - static_cast<std::uint64_t>(range.min_z);
    constexpr auto maximum = std::numeric_limits<std::size_t>::max();
    return depth != 0 && width > maximum / depth ? maximum : static_cast<std::size_t>(width * depth);
}

lattice_rect cells_under(const fp::FpScope& fp, const effective_surface& surface, membership_rect extent) {
    const auto pose = pose_for(surface.pose);
    return paint::take(surface_cell_range(fp, surface.ground.frame, pose_ptr(pose), extent.minimum, extent.maximum));
}

const topology_record* opening_record(const map_effective_view& view, const bound_ref& bound) noexcept {
    return bound.opening ? view.record(*bound.opening).record : nullptr;
}

const effective_surface* bound_surface(const map_effective_view& view, const bound_ref& bound) noexcept {
    if (bound.surface_id)
        return view.surface(*bound.surface_id);
    const auto* row = opening_record(view, bound);
    if (row == nullptr)
        return nullptr;
    const auto* opening = std::get_if<horizontal_opening>(&row->value);
    return opening == nullptr ? nullptr : view.surface(opening->patch.surface_id);
}

space_refusal unavailable(const footprint_bound& source, patch_key_view key, std::int32_t slot,
                          surface_patch_status status) {
    auto result = footprint_missing(source.record, source.footprint, source.bound);
    result.detail.surface_id(key.surface_id).patch(key).slot_cell(slot);
    result.patch_status = status;
    return result;
}

space_refusal bound_finding(const footprint_bound& source, refusal_reason reason) {
    space_refusal result{reason};
    result.detail.record_id(source.record.id).patch(source.footprint.lattice);
    if (source.bound.surface_id)
        result.detail.surface_id(*source.bound.surface_id);
    result.space_id = source.footprint.space.id;
    return result;
}

bound_plan source_capacity(const footprint_bound& source, std::size_t count, std::int32_t limit,
                           const patch_key_view* key = nullptr, std::int32_t slot = 0) {
    auto result = from(count_pass("MaxSourceFacesPerBound", count, limit));
    result.detail.record_id(source.record.id).patch(source.footprint.lattice);
    if (source.bound.surface_id)
        result.detail.surface_id(*source.bound.surface_id);
    result.space_id = source.footprint.space.id;
    if (key != nullptr)
        result.detail.patch(*key).slot_cell(slot);
    return {{}, std::move(result)};
}

std::size_t opening_count(const surface_patch_view& patch, std::int32_t slot) {
    const auto result = count_opening_surface_faces(patch, slot);
    if (const auto* error = std::get_if<membership_cold_failure>(&result))
        throw *error;
    return std::get<std::size_t>(result);
}

} // namespace

membership_rect extent_of(std::span<const exact_xz> points) {
    membership_rect extent{points.front(), points.front()};
    for (const auto& point : points.subspan(1)) {
        extent.minimum = {std::min(extent.minimum.x, point.x), std::min(extent.minimum.z, point.z)};
        extent.maximum = {std::max(extent.maximum.x, point.x), std::max(extent.maximum.z, point.z)};
    }
    return extent;
}

bool overlaps_open(membership_rect first, membership_rect second) {
    return first.minimum.x < second.maximum.x && second.minimum.x < first.maximum.x &&
           first.minimum.z < second.maximum.z && second.minimum.z < first.maximum.z;
}

cell_polygon corners(const fp::FpScope& fp, const map_effective_view& view, footprint_cell cell) {
    const auto& footprint = std::get<space_footprint>(cell.record.value);
    const auto* lattice = view.surface(footprint.lattice.surface_id);
    if (lattice == nullptr)
        reject(refusal(reference_missing).record_id(cell.record.id).patch(footprint.lattice));
    const auto pose = pose_for(lattice->pose);
    return paint::take(surface_cell_polygon(fp, lattice->ground.frame, pose_ptr(pose), footprint.lattice, cell.slot));
}

space_refusal footprint_missing(const topology_record& record, const space_footprint& footprint,
                                const bound_ref& bound) {
    auto result = from(refusal(patch_unavailable)
                           .record_id(record.id)
                           .patch(footprint.lattice)
                           .field_path(&bound == &footprint.lower ? "Lower" : "Upper"));
    result.space_id = footprint.space.id;
    return result;
}

footprint_context::footprint_context(const fp::FpScope& fp, const map_effective_view& view,
                                     const space_refinement_limits& limits, workspace& bytes,
                                     membership_face_allowance& faces)
    : fp_(fp), view_(view), limits_(limits), face_allowance_(faces), retained_(bytes) {}

void footprint_context::validate_cell(const topology_record& record, std::int32_t slot,
                                      workspace::charge& temporary) const {
    temporary.kernel(8);
    const auto extent = extent_of(corners(fp_, view_, {record, slot}));
    const auto& footprint = std::get<space_footprint>(record.value);
    for (const auto* bound : {&footprint.lower, &footprint.upper}) {
        const auto* surface = bound_surface(view_, *bound);
        if (surface != nullptr)
            temporary.reserve(cell_count(cells_under(fp_, *surface, extent)), 256);
    }
}

footprint_context::counted_patch* footprint_context::validated(const space_patch_read& patch,
                                                               const effective_surface& surface) {
    const auto index = static_cast<std::size_t>(&patch - view_.reads.data());
    if (const auto found = counted_.find(index); found != counted_.end())
        return &found->second;
    if (too_many(counted_.size() + 1, limits_.context_patches)) {
        if (!refusal_)
            refusal_ = count_pass("MaxContextPatches", counted_.size() + 1, limits_.context_patches)
                           .patch(patch.key)
                           .surface_id(surface.ground.id);
        return nullptr;
    }
    retained_.reserve(128);
    auto input = validate_ground(surface.ground, *patch.payload);
    if (const auto* error = std::get_if<refusal>(&input))
        reject(*error);
    return &counted_.emplace(index, counted_patch{std::get<validated_ground>(input), 0, {}, {}, {}}).first->second;
}

bound_plan footprint_context::plan(const footprint_bound& source) {
    if (source.bound.kind == bound_kind::horizontal_opening)
        return opening(source);
    const auto* surface = bound_surface(view_, source.bound);
    if (surface == nullptr)
        return {{}, from(refusal(reference_missing).record_id(source.record.id))};
    const auto range = cells_under(fp_, *surface, source.extent);
    const auto cells = cell_count(range);
    if (too_many(cells, limits_.source_faces_per_bound))
        return source_capacity(source, cells, limits_.source_faces_per_bound);
    bound_plan result;
    std::size_t count = 0;
    for (auto z = range.min_z; z < range.max_z; ++z)
        for (auto x = range.min_x; x < range.max_x; ++x) {
            const patch_key_view key{surface->ground.id, floor_slot(x), floor_slot(z)};
            const auto slot = slot_cell(x, z);
            if (source.lower) {
                const auto classified = classify_lower_cell(view_, source.record.id, source.footprint, {x, z});
                if (classified.failure)
                    return {{}, classified.failure};
                if (classified.kind != lower_cell_kind::physical)
                    continue;
            }
            const auto visible = view_.patch(key);
            if (visible.status == surface_patch_status::known_empty)
                continue;
            const auto* patch = view_.read(key);
            if (patch == nullptr || visible.status != surface_patch_status::present || !visible.payload)
                return {{}, unavailable(source, key, slot, visible.status)};
            const auto* input = validated(*patch, *surface);
            if (input == nullptr)
                return {{}, from(filled(refusal_))};
            const auto faces = count_cell_faces(input->validated, slot);
            count += faces;
            if (too_many(count, limits_.source_faces_per_bound))
                return source_capacity(source, count, limits_.source_faces_per_bound, &key, slot);
            if (faces != 0)
                result.requests.push_back({{static_cast<std::size_t>(patch - view_.reads.data()), slot}, {}});
        }
    return result;
}

bound_plan footprint_context::opening(const footprint_bound& source) {
    if (!source.bound.opening) {
        auto error = bound_finding(source, schema_value_required);
        error.detail.field_path(source.lower ? "Lower.Opening" : "Upper.Opening");
        return {{}, std::move(error)};
    }
    const auto& reference = filled(source.bound.opening);
    const auto read_record = view_.record(reference);
    const auto* row = read_record.record;
    const auto* input = row == nullptr ? nullptr : std::get_if<horizontal_opening>(&row->value);
    if (input == nullptr) {
        auto error = bound_finding(source, row == nullptr ? patch_unavailable : reference_kind_mismatch);
        error.detail.patch(reference.anchor);
        error.related_record_id = reference.id;
        error.expected_record_type = "MapHorizontalOpening";
        error.patch_status = read_record.status;
        if (row != nullptr)
            error.detail.record_type(record_type_name(row->value));
        return {{}, std::move(error)};
    }
    const auto named = [&](space_refusal error) {
        error.detail.surface_id(input->patch.surface_id).patch(input->patch);
        error.related_record_id = reference.id;
        return bound_plan{{}, std::move(error)};
    };
    const auto* surface = view_.surface(input->patch.surface_id);
    if (surface == nullptr)
        return named(bound_finding(source, reference_missing));
    const auto cells = cell_count(cells_under(fp_, *surface, source.extent));
    if (too_many(cells, limits_.source_faces_per_bound))
        return named(filled(source_capacity(source, cells, limits_.source_faces_per_bound).refusal));
    const auto* patch = view_.read(input->patch);
    if (patch == nullptr || patch->status != surface_patch_status::present || patch->payload == nullptr) {
        auto error = bound_finding(source, patch_unavailable);
        error.patch_status = view_.patch(input->patch).status;
        return named(std::move(error));
    }
    const auto* compiled = validated(*patch, *surface);
    if (compiled == nullptr)
        return {{}, from(filled(refusal_))};
    const auto pose = pose_for(surface->pose);
    const auto read = static_cast<std::size_t>(patch - view_.reads.data());
    auto slots = std::vector(input->slot_cells.begin(), input->slot_cells.end());
    std::ranges::sort(slots);
    std::size_t count = 0;
    bound_plan result;
    for (const auto slot : slots) {
        const auto polygon =
            paint::take(surface_cell_polygon(fp_, surface->ground.frame, pose_ptr(pose), input->patch, slot));
        if (!overlaps_open(extent_of(polygon), source.extent))
            continue;
        count += opening_count(compiled->validated.patch(), slot);
        if (too_many(count, limits_.source_faces_per_bound))
            return named(
                filled(source_capacity(source, count, limits_.source_faces_per_bound, &input->patch, slot).refusal));
        result.requests.push_back({{read, slot}, source.bound.opening});
    }
    return result;
}

void footprint_context::admit(std::span<const membership_bound_request> requests) {
    if (refusal_)
        return;
    for (const auto& demand : requests) {
        const auto cell = demand.cell;
        auto& patch = counted_.at(cell.read);
        if (std::ranges::none_of(patch.physical.rows, [](std::uint64_t mask) { return mask != 0; }))
            retained_.reserve(1024);
        const auto physical = patch.physical.contains(cell.slot) ? 0 : count_cell_faces(patch.validated, cell.slot);
        static_cast<void>(patch.physical.add(cell.slot));
        patch.faces += physical;
        auto total = static_cast<std::size_t>(physical);
        if (demand.opening) {
            auto& plane = openings_.try_emplace(*demand.opening, counted_opening{cell.read, {}, {}}).first->second;
            if (!plane.cells.contains(cell.slot)) {
                total += opening_count(patch.validated.patch(), cell.slot);
                static_cast<void>(plane.cells.add(cell.slot));
            }
        }
        faces_ += total;
        if (too_many(faces_, limits_.context_faces))
            refusal_ = count_pass("MaxContextFaces", faces_, limits_.context_faces).patch(view_.reads[cell.read].key);
        else if (patch.faces > max_faces_per_patch)
            refusal_ =
                count_pass("MaxFacesPerPatch", patch.faces, max_faces_per_patch).patch(view_.reads[cell.read].key);
        if (refusal_) {
            refusal_->surface_id(view_.reads[cell.read].key.surface_id);
            return;
        }
    }
}

void footprint_context::compile() {
    if (refusal_)
        reject(*refusal_);
    for (auto& [read, patch] : counted_) {
        if (std::ranges::none_of(patch.physical.rows, [](std::uint64_t mask) { return mask != 0; }))
            continue;
        retained_.reserve(patch.faces, 384);
        if (const auto failure = face_allowance_.reserve(patch.faces))
            throw prism_compilation_error(*failure);
        auto product = compile_ground(patch.validated, {patch.physical});
        if (const auto* error = std::get_if<refusal>(&product))
            reject(*error);
        patch.local.emplace(std::get<ground_shape>(std::move(product)));
        const auto pose = pose_for(view_.surface(view_.reads[read].key.surface_id)->pose);
        auto placed = paint::take(transform_patch(fp_, patch.local->data(), pose_ptr(pose)));
        if (placed)
            patch.placed.emplace(std::move(*placed));
    }
    for (auto& entry : openings_) {
        auto& plane = entry.second;
        std::uint64_t cells = 0;
        for (const auto row : plane.cells.rows)
            cells += static_cast<std::uint64_t>(std::popcount(row));
        if (const auto failure = face_allowance_.reserve(4 * cells))
            throw prism_compilation_error(*failure);
        const auto& patch = counted_.at(plane.read);
        const auto pose = pose_for(view_.surface(view_.reads[plane.read].key.surface_id)->pose);
        for (std::size_t row = 0; row < plane.cells.rows.size(); ++row)
            for (auto bits = plane.cells.rows[row]; bits != 0; bits &= bits - 1) {
                const auto slot =
                    static_cast<std::int32_t>(64 * row + static_cast<std::size_t>(std::countr_zero(bits)));
                auto built = opening_surface_geometry(fp_, patch.validated, slot, pose_ptr(pose));
                if (const auto* failure = std::get_if<membership_cold_failure>(&built))
                    throw *failure;
                plane.geometry.emplace(slot, std::get<opening_surface_faces>(std::move(built)));
            }
    }
}

std::vector<surface_triangle> footprint_context::faces(const bound_plan& plan) const {
    std::vector<surface_triangle> result;
    for (const auto& demand : plan.requests) {
        const auto cell = demand.cell;
        if (demand.opening) {
            const auto& source = openings_.at(*demand.opening).geometry.at(cell.slot);
            const auto faces = std::span(source.triangles).first(source.count);
            result.insert(result.end(), faces.begin(), faces.end());
            continue;
        }
        const auto& patch = counted_.at(cell.read);
        const auto& shape = patch.placed ? patch.placed->data() : filled(patch.local).data();
        const auto local = patch_coordinates(patch.validated.patch(), cell.slot);
        const auto index = static_cast<std::size_t>(local.z) * static_cast<std::size_t>(shape.rectangle.width) +
                           static_cast<std::size_t>(local.x);
        const auto first = shape.first_face[index], last = shape.first_face[index + 1];
        for (const auto& face : shape.faces.subspan(first, last - first))
            result.push_back({shape.exact[face.a], shape.exact[face.b], shape.exact[face.c]});
    }
    return result;
}

} // namespace khaoz::worlddata::map::prism_coverage
