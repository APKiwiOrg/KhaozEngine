#include "ground_vertices.hpp"
#include "common/fp_scope.hpp"

namespace khaoz::worlddata::map {
namespace {

bool ok(exact_status status) noexcept { return status == exact_status::ok; }

exact_value whole(std::int64_t value) noexcept {
    exact_value result;
    exact_value::make(value, 1, result);
    return result;
}

/// Slot times 64 plus an offset inside the slot.
int128 lattice_of(std::int64_t slot, std::int32_t offset) noexcept {
    return signed_product(slot, slot_cells_per_side) + int128{offset};
}

bool offset_of(const exact_point& point, submission_anchor anchor, float3& out) noexcept {
    exact_value x, y, z;
    if (!ok(point.x.subtract(whole(anchor.x), x)) || !ok(point.y.subtract(whole(anchor.y), y)) ||
        !ok(point.z.subtract(whole(anchor.z), z)))
        return false;
    out = {x.to_single(), y.to_single(), z.to_single()};
    return true;
}

/// from + (to - from) * t
bool blend(exact_value from, exact_value to, exact_value t, exact_value& out) noexcept {
    exact_value delta;
    return ok(to.subtract(from, delta)) && ok(delta.multiply(t, delta)) && ok(from.add(delta, out));
}

/// a + (b - a) / 3 + (c - a) / 3
bool third(const std::array<exact_value, 3>& y, exact_value& out) noexcept {
    exact_value second, last;
    return ok(y[1].subtract(y[0], second)) && ok(second.divide_by_positive(3, second)) &&
           ok(y[2].subtract(y[0], last)) && ok(last.divide_by_positive(3, last)) && ok(y[0].add(second, out)) &&
           ok(out.add(last, out));
}

bool singles(const std::array<float, 3>& values, std::array<exact_value, 3>& out) noexcept {
    return ok(exact_value::from_single(values[0], out[0])) && ok(exact_value::from_single(values[1], out[1])) &&
           ok(exact_value::from_single(values[2], out[2]));
}

} // namespace

bool vertex_builder::corner_address(patch_cell at, lattice_address& out) const noexcept {
    const auto& patch = ground_.patch();
    const auto across = lattice_of(patch.key.slot_x, patch.rectangle.min_x + at.x);
    const auto along = lattice_of(patch.key.slot_z, patch.rectangle.min_z + at.z);
    if (!fits_int64(across) || !fits_int64(along))
        return false;
    out = {low_int64(across), low_int64(along), 1};
    return true;
}

bool vertex_builder::address(patch_cell cell, half_cell step, std::int32_t denominator,
                             lattice_address& out) const noexcept {
    lattice_address origin{};
    if (!corner_address(cell, origin))
        return false;
    auto x = signed_product(origin.x, denominator) + int128{step.x};
    auto z = signed_product(origin.z, denominator) + int128{step.z};
    const auto common = gcd(gcd(x.absolute(), z.absolute()), uint128::from(static_cast<std::uint64_t>(denominator)));
    const auto reduce = [common](int128 value) {
        const auto part = int128{divide(value.absolute(), common).quotient};
        return value.negative() ? -part : part;
    };
    x = reduce(x);
    z = reduce(z);
    if (!fits_int64(x) || !fits_int64(z))
        return false;
    out = {low_int64(x), low_int64(z), denominator / static_cast<std::int32_t>(common.low)};
    return true;
}

bool vertex_builder::place(const lattice_address& at, const heights& y, ground_vertex& out) const noexcept {
    exact_xz xz;
    if (!ok(frame_world(ground_.surface().frame, at, xz)))
        return false;
    out.address = at;
    out.exact = {xz.x, y.exact, xz.z};
    return offset_of({xz.x, y.submitted, xz.z}, anchor_, out.offset);
}

bool vertex_builder::corner(patch_cell cell, ground_vertex& out) const noexcept {
    lattice_address at{};
    if (!corner_address(cell, at))
        return false;
    const auto height = corner_height(ground_.patch(), cell.x, cell.z);
    exact_value metres;
    if (!ok(frame_metres(ground_.surface().frame, whole(height), metres)))
        return false;
    if (!ground_.legacy())
        return place(at, {metres, metres}, out);
    // The old tile ground keeps its float place beside the exact one.
    const auto origin_z = -int128{anchor_.z};
    const auto across = int128{at.x} - int128{anchor_.x};
    const auto along = int128{at.z} - origin_z;
    if (!fits_int64(origin_z) || !fits_int64(across) || !fits_int64(along) || !place(at, {metres, metres}, out))
        return false;
    out.offset = {static_cast<float>(low_int64(across)), static_cast<float>(height) * 0.01F,
                  -static_cast<float>(low_int64(along))};
    return true;
}

bool vertex_builder::point_address(patch_cell cell, lattice_point point, lattice_address& out) const noexcept {
    return address(cell, local_twice(point), 2, out);
}

bool vertex_builder::midpoint(patch_cell cell, lattice_point point, const ground_vertex& first,
                              const ground_vertex& second, ground_vertex& out) const noexcept {
    lattice_address at{};
    if (!point_address(cell, point, at))
        return false;
    exact_value half, y;
    if (!ok(second.exact.y.subtract(first.exact.y, half)) || !ok(half.divide_by_positive(2, half)) ||
        !ok(first.exact.y.add(half, y)))
        return false;
    if (!place(at, {y, y}, out))
        return false;
    if (ground_.legacy())
        out.offset = {(first.offset.x + second.offset.x) * 0.5F, (first.offset.y + second.offset.y) * 0.5F,
                      (first.offset.z + second.offset.z) * 0.5F};
    return true;
}

bool vertex_builder::insert_address(const insertion& where, lattice_address& out) const noexcept {
    const auto& [cell, run, step, segments] = where;
    half_cell local{0, step};
    if (run.edge == cell_edge::south)
        local = {step, 0};
    else if (run.edge == cell_edge::east)
        local = {segments, step};
    else if (run.edge == cell_edge::north)
        local = {step, segments};
    return address(cell, local, segments, out);
}

bool vertex_builder::insert(const insertion& where, const ground_vertex& from, const ground_vertex& to,
                            ground_vertex& out) const noexcept {
    const auto& run = where.run;
    const auto step = where.step, segments = where.segments;
    exact_value t;
    exact_value::make(2 * std::int64_t{step} - std::int64_t{run.start} * segments,
                      std::int64_t{run.end - run.start} * segments, t);
    heights y;
    if (!blend(from.exact.y, to.exact.y, t, y.exact))
        return false;
    y.submitted = y.exact;
    if (ground_.legacy()) {
        exact_value first, second;
        if (!ok(exact_value::from_single(from.offset.y, first)) || !ok(exact_value::from_single(to.offset.y, second)) ||
            !blend(first, second, t, y.submitted))
            return false;
    }
    lattice_address at{};
    return insert_address(where, at) && place(at, y, out);
}

bool vertex_builder::centre(patch_cell cell, const lattice_triangle& parent,
                            const std::array<const ground_vertex*, 3>& corners, ground_vertex& out) const noexcept {
    const auto a = local_twice(parent.a), b = local_twice(parent.b), c = local_twice(parent.c);
    lattice_address at{};
    if (!address(cell, {a.x + b.x + c.x, a.z + b.z + c.z}, 6, at))
        return false;
    heights y;
    if (!third({corners[0]->exact.y, corners[1]->exact.y, corners[2]->exact.y}, y.exact))
        return false;
    y.submitted = y.exact;
    if (ground_.legacy()) {
        std::array<exact_value, 3> sent;
        if (!singles({corners[0]->offset.y, corners[1]->offset.y, corners[2]->offset.y}, sent) ||
            !third(sent, y.submitted))
            return false;
    }
    return place(at, y, out);
}

std::variant<submission_anchor, refusal, exact_status> submission_anchor_of(const validated_ground& ground) noexcept {
    const auto& patch = ground.patch();
    const auto& [min_x, min_z, width, depth] = patch.rectangle;
    if (ground.legacy()) {
        const auto x = signed_product(patch.key.slot_x, slot_cells_per_side);
        const auto z = -signed_product(patch.key.slot_z, slot_cells_per_side);
        if (!fits_int64(x) || !fits_int64(z))
            return exact_status::overflow;
        return submission_anchor{low_int64(x), 0, low_int64(z)};
    }
    const auto& frame = ground.surface().frame;
    exact_xz first, last;
    const std::array<std::array<std::int32_t, 2>, 2> ends_of_patch{{{0, 0}, {width, depth}}};
    for (std::size_t i = 0; i < ends_of_patch.size(); ++i) {
        const auto across = lattice_of(patch.key.slot_x, min_x + ends_of_patch[i][0]);
        const auto along = lattice_of(patch.key.slot_z, min_z + ends_of_patch[i][1]);
        if (!fits_int64(across) || !fits_int64(along))
            return exact_status::overflow;
        if (const auto error = check_frame(frame))
            return *error;
        if (const auto status = frame_world(frame, {low_int64(across), low_int64(along), 1}, i == 0 ? first : last);
            status != exact_status::ok)
            return status;
    }
    std::int64_t lowest = patch.heights.front(), highest = lowest;
    for (const std::int64_t height : patch.heights) {
        lowest = height < lowest ? height : lowest;
        highest = height > highest ? height : highest;
    }
    exact_value middle;
    exact_value::make(lowest + highest, 2, middle);
    if (const auto status = frame_metres(frame, middle, middle); status != exact_status::ok)
        return status;
    const auto x = first.x < last.x ? first.x : last.x;
    const auto z = first.z < last.z ? first.z : last.z;
    return submission_anchor{x.floor(), middle.floor(), z.floor()};
}

std::optional<refusal> check_shared_vertex(const exact_point& expected, const ground_vertex& vertex,
                                           patch_key_view patch) noexcept {
    if (expected == vertex.exact)
        return std::nullopt;
    return refusal(refusal_reason::geometry_vertex_height_mismatch)
        .surface_id(patch.surface_id)
        .patch(patch)
        .address(vertex.address);
}

} // namespace khaoz::worlddata::map
