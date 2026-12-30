#include "prism_coverage_bound.hpp"

#include "filled.hpp"
#include "membership_byte_sizes.hpp"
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
            static_cast<void>(cells_under(fp_, *surface, extent));
    }
}

const validated_ground* footprint_context::validated(const space_patch_read& patch, const effective_surface& surface) {
    const auto index = static_cast<std::size_t>(&patch - view_.reads.data());
    if (const auto found = validated_.find(index); found != validated_.end())
        return &found->second;
    if (too_many(validated_.size() + 1, limits_.context_patches)) {
        if (!refusal_)
            refusal_ = count_pass("MaxContextPatches", validated_.size() + 1, limits_.context_patches)
                           .patch(patch.key)
                           .surface_id(surface.ground.id);
        return nullptr;
    }
    retained_.reserve(128);
    auto input = validate_ground(surface.ground, *patch.payload);
    if (const auto* error = std::get_if<refusal>(&input))
        reject(*error);
    return &validated_.emplace(index, std::get<validated_ground>(input)).first->second;
}

bound_plan footprint_context::plan(const footprint_bound& source, workspace::charge& temporary) {
    if (source.bound.kind == bound_kind::horizontal_opening)
        return opening(source, temporary);
    const auto* surface = bound_surface(view_, source.bound);
    if (surface == nullptr)
        return {{}, from(refusal(reference_missing).record_id(source.record.id))};
    const auto range = cells_under(fp_, *surface, source.extent);
    const auto cells = cell_count(range);
    if (too_many(cells, limits_.source_faces_per_bound))
        return source_capacity(source, cells, limits_.source_faces_per_bound);
    bound_plan result;
    constexpr std::size_t request_bytes = 72;
    static_assert(sizeof(membership_bound_request) <= request_bytes);
    temporary.reserve(cells, request_bytes);
    result.requests.reserve(cells);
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
            const auto faces = count_cell_faces(*input, slot);
            count += faces;
            if (too_many(count, limits_.source_faces_per_bound))
                return source_capacity(source, count, limits_.source_faces_per_bound, &key, slot);
            if (faces != 0)
                result.requests.push_back({{static_cast<std::size_t>(patch - view_.reads.data()), slot}, {}});
        }
    result.face_count = count;
    return result;
}

bound_plan footprint_context::opening(const footprint_bound& source, workspace::charge& temporary) {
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
    temporary.reserve(input->slot_cells.size(), sizeof(std::int32_t));
    auto slots = std::vector(input->slot_cells.begin(), input->slot_cells.end());
    std::ranges::sort(slots);
    std::size_t count = 0;
    bound_plan result;
    constexpr std::size_t request_bytes = 72;
    temporary.reserve(slots.size(), request_bytes);
    result.requests.reserve(slots.size());
    for (const auto slot : slots) {
        const auto polygon =
            paint::take(surface_cell_polygon(fp_, surface->ground.frame, pose_ptr(pose), input->patch, slot));
        if (!overlaps_open(extent_of(polygon), source.extent))
            continue;
        count += opening_count(compiled->patch(), slot);
        if (too_many(count, limits_.source_faces_per_bound))
            return named(
                filled(source_capacity(source, count, limits_.source_faces_per_bound, &input->patch, slot).refusal));
        result.requests.push_back({{read, slot}, source.bound.opening});
    }
    result.face_count = count;
    return result;
}

void footprint_context::admit(std::span<const membership_bound_request> requests) {
    if (refusal_)
        return;
    for (const auto& demand : requests) {
        const auto cell = demand.cell;
        auto at = counted_.find(cell.read);
        if (at == counted_.end()) {
            constexpr std::size_t counted_bytes = 1280;
            static_assert(!membership_byte_sizes::release_container_layout ||
                          sizeof(decltype(counted_)::value_type) + membership_byte_sizes::tree_links <= counted_bytes);
            retained_.reserve(counted_bytes);
            at = counted_.emplace(cell.read, counted_patch{&validated_.at(cell.read), 0, {}, {}, {}}).first;
        }
        auto& patch = at->second;
        const auto physical = patch.physical.contains(cell.slot) ? 0 : count_cell_faces(*patch.validated, cell.slot);
        static_cast<void>(patch.physical.add(cell.slot));
        patch.faces += physical;
        auto total = static_cast<std::size_t>(physical);
        if (demand.opening) {
            auto opened = openings_.find(*demand.opening);
            if (opened == openings_.end()) {
                constexpr std::size_t opening_bytes = 704;
                static_assert(!membership_byte_sizes::release_container_layout ||
                              sizeof(decltype(openings_)::value_type) + 2 * membership_byte_sizes::tree_links <=
                                  opening_bytes);
                retained_.reserve(opening_bytes);
                opened = openings_.emplace(*demand.opening, counted_opening{cell.read, {}, {}}).first;
            }
            auto& plane = opened->second;
            if (!plane.cells.contains(cell.slot)) {
                total += opening_count(patch.validated->patch(), cell.slot);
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
        if (const auto failure = face_allowance_.reserve(patch.faces))
            throw prism_compilation_error(*failure);
        ground_compile_storage storage{std::numeric_limits<std::size_t>::max()};
        storage.owner = &retained_;
        storage.admit = [](void* charge, std::size_t bytes) noexcept {
            return static_cast<workspace::charge*>(charge)->try_reserve(bytes);
        };
        auto product = compile_ground(*patch.validated, {.cells = patch.physical, .storage = &storage});
        if (const auto* error = std::get_if<refusal>(&product)) {
            if (error->budget().view() == "MaxCompileBytes")
                throw exhausted_workspace{};
            reject(*error);
        }
        retained_.release(storage.requested - storage.retained);
        patch.local.emplace(std::get<ground_shape>(std::move(product)));
        const auto& shape = patch.local->data();
        const auto pose = pose_for(view_.surface(view_.reads[read].key.surface_id)->pose);
        if (pose && !shape.exact.empty()) {
            namespace charge = membership_byte_sizes;
            retained_.reserve(shape.exact.size(), charge::exact_point + charge::float3);
            retained_.reserve(shape.faces.size(), charge::ground_face);
        }
        auto placed = paint::take(transform_patch(fp_, shape, pose_ptr(pose)));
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
        const auto& patch = validated_.at(plane.read);
        const auto pose = pose_for(view_.surface(view_.reads[plane.read].key.surface_id)->pose);
        constexpr std::size_t opening_cell_bytes = 640;
        static_assert(sizeof(decltype(plane.geometry)::value_type) + membership_byte_sizes::tree_links <=
                      opening_cell_bytes);
        for (std::size_t row = 0; row < plane.cells.rows.size(); ++row)
            for (auto bits = plane.cells.rows[row]; bits != 0; bits &= bits - 1) {
                const auto slot =
                    static_cast<std::int32_t>(64 * row + static_cast<std::size_t>(std::countr_zero(bits)));
                retained_.reserve(opening_cell_bytes);
                auto built = opening_surface_geometry(fp_, patch, slot, pose_ptr(pose));
                if (const auto* failure = std::get_if<membership_cold_failure>(&built))
                    throw *failure;
                plane.geometry.emplace(slot, std::get<opening_surface_faces>(std::move(built)));
            }
    }
}

std::vector<surface_triangle> footprint_context::faces(const bound_plan& plan, workspace::charge& temporary) const {
    constexpr auto triangle_bytes = 3 * membership_byte_sizes::exact_point;
    static_assert(sizeof(surface_triangle) <= triangle_bytes);
    temporary.reserve(plan.face_count, triangle_bytes);
    std::vector<surface_triangle> result;
    result.reserve(plan.face_count);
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
        const auto local = patch_coordinates(patch.validated->patch(), cell.slot);
        const auto index = static_cast<std::size_t>(local.z) * static_cast<std::size_t>(shape.rectangle.width) +
                           static_cast<std::size_t>(local.x);
        const auto first = shape.first_face[index], last = shape.first_face[index + 1];
        for (const auto& face : shape.faces.subspan(first, last - first))
            result.push_back({shape.exact[face.a], shape.exact[face.b], shape.exact[face.c]});
    }
    return result;
}

} // namespace khaoz::worlddata::map::prism_coverage
