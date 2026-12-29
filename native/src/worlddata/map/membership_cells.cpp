#include "membership_cells.hpp"

#include "membership_byte_sizes.hpp"

#include "membership_patch_geometry.hpp"
#include "space_geometry.hpp"

#include <algorithm>
#include <bit>
#include <limits>
#include <memory>

namespace khaoz::worlddata::map {

static_assert(sizeof(std::unique_ptr<membership_patch_product>) <= membership_byte_sizes::rank);
static_assert(sizeof(membership_triangle) <= membership_byte_sizes::triangle);
static_assert(!membership_byte_sizes::release_container_layout ||
              sizeof(membership_cell_product) <= membership_byte_sizes::cell_product);
static_assert(!membership_byte_sizes::release_container_layout ||
              sizeof(membership_patch_product) <= membership_byte_sizes::patch_product);
static_assert(sizeof(exact_point) <= membership_byte_sizes::exact_point);
static_assert(sizeof(ground_face) <= membership_byte_sizes::ground_face);
static_assert(sizeof(float3) <= membership_byte_sizes::float3);
static_assert(sizeof(lattice_address) <= membership_byte_sizes::lattice_address);
static_assert(sizeof(paint_coverage) <= membership_byte_sizes::paint_coverage);
namespace {

using enum membership_prepare_status;
const membership_prepare_failure capacity{capacity_exceeded, {}};
const membership_prepare_failure precision{not_representable, {}};

std::span<const ground_face> cell_faces(const ground_shape_view& shape, std::int32_t slot) noexcept {
    const auto& rect = shape.rectangle;
    const auto offset = static_cast<std::size_t>((slot / 64 - rect.min_z) * rect.width + slot % 64 - rect.min_x);
    const auto first = shape.first_face[offset];
    return shape.faces.subspan(first, shape.first_face[offset + 1] - first);
}

std::optional<membership_prepare_failure> raise_spans(const fp::FpScope& scope, const ground_shape_view& shape,
                                                      std::span<const ground_face> faces, membership_cell_product& cell,
                                                      membership_prepare_limits& limits) {
    if (!cell.surface->indoor || faces.empty())
        return std::nullopt;
    const auto& indoor = *cell.surface->indoor;
    const auto pose = pose_for(cell.surface->pose);
    const std::array offsets{indoor.lower_offset_units, indoor.upper_offset_units};
    std::array<std::array<exact_point, 3>, 4 * max_parent_children> triangles;
    for (std::size_t side = 0; side < offsets.size(); ++side) {
        exact_value units, offset;
        exact_value::make(offsets[side], 1, units);
        if (frame_metres(cell.surface->ground.frame, units, offset) != exact_status::ok)
            return precision;
        for (std::size_t face = 0; face < faces.size(); ++face) {
            const auto& f = faces[face];
            auto& t = triangles[face];
            t = {shape.exact[f.a], shape.exact[f.b], shape.exact[f.c]};
            for (auto& point : t)
                if (point.y.add(offset, point.y) != exact_status::ok)
                    return precision;
            if (!place_triangle(scope, pose_ptr(pose), t))
                return precision;
        }
        const auto status = prepare_triangles(scope, std::span{triangles}.first(faces.size()), limits.bytes,
                                              cell.spans[side], limits.byte_refusal);
        if (status != complete)
            return membership_prepare_failure{status, {}};
    }
    return std::nullopt;
}

bool centre_and_polygon(const fp::FpScope& scope, const effective_surface& surface, patch_key_view key,
                        std::int32_t slot, membership_cell_product& cell) {
    const auto polygon = authored_cell(scope, surface, key, slot);
    const auto* quad = prepared_geometry_value(polygon);
    if (quad == nullptr)
        return false;
    exact_xz centre;
    for (const auto point : *quad)
        if (centre.x.add(point.x, centre.x) != exact_status::ok || centre.z.add(point.z, centre.z) != exact_status::ok)
            return false;
    if (centre.x.divide_by_positive(4, centre.x) != exact_status::ok ||
        centre.z.divide_by_positive(4, centre.z) != exact_status::ok)
        return false;
    cell.centre = centre;
    cell.polygon = *quad;
    return true;
}

membership_prepare_status prepare_legacy_chart(const fp::FpScope& scope, const cell_polygon& polygon,
                                               membership_prepare_limits& limits,
                                               membership_prepared_triangles& charts) {
    exact_value one;
    exact_value::make(1, 1, one);
    const auto corner = [&](std::size_t i, exact_value value = {}) {
        return exact_point{polygon[i].x, value, polygon[i].z};
    };
    const std::array<surface_triangle, 4> faces{{
        {corner(0), corner(1, one), corner(2, one)},
        {corner(0), corner(2, one), corner(3)},
        {corner(0), corner(1), corner(2, one)},
        {corner(0), corner(2, one), corner(3, one)},
    }};
    return prepare_triangles(scope, faces, limits.bytes, charts, limits.byte_refusal);
}

} // namespace

membership_prepare_status prepare_triangles(const fp::FpScope& scope,
                                            std::span<const std::array<exact_point, 3>> triangles, std::size_t& bytes,
                                            membership_prepared_triangles& result,
                                            membership_byte_refusal* byte_refusal) {
    if (!reserve_membership_bytes(triangles.size(), membership_byte_sizes::triangle, bytes, byte_refusal))
        return capacity_exceeded;
    result.faces.resize(triangles.size());
    std::size_t overflow = 0;
    for (std::size_t i = 0; i < triangles.size(); ++i) {
        const auto status = membership_triangle::prepare(scope, triangles[i], {}, result.faces[i]);
        if (status == exact_status::capacity)
            ++overflow;
        else if (status != exact_status::ok)
            return not_representable;
    }
    constexpr auto stride = 4 * exact_affine::storage_bytes;
    if (!reserve_membership_bytes(overflow, stride, bytes, byte_refusal))
        return capacity_exceeded;
    if (overflow == 0)
        return complete;
    result.coefficients.resize(overflow * stride);
    std::size_t used = 0;
    for (std::size_t i = 0; i < triangles.size(); ++i) {
        const auto status = membership_triangle::prepare(scope, triangles[i], {}, result.faces[i]);
        if (status == exact_status::ok)
            continue;
        const auto backing = std::span{result.coefficients}.subspan(used * stride, stride);
        if (membership_triangle::prepare(scope, triangles[i], backing, result.faces[i]) != exact_status::ok)
            return not_representable;
        ++used;
    }
    return complete;
}

bool membership_cell_product::contains(const fp::FpScope& scope, exact_xz point) const noexcept {
    return surface_contains(scope, polygon, point, true);
}

std::variant<membership_cells, membership_prepare_failure>
membership_cells::build(const fp::FpScope& scope, const map_effective_view& view, const membership_inventory& inventory,
                        membership_demands& demands, membership_prepare_limits limits,
                        membership_face_allowance* face_allowance, membership_geometry_counts* counts) {
    membership_cells result;
    if (!reserve_membership_bytes(demands.cells, membership_byte_sizes::cell_product, limits.bytes,
                                  limits.byte_refusal) ||
        !reserve_membership_bytes(demands.patches.size(), membership_byte_sizes::rank, limits.bytes,
                                  limits.byte_refusal))
        return capacity;
    if (limits.byte_refusal != nullptr) {
        const auto chart_count = demands.chart_faces / 4;
        static_assert(!membership_byte_sizes::release_container_layout ||
                      sizeof(legacy_chart) <= membership_byte_sizes::legacy_chart);
        if (!reserve_membership_bytes(chart_count, membership_byte_sizes::legacy_chart, limits.bytes,
                                      limits.byte_refusal))
            return capacity;
        result.legacy_charts_.reserve(chart_count);
    }
    result.cells_.reserve(demands.cells);
    result.patches_.resize(demands.patches.size());
    std::size_t remaining_faces = limits.faces;
    for (std::size_t read = 0; read < demands.patches.size(); ++read) {
        const auto& validated = inventory.patches[read];
        if (!demands.patches[read] || !validated)
            continue;
        const auto& demand = *demands.patches[read];
        const auto* surface = view.surface(validated->surface().id);
        const auto pose = pose_for(surface->pose);
        const auto count = static_cast<std::size_t>(count_faces(*validated, demand.cells));
        if (face_allowance != nullptr) {
            if (const auto failure = face_allowance->reserve(count))
                return *failure;
        } else {
            const auto charges = (surface->indoor ? 3 * count : count) + demand.chart_faces;
            if (charges > remaining_faces)
                return capacity;
            remaining_faces -= charges;
        }
        constexpr auto face_bytes = membership_byte_sizes::ground_face + membership_byte_sizes::paint_coverage +
                                    3 * (membership_byte_sizes::exact_point + membership_byte_sizes::lattice_address +
                                         membership_byte_sizes::float3);
        if (limits.byte_refusal == nullptr) {
            if (!reserve_membership_bytes(count, face_bytes, limits.bytes))
                return capacity;
            constexpr auto placed_face_bytes = membership_byte_sizes::ground_face +
                                               3 * (membership_byte_sizes::exact_point + membership_byte_sizes::float3);
            if (pose && !reserve_membership_bytes(count, placed_face_bytes, limits.bytes))
                return capacity;
        }
        if (!reserve_membership_bytes(1, membership_byte_sizes::patch_product, limits.bytes, limits.byte_refusal))
            return capacity;
        ground_compile_storage storage{limits.bytes};
        ground_compile request{demand.cells};
        const bool tracked = limits.byte_refusal != nullptr && limits.byte_refusal->tracks_scene();
        if (limits.byte_refusal != nullptr)
            request.storage = &storage;
        if (tracked) {
            storage.owner = &limits;
            storage.admit = [](void* context, std::size_t bytes) noexcept {
                auto& budget = *static_cast<membership_prepare_limits*>(context);
                return reserve_membership_bytes(bytes, 1, budget.bytes, budget.byte_refusal);
            };
        }
        auto shape = compile_ground(*validated, request);
        if (const auto* error = std::get_if<refusal>(&shape)) {
            if (tracked && *limits.byte_refusal)
                return capacity;
            if (limits.byte_refusal != nullptr && storage.requested > storage.limit &&
                error->reason != refusal_reason::out_of_memory) {
                *limits.byte_refusal = membership_byte_request{storage.requested, limits.bytes};
                return capacity;
            }
            space_refusal reason{error->reason};
            reason.detail = *error;
            return membership_prepare_failure{not_representable, std::move(reason)};
        }
        result.patches_[read] = std::make_unique<membership_patch_product>();
        auto& patch = *result.patches_[read];
        auto& compiled = std::get<ground_shape>(shape);
        if (tracked)
            limits.bytes += storage.requested - storage.retained;
        else if (limits.byte_refusal != nullptr)
            limits.bytes -= storage.retained;
        patch.validated = validated;
        patch.physical.emplace(std::move(compiled));
        const auto& local_shape = patch.physical->data();
        if (pose && limits.byte_refusal != nullptr &&
            (!reserve_membership_bytes(local_shape.exact.size(), membership_byte_sizes::exact_point, limits.bytes,
                                       limits.byte_refusal) ||
             !reserve_membership_bytes(local_shape.faces.size(), membership_byte_sizes::ground_face, limits.bytes,
                                       limits.byte_refusal) ||
             !reserve_membership_bytes(local_shape.exact.size(), membership_byte_sizes::float3, limits.bytes,
                                       limits.byte_refusal)))
            return capacity;
        auto world = transform_patch(scope, local_shape, pose_ptr(pose));
        if (const auto* error = std::get_if<refusal>(&world)) {
            space_refusal reason{error->reason};
            reason.detail = *error;
            return membership_prepare_failure{not_representable, std::move(reason)};
        }
        auto* placed = std::get_if<std::optional<posed_patch>>(&world);
        if (placed == nullptr)
            return precision;
        if (*placed)
            patch.placed.emplace(std::move(**placed));
        patch.first = result.cells_.size();
        patch.rank = result.patch_count_++;
        for (std::size_t row = 0; row < 64; ++row) {
            auto bits = demand.cells.rows[row];
            while (bits != 0) {
                const auto bit = static_cast<std::size_t>(std::countr_zero(bits));
                const auto slot = static_cast<std::int32_t>(row * 64 + bit);
                bits &= bits - 1;
                const auto local = patch_coordinates(validated->patch(), slot);
                if (!patch_has_cell(validated->patch(), local))
                    continue;
                const auto& geometry = patch.physical->data();
                const auto faces = cell_faces(geometry, slot);
                const auto offset =
                    static_cast<std::size_t>(local.z) * static_cast<std::size_t>(validated->patch().rectangle.width) +
                    static_cast<std::size_t>(local.x);
                const bool indoor = (validated->patch().cells[offset].flags & 2U) != 0;
                membership_cell_product cell{{read, slot}, surface, {}, {}, static_cast<std::uint32_t>(faces.size()),
                                             indoor,       {}};
                if (!centre_and_polygon(scope, *surface, validated->patch().key, slot, cell))
                    return precision;
                if (const auto failure = raise_spans(scope, geometry, faces, cell, limits))
                    return *failure;
                if (pose && limits.byte_refusal != nullptr && validated->fallback(validated->patch().cells[offset])) {
                    auto& chart = result.legacy_charts_.emplace_back(legacy_chart{result.cells_.size(), {}});
                    const auto status = prepare_legacy_chart(scope, cell.polygon, limits, chart.triangles);
                    if (status != complete)
                        return membership_prepare_failure{status, {}};
                    if (counts != nullptr) {
                        counts->legacy_triangles += chart.triangles.faces.size();
                        counts->triangles += chart.triangles.faces.size();
                    }
                }
                if (counts != nullptr) {
                    const auto span = cell.spans[0].faces.size() + cell.spans[1].faces.size();
                    ++counts->unique_cell_products;
                    ++counts->polygons;
                    counts->polygon_corners += 4;
                    counts->face_key_rows += faces.size();
                    counts->span_triangles += span;
                    counts->triangles += faces.size() + span;
                }
                result.cells_.push_back(std::move(cell));
            }
        }
        patch.count = result.cells_.size() - patch.first;
    }
    const auto released = demands.release_patches();
    if (limits.byte_refusal != nullptr)
        limits.bytes += released;
    if (!result.placed_index_.build(result.cells_, limits.bytes, limits.byte_refusal))
        return capacity;
    result.remaining_ = {remaining_faces, limits.bytes};
    return result;
}

std::size_t membership_cells::find(membership_cell_demand demand) const noexcept {
    if (!has_patch(demand.read))
        return no_membership_cell;
    const auto& patch = *patches_[demand.read];
    const auto block = std::span{cells_}.subspan(patch.first, patch.count);
    const auto at = std::ranges::lower_bound(block, demand.slot, {}, [](const auto& row) { return row.demand.slot; });
    return at == block.end() || at->demand.slot != demand.slot
               ? no_membership_cell
               : patch.first + static_cast<std::size_t>(at - block.begin());
}

std::size_t membership_cells::find(const fp::FpScope& scope, const map_effective_view& view,
                                   const effective_surface& surface, exact_xz point) const noexcept {
    if (surface.pose)
        return placed_index_.find(scope, surface, cells_, point);
    {
        lattice_cell coord{};
        if (cell_under(surface.ground.frame, point, coord) == exact_status::ok) {
            const auto* read = view.read(patch_for_cell(surface.ground.id, coord));
            return read == nullptr
                       ? no_membership_cell
                       : find({static_cast<std::size_t>(read - view.reads.data()), slot_cell(coord.x, coord.z)});
        }
    }
    for (std::size_t i = 0; i < cells_.size(); ++i)
        if (cells_[i].surface == &surface && cells_[i].contains(scope, point))
            return i;
    return no_membership_cell;
}

const membership_prepared_triangles* membership_cells::charts(std::size_t cell) const noexcept {
    const auto found = std::ranges::lower_bound(legacy_charts_, cell, {}, &legacy_chart::cell);
    return found != legacy_charts_.end() && found->cell == cell ? &found->triangles : nullptr;
}

} // namespace khaoz::worlddata::map
