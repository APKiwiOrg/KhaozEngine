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

membership_prepare_status prepare_faces(const fp::FpScope& scope, std::span<const std::array<exact_point, 3>> triangles,
                                        std::span<membership_triangle> faces, std::vector<std::byte>& coefficients,
                                        std::size_t& bytes, membership_byte_refusal* byte_refusal) {
    std::array<std::byte, 4 * exact_affine::storage_bytes> scratch;
    std::size_t stored = 0;
    for (std::size_t i = 0; i < triangles.size(); ++i) {
        if (membership_triangle::prepare(scope, triangles[i], scratch, faces[i]) != exact_status::ok)
            return not_representable;
        stored += faces[i].stored_bytes();
    }
    if (stored == 0)
        return complete;
    if (!reserve_membership_bytes(stored, 1, bytes, byte_refusal))
        return capacity_exceeded;
    coefficients.resize(stored);
    auto free = std::span{coefficients};
    for (std::size_t i = 0; i < triangles.size(); ++i) {
        if (faces[i].stored_bytes() == 0)
            continue;
        if (membership_triangle::prepare(scope, triangles[i], free, faces[i]) != exact_status::ok)
            return not_representable;
        free = free.subspan(faces[i].stored_bytes());
    }
    return complete;
}

membership_prepare_status prepare_triangles(const fp::FpScope& scope,
                                            std::span<const std::array<exact_point, 3>> triangles, std::size_t& bytes,
                                            membership_prepared_triangles& result,
                                            membership_byte_refusal* byte_refusal) {
    if (!reserve_membership_bytes(triangles.size(), membership_byte_sizes::triangle, bytes, byte_refusal))
        return capacity_exceeded;
    result.faces.resize(triangles.size());
    return prepare_faces(scope, triangles, result.faces, result.coefficients, bytes, byte_refusal);
}

bool membership_cell_product::contains(const fp::FpScope& scope, exact_xz point) const noexcept {
    return surface_contains(scope, polygon, point, true);
}

std::variant<membership_cells, membership_prepare_failure>
membership_cells::build(const fp::FpScope& scope, const map_effective_view& view, const membership_inventory& inventory,
                        membership_demands& demands, membership_prepare_limits limits,
                        membership_face_allowance* face_allowance, membership_geometry_counts* counts) {
    namespace charge = membership_byte_sizes;
    membership_cells result;
    std::size_t patch_count = 0, cell_count = 0, chart_count = 0;
    for (const auto& [read, demand] : demands.patches) {
        if (!inventory.ground(view, read))
            continue;
        ++patch_count;
        chart_count += demand.chart_faces / 4;
        for (const auto row : demand.cells.rows)
            cell_count += static_cast<std::size_t>(std::popcount(row));
    }
    static_assert(!charge::release_container_layout || sizeof(legacy_chart) <= charge::legacy_chart);
    if (!reserve_membership_bytes(cell_count, charge::cell_product, limits.bytes, limits.byte_refusal) ||
        !reserve_membership_bytes(patch_count, charge::rank, limits.bytes, limits.byte_refusal) ||
        !reserve_membership_bytes(chart_count, charge::legacy_chart, limits.bytes, limits.byte_refusal))
        return capacity;
    result.legacy_charts_.reserve(chart_count);
    result.cells_.reserve(cell_count);
    result.patches_.reserve(patch_count);
    std::size_t remaining_faces = limits.faces;
    for (auto row = demands.patches.begin(); row != demands.patches.end();
         row = demands.patches.release(row, limits.bytes)) {
        const auto& [read, demand] = *row;
        const auto validated = inventory.ground(view, read);
        if (!validated)
            continue;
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
        if (!reserve_membership_bytes(1, charge::patch_product, limits.bytes, limits.byte_refusal))
            return capacity;
        ground_compile_storage storage{limits.bytes};
        ground_compile request{.cells = demand.cells, .table = false, .storage = &storage};
        const bool tracked = limits.byte_refusal != nullptr && limits.byte_refusal->tracks_scene();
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
            if (storage.requested > storage.limit && error->reason != refusal_reason::out_of_memory) {
                if (limits.byte_refusal != nullptr)
                    *limits.byte_refusal = membership_byte_request{storage.requested, limits.bytes};
                return capacity;
            }
            space_refusal reason{error->reason};
            reason.detail = *error;
            return membership_prepare_failure{not_representable, std::move(reason)};
        }
        if (tracked) {
            const auto scratch = storage.requested - storage.retained;
            limits.bytes += scratch;
            limits.byte_refusal->refund(scratch);
        } else {
            limits.bytes -= storage.retained;
        }
        const auto rank = result.patches_.size();
        auto& patch = *result.patches_.emplace_back(std::make_unique<membership_patch_product>());
        patch.read = read;
        patch.validated = validated;
        patch.physical.emplace(std::move(std::get<ground_shape>(shape)));
        const auto& geometry = patch.physical->data();
        if (pose &&
            (!reserve_membership_bytes(geometry.exact.size(), charge::exact_point + charge::float3, limits.bytes,
                                       limits.byte_refusal) ||
             !reserve_membership_bytes(geometry.faces.size(), charge::ground_face, limits.bytes, limits.byte_refusal)))
            return capacity;
        auto world = transform_patch(scope, geometry, pose_ptr(pose));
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
        // The faces stand in the order of their cells, so the end of one cell is the start of the next.
        std::uint32_t next_face = 0;
        for (std::size_t z = 0; z < 64; ++z) {
            auto bits = demand.cells.rows[z];
            while (bits != 0) {
                const auto x = static_cast<std::size_t>(std::countr_zero(bits));
                const auto slot = static_cast<std::int32_t>(z * 64 + x);
                bits &= bits - 1;
                const auto local = patch_coordinates(validated->patch(), slot);
                if (!patch_has_cell(validated->patch(), local))
                    continue;
                ground_face_run run{next_face, 0};
                while (next_face < geometry.faces.size() && geometry.faces[next_face].slot_cell == slot)
                    ++next_face;
                run.count = next_face - run.first;
                const auto faces = geometry.faces.subspan(run.first, run.count);
                const auto offset =
                    static_cast<std::size_t>(local.z) * static_cast<std::size_t>(validated->patch().rectangle.width) +
                    static_cast<std::size_t>(local.x);
                const bool indoor = (validated->patch().cells[offset].flags & 2U) != 0;
                membership_cell_product cell{{read, slot}, rank, surface, {}, {}, run, indoor, {}};
                if (!centre_and_polygon(scope, *surface, validated->patch().key, slot, cell))
                    return precision;
                if (const auto failure = raise_spans(scope, geometry, faces, cell, limits))
                    return *failure;
                if (pose && validated->fallback(validated->patch().cells[offset])) {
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
    }
    demands.patches.release_all(limits.bytes);
    if (!result.placed_index_.build(result.cells_, limits.bytes, limits.byte_refusal))
        return capacity;
    result.remaining_ = {remaining_faces, limits.bytes, limits.byte_refusal};
    return result;
}

bool membership_cells::has_patch(std::size_t read) const noexcept {
    const auto at = std::ranges::lower_bound(patches_, read, {}, [](const auto& row) { return row->read; });
    return at != patches_.end() && (*at)->read == read;
}

std::size_t membership_cells::find(membership_cell_demand demand) const noexcept {
    const auto at = std::ranges::lower_bound(cells_, demand, {}, &membership_cell_product::demand);
    return at == cells_.end() || at->demand != demand ? no_membership_cell
                                                      : static_cast<std::size_t>(at - cells_.begin());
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
