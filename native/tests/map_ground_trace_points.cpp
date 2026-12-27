#include "map_ground_trace.hpp"

#include "worlddata/map/exact_affine.hpp"

#include <doctest/doctest.h>

#include <ostream>

namespace map_ground_tests {
namespace {

using map::exact_value;
using map::exact_xz;

/// Thrown where the managed generator's arithmetic throws.
struct overflow : std::exception {};

exact_value made(std::int64_t numerator, std::int64_t denominator) noexcept {
    exact_value value;
    map::exact_value::make(numerator, denominator, value);
    return value;
}

void checked(map::exact_status status) {
    if (status != map::exact_status::ok)
        throw overflow{};
}

exact_value add(exact_value a, exact_value b) {
    checked(a.add(b, a));
    return a;
}
exact_value subtract(exact_value a, exact_value b) {
    checked(a.subtract(b, a));
    return a;
}
exact_value multiply(exact_value a, exact_value b) {
    checked(a.multiply(b, a));
    return a;
}

std::int64_t checked_scale(std::int64_t value, std::int64_t factor, std::int64_t offset) {
    const auto result = map::signed_product(value, factor) + map::int128{offset};
    if (result < map::int128{INT64_MIN} || result > map::int128{INT64_MAX})
        throw overflow{};
    return std::bit_cast<std::int64_t>(result.bits.low);
}

class places {
  public:
    places(const map::ground_shape_view& shape, random_source& random) noexcept : shape_(shape), random_(random) {}

    exact_xz place(int kind) {
        switch (kind) {
        case 0:
            return ground_of(shape_.exact[static_cast<std::size_t>(random_.below(count(shape_.exact)))]);
        case 1:
        case 2:
            return on_side(kind);
        case 3:
            return centroid();
        case 4:
            return beside();
        case 5:
        case 6:
            return lattice(kind);
        default:
            break;
        }
        const auto first = random_.next();
        const auto second = random_.next();
        const auto x = made(std::bit_cast<std::int64_t>(first), static_cast<std::int64_t>((second >> 1U) | 1U));
        const auto third = random_.next();
        const auto fourth = random_.next();
        return {x, made(std::bit_cast<std::int64_t>(third), static_cast<std::int64_t>((fourth >> 1U) | 1U))};
    }

  private:
    template <typename T> static int count(std::span<T> values) noexcept { return static_cast<int>(values.size()); }
    static exact_xz ground_of(const map::exact_point& point) noexcept { return {point.x, point.z}; }

    std::array<map::exact_point, 3> random_face() noexcept {
        const auto& face = shape_.faces[static_cast<std::size_t>(random_.below(count(shape_.faces)))];
        return {shape_.exact[face.a], shape_.exact[face.b], shape_.exact[face.c]};
    }

    exact_xz on_side(int kind) {
        const auto t = random_face();
        const auto side = static_cast<std::size_t>(random_.below(3));
        const auto &from = t[side], &to = t[(side + 1) % 3];
        const auto along = kind == 1 ? made(1, 2) : made(random_.below(9), 8);
        return {add(from.x, multiply(subtract(to.x, from.x), along)),
                add(from.z, multiply(subtract(to.z, from.z), along))};
    }

    exact_xz centroid() {
        const auto t = random_face();
        const auto third = made(1, 3);
        return {multiply(add(add(t[0].x, t[1].x), t[2].x), third), multiply(add(add(t[0].z, t[1].z), t[2].z), third)};
    }

    exact_xz beside() {
        const auto base = place(random_.below(3));
        const auto step = made(1, static_cast<std::int64_t>(std::uint64_t{1} << 40U));
        const auto across = made(random_.below(3) - 1, 1);
        const auto along = made(random_.below(3) - 1, 1);
        return {add(base.x, multiply(step, across)), add(base.z, multiply(step, along))};
    }

    struct axis_span {
        std::int64_t slot;
        int minimum;
        int size;
    };

    exact_value axis(int kind, const axis_span& along) {
        const auto [slot, minimum, size] = along;
        const std::int64_t parts = kind == 5 ? 16 : 1024;
        std::int64_t within = 0;
        if (kind == 5) {
            const auto cell = random_.below(size + 2) - 1;
            within = cell * parts + random_.below(17);
        } else {
            within = random_.below(size * static_cast<int>(parts) + 1);
        }
        const auto origin = checked_scale(slot, 64, minimum);
        const auto unit = shape_.frame.lattice.cell_unit_metres;
        const auto value =
            multiply(made(checked_scale(origin, parts, within), parts), made(unit.numerator, unit.denominator));
        if (kind == 5)
            return value;
        exact_value single;
        checked(map::exact_value::from_single(value.to_single(), single));
        return single;
    }

    exact_xz lattice(int kind) {
        const auto& r = shape_.rectangle;
        const auto x = axis(kind, {shape_.key.slot_x, r.min_x, r.width});
        auto z = axis(kind, {shape_.key.slot_z, r.min_z, r.depth});
        if (shape_.frame.lattice.rows == map::row_direction::negative_z)
            checked(z.negate(z));
        return {x, z};
    }

    const map::ground_shape_view& shape_;
    random_source& random_;
};

void cell_answers(const map::ground_shape_view& shape, const map::ground_frame& frame, exact_xz point, words& into) {
    map::lattice_cell under{};
    if (map::cell_under(frame, point, under) != map::exact_status::ok) {
        into.add(2);
        return;
    }
    const auto [column, row] = under;
    into.add(0);
    into.add(column);
    into.add(row);
    const bool here = map::floor_slot(column) == shape.key.slot_x && map::floor_slot(row) == shape.key.slot_z;
    std::array<map::face_height, 4 * map::max_parent_children> found{};
    const auto answer = map::ground_cell_heights(shape, here ? map::slot_cell(column, row) : -1, point, found);
    if (answer.status == map::answer_status::not_representable) {
        into.add(2);
        return;
    }
    into.add(answer.status == map::answer_status::none ? 1 : 0);
    into.add(static_cast<std::int64_t>(answer.count));
    for (std::size_t i = 0; i < answer.count; ++i) {
        into.add(found[i].face);
        into.add(found[i].height);
    }
}

void parent_answer(const map::ground_shape_view& shape, exact_xz point, random_source& random, words& into) {
    const auto face = static_cast<std::size_t>(random.below(static_cast<int>(shape.faces.size())));
    const std::int32_t cell = shape.faces[face].slot_cell;
    const auto parent = static_cast<std::uint8_t>(random.below(4));
    const auto answer = map::ground_parent_face(shape, {cell, parent}, point);
    if (answer.status == map::answer_status::none) {
        into.add(1);
    } else if (answer.status == map::answer_status::not_representable) {
        into.add(2);
    } else {
        into.add(0);
        into.add(shape.faces[answer.face].parent);
        into.add(shape.faces[answer.face].child);
    }
}

/// The kind of place a point hits, in the order of the managed enum.
enum class place_kind : std::uint8_t {
    outside,
    in_face,
    in_fan,
    cell_corner,
    shared_side,
    outline_side,
    inner_side,
    side_vertex,
    inner_vertex,
    beside,
};

/// Sorts a point by the faces around it, without the query code of the ground.
class classifier {
  public:
    explicit classifier(const map::ground_shape_view& shape) : shape_(shape) {
        for (const auto& face : shape.faces) {
            const auto &a = shape.exact[face.a], &b = shape.exact[face.b], &c = shape.exact[face.c];
            boxes_.push_back({std::min({a.x, b.x, c.x}), std::max({a.x, b.x, c.x}), std::min({a.z, b.z, c.z}),
                              std::max({a.z, b.z, c.z})});
        }
    }

    [[nodiscard]] place_kind of(std::uint32_t face, exact_xz point) const noexcept {
        const auto sides = sides_of(face, point);
        const auto zeros = std::count(sides.begin(), sides.end(), 0);
        const auto unit = shape_.frame.lattice.cell_unit_metres;
        const bool column = whole(point.x, unit), row = whole(point.z, unit);
        if (column && row)
            return place_kind::cell_corner;
        if (column || row) {
            if (zeros == 2)
                return place_kind::side_vertex;
            return shared(face, point) ? place_kind::shared_side : place_kind::outline_side;
        }
        if (zeros == 2)
            return place_kind::inner_vertex;
        if (zeros == 1)
            return place_kind::inner_side;
        const auto& found = shape_.faces[face];
        const auto children = std::count_if(shape_.faces.begin(), shape_.faces.end(), [&found](const auto& other) {
            return other.slot_cell == found.slot_cell && other.parent == found.parent;
        });
        return children > 1 ? place_kind::in_fan : place_kind::in_face;
    }

  private:
    struct box {
        exact_value min_x, max_x, min_z, max_z;
    };

    static bool whole(exact_value coordinate, map::lattice_unit unit) noexcept {
        const auto n = map::signed_product(coordinate.numerator(), unit.denominator).absolute();
        const auto d = map::signed_product(coordinate.denominator(), unit.numerator).bits;
        return !map::divide(n, d).remainder;
    }

    [[nodiscard]] std::array<int, 3> sides_of(std::uint32_t face, exact_xz point) const noexcept {
        const auto& at = shape_.faces[face];
        const auto &a = shape_.exact[at.a], &b = shape_.exact[at.b], &c = shape_.exact[at.c];
        const auto side = [this, point](const map::exact_point& from, const map::exact_point& to) noexcept {
            return map::exact_affine::orientation(scope_, {from.x, from.z}, {to.x, to.z}, point).sign;
        };
        return {side(a, b), side(b, c), side(c, a)};
    }

    [[nodiscard]] bool holds(std::uint32_t face, exact_xz point) const noexcept {
        const auto& at = shape_.faces[face];
        const auto &a = shape_.exact[at.a], &b = shape_.exact[at.b], &c = shape_.exact[at.c];
        const int area = map::exact_affine::orientation(scope_, {a.x, a.z}, {b.x, b.z}, {c.x, c.z}).sign;
        const auto sides = sides_of(face, point);
        return std::none_of(sides.begin(), sides.end(), [area](int side) { return side == -area; });
    }

    [[nodiscard]] bool shared(std::uint32_t face, exact_xz point) const noexcept {
        for (std::uint32_t other = 0; other < shape_.faces.size(); ++other) {
            const auto& box = boxes_[other];
            if (shape_.faces[other].slot_cell != shape_.faces[face].slot_cell && point.x >= box.min_x &&
                point.x <= box.max_x && point.z >= box.min_z && point.z <= box.max_z && holds(other, point))
                return true;
        }
        return false;
    }

    const khaoz::fp::FpScope scope_;
    const map::ground_shape_view& shape_;
    std::vector<box> boxes_;
};

} // namespace

long long run_points(const compiled_case& of, int count, random_source random, words& into, group& tallied) {
    const auto& shape = of.shape()->data();
    if (shape.faces.empty())
        return 0;
    long long asked = 0;
    places source(shape, random);
    const classifier kinds(shape);
    for (int i = 0; i < count; ++i) {
        const int kind = random.below(8);
        into.add(kind);
        exact_xz point;
        try {
            point = source.place(kind);
        } catch (const overflow&) {
            into.add(-1);
            continue;
        }
        ++asked;
        into.add(point.x);
        into.add(point.z);
        map::ground_answer answer{};
        map::ground_heights(shape, {&point, 1}, {&answer, 1});
        into.add(static_cast<std::int64_t>(answer.status));
        if (answer.status == map::answer_status::hit) {
            into.add(answer.face);
            into.add(answer.height);
        }
        const bool held = answer.status != map::answer_status::none;
        tallied.tally(static_cast<int>(held ? kinds.of(answer.face, point) : place_kind::outside));
        if (kind == 4)
            tallied.tally(static_cast<int>(place_kind::beside));
        if (i % 4 == 0)
            cell_answers(shape, shape.frame, point, into);
        if (i % 4 == 2)
            parent_answer(shape, point, random, into);
        if (i % 16 == 1) {
            const auto size = static_cast<int>(shape.exact.size());
            const auto low = shape.exact[static_cast<std::size_t>(random.below(size))].y;
            const auto high = shape.exact[static_cast<std::size_t>(random.below(size))].y;
            into.add(map::ground_meets_height(shape, low, high) ? 1 : 0);
        }
    }
    return asked;
}

} // namespace map_ground_tests
