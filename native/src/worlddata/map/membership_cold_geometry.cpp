#include "membership_cold_geometry.hpp"

#include "filled.hpp"
#include "ground_query.hpp"
#include "membership_patch_geometry.hpp"
#include "space_geometry.hpp"
#include "wide_rational.hpp"

#include <array>
#include <bit>

namespace khaoz::worlddata::map {
namespace {

using enum membership_status;
const membership_cold_failure precision{not_representable, {}};

// A chain of the wrong kind is Invalid. A vertex that does not resolve leaves the ground missing.
[[noreturn]] void unresolved(const membership_cold_chain& plan, bool wrong_kind = false) {
    space_refusal reason{refusal_reason::space_chain_unresolved};
    reason.detail.record_id(plan.reference.id).patch(plan.reference.anchor);
    if (wrong_kind)
        reason.detail.resolution_status(invalid_resolution);
    throw membership_cold_failure{wrong_kind ? invalid : missing_geometry, reason};
}

[[noreturn]] void broken_sequence(const membership_cold_chain& plan) {
    space_refusal reason{refusal_reason::geometry_vertex_sequence_invalid};
    reason.detail.record_id(plan.reference.id).patch(plan.reference.anchor).field_path("Vertices");
    throw membership_cold_failure{invalid, reason};
}

std::optional<exact_value> first_physical_height(const membership_bound_context& context, membership_cell_demand cell,
                                                 exact_xz point) {
    const auto* shape = context.physical(cell);
    if (shape == nullptr)
        throw unprepared_membership(context.view(), cell, "Faces");
    face_height found;
    const auto result = ground_cell_heights(*shape, cell.slot, point, {&found, 1});
    if (result.count != 0)
        return found.height;
    if (result.status == answer_status::not_representable)
        throw precision;
    return std::nullopt;
}

std::span<const membership_triangle> opening_triangles(const membership_bound_context& context,
                                                       const membership_bound_request& request) {
    const auto* plane = context.opening(filled(request.opening), request.cell);
    if (plane == nullptr)
        throw unprepared_membership(context.view(), request.cell, "Opening", request.opening);
    return plane->faces;
}

exact_point authored_point(const fp::FpScope& fp, const map_effective_view& view, const membership_cold_chain& plan,
                           const chain_vertex& vertex) {
    if (!vertex.height_units || view.surface(vertex.vertex.surface_id) == nullptr)
        unresolved(plan);
    exact_xz point;
    const auto* surface = view.surface(vertex.vertex.surface_id);
    if (frame_world(surface->ground.frame, vertex.vertex.address, point) != exact_status::ok)
        throw precision;
    exact_value units, y;
    exact_value::make(*vertex.height_units, 1, units);
    if (frame_metres(surface->ground.frame, units, y) != exact_status::ok)
        throw precision;
    return cold_value(cold_geometry(placed_point(fp, *surface, {point.x, y, point.z})));
}

exact_point surface_chain_point(const fp::FpScope& fp, const membership_bound_context& context,
                                const membership_cold_chain& plan, std::span<const membership_cell_demand> cells,
                                const chain_vertex& vertex) {
    const auto& chain = std::get<boundary_chain>(plan.source->value);
    if (!chain.source_patch)
        unresolved(plan);
    const auto key = *chain.source_patch;
    if (vertex.height_units || vertex.vertex.surface_id != key.surface_id)
        unresolved(plan);
    const auto* read = context.view().read(key);
    if (read == nullptr)
        throw membership_cold_failure{missing_geometry, {}};
    const auto index = static_cast<std::size_t>(read - context.view().reads.data());
    const auto* validated = context.validated(index);
    if (validated == nullptr)
        throw unprepared_patch(context.view(), index, "ValidatedPatch");
    const auto anchored = submission_anchor_of(*validated);
    const auto* anchor = prepared_geometry_value(anchored);
    if (anchor == nullptr)
        throw precision;
    const membership_patch_geometry geometry(fp, *validated, *anchor);
    std::array<membership_parent_vertices, max_cell_triangles> parents;
    std::array<ground_vertex, max_parent_children> boundary;
    std::optional<exact_point> found;
    const auto see = [&](const ground_vertex& v) {
        if (v.address != vertex.vertex.address)
            return;
        if (found && *found != v.exact)
            broken_sequence(plan);
        found = v.exact;
    };
    for (const auto cell : cells) {
        const auto local = patch_coordinates(geometry.patch(), cell.slot);
        for (const auto offset : {patch_cell{0, 0}, patch_cell{1, 0}, patch_cell{0, 1}, patch_cell{1, 1}}) {
            ground_vertex corner;
            if (!geometry.corner({local.x + offset.x, local.z + offset.z}, corner))
                throw precision;
            see(corner);
        }
        if (!patch_present(geometry.patch(), local))
            continue;
        std::size_t count = 0;
        if (!geometry.parents(local, parents, count))
            throw precision;
        for (const auto& parent : std::span{parents}.first(count)) {
            std::size_t vertices = 0;
            if (!geometry.boundary(local, parent, boundary, vertices))
                throw precision;
            for (const auto& item : std::span{boundary}.first(vertices))
                see(item);
        }
    }
    if (!found)
        unresolved(plan);
    return cold_value(cold_geometry(placed_point(fp, *context.surface(key.surface_id), *found)));
}

exact_value interpolate(const exact_point& a, const exact_point& b, exact_xz point) {
    const bool x = a.x != b.x;
    const auto a_axis = wide_rational::from(x ? a.x : a.z);
    const auto b_axis = wide_rational::from(x ? b.x : b.z);
    const auto at = wide_rational::from(x ? point.x : point.z);
    const auto start = wide_rational::from(a.y), end = wide_rational::from(b.y);
    constexpr auto limbs = wide_rational_storage::result_limbs(8);
    std::array<std::array<std::uint64_t, limbs>, 6> storage;
    std::array<std::uint64_t, wide_rational_storage::scratch_limbs(8)> scratch;
    wide_rational delta, length, percentage, slope, rise, answer;
    exact_value result;
    if (at.subtract(a_axis, {storage[0], scratch}, delta) != exact_status::ok ||
        b_axis.subtract(a_axis, {storage[1], scratch}, length) != exact_status::ok ||
        delta.divide_by(length, {storage[2], scratch}, percentage) != exact_status::ok ||
        end.subtract(start, {storage[3], scratch}, slope) != exact_status::ok ||
        slope.multiply(percentage, {storage[4], scratch}, rise) != exact_status::ok ||
        start.add(rise, {storage[5], scratch}, answer) != exact_status::ok ||
        answer.try_narrow(result) != exact_status::ok)
        throw precision;
    return result;
}

} // namespace

std::optional<exact_value> cold_bound_height(const fp::FpScope& fp, const membership_bound_context& context,
                                             const membership_context_bound& bound, exact_xz point) {
    if (!bound.request)
        return std::nullopt;
    const auto request = *bound.request;
    if (bound.legacy) {
        const auto* ground = context.validated(request.cell.read);
        if (ground == nullptr)
            throw unprepared_patch(context.view(), request.cell.read, "ValidatedPatch");
        const auto pose = pose_for(context.surface(ground->surface().id)->pose);
        if (pose)
            return cold_value(cold_geometry(posed_legacy_height(fp, *ground, *pose, request.cell.slot, point)));
        const auto sampled =
            legacy_height_metres(ground->surface(), *context.view().reads[request.cell.read].payload, point);
        exact_value exact;
        if (sampled.status != legacy_status::ok || exact_value::from_single(sampled.metres, exact) != exact_status::ok)
            throw precision;
        return exact;
    }
    if (request.opening) {
        std::optional<exact_value> result;
        if (membership_height(fp, opening_triangles(context, request), point, result) != exact_status::ok)
            throw precision;
        return result;
    }
    return first_physical_height(context, request.cell, point);
}

int cold_bound_direction(const fp::FpScope& fp, const membership_bound_context& context,
                         const membership_context_bound& bound, exact_xz point) {
    if (!bound.request || bound.legacy)
        return 0;
    const auto request = *bound.request;
    int first = 0;
    bool chosen = false;
    const auto visit = [&](const membership_triangle& triangle) {
        std::optional<exact_value> height;
        if (triangle.height(fp, point, height) != exact_status::ok)
            throw precision;
        if (!height)
            return false;
        if (!chosen) {
            chosen = true;
            first = triangle.direction();
        }
        if (!triangle.contains(fp, point, true))
            return false;
        first = triangle.direction();
        return true;
    };
    if (request.opening) {
        for (const auto& triangle : opening_triangles(context, request))
            if (visit(triangle))
                break;
        return first;
    }
    const auto* shape = context.physical(request.cell);
    if (shape == nullptr)
        throw unprepared_membership(context.view(), request.cell, "Faces");
    const auto slot = request.cell.slot;
    const auto& rect = shape->rectangle;
    const auto x = slot % 64 - rect.min_x, z = slot / 64 - rect.min_z;
    if (x < 0 || z < 0 || x >= rect.width || z >= rect.depth)
        return 0;
    const auto offset =
        static_cast<std::size_t>(z) * static_cast<std::size_t>(rect.width) + static_cast<std::size_t>(x);
    std::array<std::byte, 4 * exact_affine::storage_bytes> bytes;
    for (auto i = shape->first_face[offset]; i < shape->first_face[offset + 1]; ++i) {
        const auto& face = shape->faces[i];
        membership_triangle triangle;
        if (membership_triangle::prepare(fp, {shape->exact[face.a], shape->exact[face.b], shape->exact[face.c]}, bytes,
                                         triangle) != exact_status::ok)
            throw precision;
        if (visit(triangle))
            break;
    }
    return first;
}

std::optional<exact_value> cold_span_height(const fp::FpScope& fp, const membership_bound_context& context,
                                            membership_cell_demand cell, exact_xz point, std::int32_t offset_units) {
    if (context.validated(cell.read) == nullptr)
        throw unprepared_patch(context.view(), cell.read, "ValidatedPatch");
    const auto pose = pose_for(context.surface(context.view().reads[cell.read].key.surface_id)->pose);
    const auto* shape = context.local(cell);
    if (shape == nullptr) {
        if (!pose)
            throw unprepared_membership(context.view(), cell, "Faces");
        if (context.physical_patch(cell.read) == nullptr)
            throw unprepared_patch(context.view(), cell.read, "LocalCompiled");
        return std::nullopt;
    }
    return cold_value(cold_geometry(surface_span_height(fp, *shape, pose_ptr(pose), cell.slot, point, offset_units)));
}

exact_value cold_chain_height(const fp::FpScope& fp, const membership_bound_context& context,
                              const membership_cold_plan& planned, std::size_t index, exact_xz point) {
    const auto& plan = planned.chains[index];
    if (plan.height)
        return *plan.height;
    const auto cells = std::span{planned.chain_cells}.subspan(plan.first_cell, plan.cell_count);
    for (const auto cell : cells)
        if (context.physical(cell) == nullptr)
            throw unprepared_membership(context.view(), cell, "Faces");
    const auto& chain = std::get<boundary_chain>(plan.source->value);
    if ((chain.kind == chain_kind::surface_edge) != chain.source_patch.has_value())
        unresolved(plan, true);
    const auto height = [&](const auto& vertex) {
        return chain.source_patch ? surface_chain_point(fp, context, plan, cells, vertex)
                                  : authored_point(fp, context.view(), plan, vertex);
    };
    const auto a = height(plan.ends.front()), b = height(plan.ends.back());
    if (!on_segment(fp, point, horizontal(a), horizontal(b)))
        broken_sequence(plan);
    return plan.height.emplace(interpolate(a, b, point));
}

membership_frame_point cold_presentation(const fp::FpScope& fp, const space_scope& scope, exact_point exact) noexcept {
    const auto local = [&](exact_value value, std::int16_t frame) {
        std::array<std::uint64_t, wide_rational_storage::result_limbs(2)> result;
        std::array<std::uint64_t, wide_rational_storage::scratch_limbs(2)> scratch;
        wide_rational coordinate;
        const auto origin = wide_rational::from(static_cast<std::int64_t>(frame) * 128);
        if (wide_rational::from(value).subtract(origin, {result, scratch}, coordinate) != exact_status::ok)
            return 0.0F;
        return static_cast<float>(coordinate.to_double(fp));
    };
    return {scope.frame, local(exact.x, scope.frame.x), exact.y.to_single(), local(exact.z, scope.frame.z)};
}

} // namespace khaoz::worlddata::map
