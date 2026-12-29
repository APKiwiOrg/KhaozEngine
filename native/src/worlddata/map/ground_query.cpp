#include "ground_query.hpp"

#include "bounded_exact.hpp"
#include "common/fp_scope.hpp"
#include "exact_affine.hpp"
#include "wide_rational.hpp"

#include <algorithm>
#include <bit>

namespace khaoz::worlddata::map {
namespace {

struct triangle {
    const exact_point& a;
    const exact_point& b;
    const exact_point& c;
};

triangle corners_of(const ground_shape_view& shape, std::uint32_t face) noexcept {
    const auto& at = shape.faces[face];
    return {shape.exact[at.a], shape.exact[at.b], shape.exact[at.c]};
}

// Seen from above, floor faces turn one way and ceiling faces the other.
bool holds(const fp::FpScope& scope, surface_role role, const triangle& t, exact_xz point) noexcept {
    const int outside = role == surface_role::ceiling ? -1 : 1;
    const exact_xz a{t.a.x, t.a.z}, b{t.b.x, t.b.z}, c{t.c.x, t.c.z};
    return exact_affine::orientation(scope, a, b, point).sign != outside &&
           exact_affine::orientation(scope, b, c, point).sign != outside &&
           exact_affine::orientation(scope, c, a, point).sign != outside;
}

/// The values of one height. The parts of its operands reach 38 limbs at most.
class wide_height {
  public:
    wide_rational difference(const wide_rational& a, const wide_rational& b) noexcept {
        wide_rational out;
        failed_ = failed_ || a.subtract(b, storage(a, b), out) != exact_status::ok;
        return out;
    }
    wide_rational sum(const wide_rational& a, const wide_rational& b) noexcept {
        wide_rational out;
        failed_ = failed_ || a.add(b, storage(a, b), out) != exact_status::ok;
        return out;
    }
    wide_rational product(const wide_rational& a, const wide_rational& b) noexcept {
        wide_rational out;
        failed_ = failed_ || a.multiply(b, storage(a, b), out) != exact_status::ok;
        return out;
    }
    wide_rational quotient(const wide_rational& a, const wide_rational& b) noexcept {
        wide_rational out;
        failed_ = failed_ || a.divide_by(b, storage(a, b), out) != exact_status::ok;
        return out;
    }
    /// MapSubdividedTriangle.CrossWide.
    wide_rational cross(const wide_point& a, const wide_point& b, const wide_point& c) noexcept {
        return difference(product(difference(b.x, a.x), difference(c.z, a.z)),
                          product(difference(c.x, a.x), difference(b.z, a.z)));
    }
    [[nodiscard]] bool failed() const noexcept { return failed_; }

  private:
    wide_rational_storage storage(const wide_rational& a, const wide_rational& b) noexcept {
        const auto x = a.parts();
        const auto y = b.parts();
        const auto longest =
            std::max({x.numerator.size(), x.denominator.size(), y.numerator.size(), y.denominator.size()});
        const auto need = wide_rational_storage::result_limbs(longest);
        const auto scratch = wide_rational_storage::scratch_limbs(longest);
        if (need > results_.size() - used_ || scratch > scratch_.size())
            return {};
        const auto result = std::span(results_).subspan(used_, need);
        used_ += need;
        return {result, std::span(scratch_).first(scratch)};
    }

    std::array<std::uint64_t, 1024> results_;
    std::array<std::uint64_t, 1280> scratch_;
    std::size_t used_ = 0;
    bool failed_ = false;
};

/// The height of a face at a point it holds.
bool height_at(const triangle& t, exact_xz point, exact_value& out) noexcept {
    if (t.a.y == t.b.y && t.a.y == t.c.y) {
        out = t.a.y;
        return true;
    }
    wide_height math;
    const auto a = wide_point::from(t.a), b = wide_point::from(t.b), c = wide_point::from(t.c);
    const wide_point p{wide_rational::from(point.x), {}, wide_rational::from(point.z)};
    const auto area = math.cross(a, b, c);
    const auto towards_b = math.quotient(math.cross(a, p, c), area);
    const auto towards_c = math.quotient(math.cross(a, b, p), area);
    const auto first = math.sum(a.y, math.product(math.difference(b.y, a.y), towards_b));
    const auto height = math.sum(first, math.product(math.difference(c.y, a.y), towards_c));
    return !math.failed() && height.try_narrow(out) == exact_status::ok;
}

struct lattice_line {
    int128 cell;
    bool on_line;
};

lattice_line lattice_offset(uint128_division divided, bool negative, int128 origin) noexcept {
    auto cell = int128{divided.quotient};
    if (negative) {
        cell = -cell;
        if (divided.remainder)
            cell = cell - int128{1};
    }
    return {cell - origin, !divided.remainder};
}

template <bool unit_metres>
lattice_line line_of(exact_value coordinate, lattice_unit unit, bool negate, int128 origin) noexcept {
    if constexpr (unit_metres) {
        const auto numerator = magnitude(coordinate.numerator());
        const auto denominator = static_cast<std::uint64_t>(coordinate.denominator());
        const bool binary = std::has_single_bit(denominator);
        const auto quotient =
            binary ? numerator >> static_cast<unsigned>(std::countr_zero(denominator)) : numerator / denominator;
        const auto remainder = binary ? numerator & (denominator - 1) : numerator % denominator;
        return lattice_offset({uint128::from(quotient), uint128::from(remainder)}, (coordinate.sign() < 0) != negate,
                              origin);
    } else {
        const auto n = signed_product(coordinate.numerator(), unit.denominator);
        const auto d = signed_product(coordinate.denominator(), unit.numerator).bits;
        return lattice_offset(divide(n.absolute(), d), n.negative() != negate, origin);
    }
}

struct query_lattice {
    lattice_unit unit;
    int128 origin_x;
    int128 origin_z;
    bool flipped;

    explicit query_lattice(const ground_shape_view& shape) noexcept
        : unit(shape.frame.lattice.cell_unit_metres),
          origin_x(signed_product(shape.key.slot_x, slot_cells_per_side) + int128{shape.rectangle.min_x}),
          origin_z(signed_product(shape.key.slot_z, slot_cells_per_side) + int128{shape.rectangle.min_z}),
          flipped(shape.frame.lattice.rows == row_direction::negative_z) {}
};

/// The columns or rows of a rectangle whose closed cells hold a coordinate, lowest first.
struct candidates {
    std::array<std::int32_t, 2> at{};
    std::size_t count = 0;

    candidates(lattice_line line, std::int32_t size) noexcept {
        if (line.on_line)
            keep(line.cell - int128{1}, size);
        keep(line.cell, size);
    }

  private:
    void keep(int128 cell, std::int32_t size) noexcept {
        if (cell >= int128{0} && cell < int128{size})
            at[count++] = static_cast<std::int32_t>(cell.bits.low);
    }
};

ground_answer query_face(const fp::FpScope& scope, const ground_shape_view& shape, std::uint32_t face,
                         exact_xz point) noexcept {
    const auto t = corners_of(shape, face);
    const int outside = shape.role == surface_role::ceiling ? -1 : 1;
    const auto small = bounded_exact::face(
        t.a, t.b, t.c, point, outside, static_cast<std::uint64_t>(shape.frame.lattice.height_unit_metres.denominator));
    switch (small.status) {
    case bounded_exact::face_status::outside:
        return {answer_status::none, 0, {}};
    case bounded_exact::face_status::hit:
        return {answer_status::hit, face, small.height};
    case bounded_exact::face_status::not_representable:
        return {answer_status::not_representable, face, {}};
    case bounded_exact::face_status::fallback:
        break;
    }

    auto wide = ground_face_reference(scope, t.a, t.b, t.c, point, shape.role);
    if (wide.status != answer_status::none)
        wide.face = face;
    return wide;
}

template <bool unit_metres>
ground_answer first_hit(const fp::FpScope& scope, const ground_shape_view& shape, const query_lattice& lattice,
                        exact_xz point) noexcept {
    const auto& r = shape.rectangle;
    const candidates columns(line_of<unit_metres>(point.x, lattice.unit, false, lattice.origin_x), r.width);
    const candidates rows(line_of<unit_metres>(point.z, lattice.unit, lattice.flipped, lattice.origin_z), r.depth);
    for (std::size_t j = 0; j < rows.count; ++j) {
        for (std::size_t i = 0; i < columns.count; ++i) {
            const auto cell = static_cast<std::size_t>(std::int64_t{rows.at[j]} * r.width + columns.at[i]);
            for (auto face = shape.first_face[cell]; face < shape.first_face[cell + 1]; ++face) {
                const auto answer = query_face(scope, shape, face, point);
                if (answer.status != answer_status::none)
                    return answer;
            }
        }
    }
    return {answer_status::none, 0, {}};
}

struct face_range {
    std::uint32_t first = 0;
    std::uint32_t last = 0;
};

face_range faces_of(const ground_shape_view& shape, std::int32_t cell) noexcept {
    const auto& r = shape.rectangle;
    const auto x = cell % 64 - r.min_x, z = cell / 64 - r.min_z;
    if (cell < 0 || cell >= 4096 || x < 0 || x >= r.width || z < 0 || z >= r.depth)
        return {};
    const auto index = static_cast<std::size_t>(std::int64_t{z} * r.width + x);
    return {shape.first_face[index], shape.first_face[index + 1]};
}

} // namespace

ground_answer ground_face_reference(const fp::FpScope& scope, const exact_point& a, const exact_point& b,
                                    const exact_point& c, exact_xz point, surface_role role) noexcept {
    const triangle t{a, b, c};
    if (!holds(scope, role, t, point))
        return {answer_status::none, 0, {}};

    exact_value height;
    if (!height_at(t, point, height))
        return {answer_status::not_representable, 0, {}};
    return {answer_status::hit, 0, height};
}

refusal ground_height_refusal(const ground_shape_view& shape) noexcept {
    return refusal(refusal_reason::geometry_not_representable)
        .patch(shape.key)
        .surface_id(shape.key.surface_id)
        .operation("ExactHeight");
}

void ground_heights(const ground_shape_view& shape, std::span<const exact_xz> points,
                    std::span<ground_answer> answers) noexcept {
    const fp::FpScope scope;
    const auto count = std::min(points.size(), answers.size());
    const query_lattice lattice(shape);
    const auto query = [&]<bool unit_metres> {
        for (std::size_t i = 0; i < count; ++i)
            answers[i] = first_hit<unit_metres>(scope, shape, lattice, points[i]);
    };
    if (lattice.unit.numerator == 1 && lattice.unit.denominator == 1)
        query.operator()<true>();
    else
        query.operator()<false>();
}

cell_answer ground_cell_heights(const ground_shape_view& shape, std::int32_t cell, exact_xz point,
                                std::span<face_height> into) noexcept {
    const auto [first, last] = faces_of(shape, cell);
    return ground_run_heights(shape, {first, last - first}, point, into);
}

cell_answer ground_run_heights(const ground_shape_view& shape, ground_face_run run, exact_xz point,
                               std::span<face_height> into) noexcept {
    const fp::FpScope scope;
    std::size_t count = 0;
    for (auto face = run.first; face < run.first + run.count; ++face) {
        const auto answer = query_face(scope, shape, face, point);
        if (answer.status == answer_status::none)
            continue;
        if (answer.status == answer_status::not_representable)
            return {answer_status::not_representable, count};
        if (count < into.size())
            into[count] = {answer.face, answer.height};
        ++count;
    }
    return {count == 0 ? answer_status::none : answer_status::hit, count};
}

face_answer ground_parent_face(const ground_shape_view& shape, parent_triangle which, exact_xz point) noexcept {
    const fp::FpScope scope;
    const auto [cell, parent] = which;
    auto [first, last] = faces_of(shape, cell);
    while (first < last && shape.faces[first].parent != parent)
        ++first;
    auto end = first;
    while (end < last && shape.faces[end].parent == parent)
        ++end;
    if (first == end)
        return {answer_status::none, 0};
    if (end - first > 1) {
        for (auto face = first; face < end; ++face) {
            const auto answer = query_face(scope, shape, face, point);
            if (answer.status != answer_status::none)
                return {answer.status, answer.face};
        }
    }
    return {answer_status::hit, first};
}

bool ground_meets_height(const ground_shape_view& shape, exact_value low, exact_value high) noexcept {
    return std::any_of(shape.faces.begin(), shape.faces.end(), [&](const ground_face& face) {
        const auto& a = shape.exact[face.a].y;
        const auto& b = shape.exact[face.b].y;
        const auto& c = shape.exact[face.c].y;
        return (a >= low || b >= low || c >= low) && (a <= high || b <= high || c <= high);
    });
}

} // namespace khaoz::worlddata::map
