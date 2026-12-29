#include "search_goal.hpp"

#include <array>
#include <cmath>
#include <utility>

namespace khaoz::worlddata::nav {
namespace {

template <std::size_t Capacity> struct expansion {
    std::array<double, Capacity> terms;
    std::size_t count{};

    void add(double value) noexcept {
        std::size_t next = 0;
        for (std::size_t i = 0; i < count; ++i) {
            const double part = terms[i];
            const double sum = value + part;
            const double part_in_sum = sum - value;
            const double error = (value - (sum - part_in_sum)) + (part - part_in_sum);
            if (error != 0.0)
                terms[next++] = error;
            value = sum;
        }
        if (value != 0.0 || next == 0)
            terms[next++] = value;
        count = next;
    }

    [[nodiscard]] bool positive() const noexcept { return count != 0 && terms[count - 1] > 0.0; }
};

template <std::size_t N> expansion<N> expand(const std::array<double, N>& terms) noexcept {
    expansion<N> result;
    for (const double term : terms)
        result.add(term);
    return result;
}

template <std::size_t N> expansion<N> nonnegative(expansion<N> result) noexcept {
    if (!result.positive())
        result.count = 0;
    return result;
}

expansion<2> horizontal(float first, float second) noexcept {
    if (first < second)
        std::swap(first, second);
    return expand<2>({first, -static_cast<double>(second)});
}

expansion<6> vertical(const search_goal& goal, float center, float target_height, float target_radius) noexcept {
    float target = goal.target.y;
    if (center < target)
        std::swap(center, target);
    return nonnegative(expand<6>({center, -static_cast<double>(target), -static_cast<double>(goal.body_half_height),
                                  -static_cast<double>(target_height), goal.body_radius, target_radius}));
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The target is taken from the feet, in the order of the formula.
expansion<9> rotated(khaoz_nav_vector feet, khaoz_nav_vector target, double x_factor, double z_factor,
                     float extent) noexcept {
    std::array<double, 9> terms{};
    const auto product = [&](std::size_t index, double factor, float value) {
        terms[index] = factor * value;
        terms[index + 1] = std::fma(factor, value, -terms[index]);
    };
    product(0, x_factor, feet.x);
    product(2, -x_factor, target.x);
    product(4, z_factor, feet.z);
    product(6, -z_factor, target.z);
    expansion<9> result;
    for (std::size_t i = 0; i < 8; ++i)
        result.add(terms[i]);
    if (!result.positive()) {
        result.count = 0;
        for (std::size_t i = 0; i < 8; ++i)
            result.add(-terms[i]);
    }
    result.add(-static_cast<double>(extent));
    return nonnegative(result);
}

template <std::size_t N, std::size_t Capacity>
void add_square(const expansion<N>& axis, double sign, expansion<Capacity>& sum) noexcept {
    for (std::size_t i = 0; i < axis.count; ++i)
        for (std::size_t j = i; j < axis.count; ++j) {
            const double product = axis.terms[i] * axis.terms[j];
            const double residual = std::fma(axis.terms[i], axis.terms[j], -product);
            const double factor = i == j ? sign : 2.0 * sign;
            sum.add(factor * product);
            sum.add(factor * residual);
        }
}

template <std::size_t X, std::size_t Y, std::size_t Z>
bool within(const expansion<X>& x, const expansion<Y>& y, const expansion<Z>& z, const expansion<3>& range) noexcept {
    expansion<X*(X + 1) + Y*(Y + 1) + Z*(Z + 1) + 12> sum;
    add_square(x, 1.0, sum);
    add_square(y, 1.0, sum);
    add_square(z, 1.0, sum);
    add_square(range, -1.0, sum);
    return !sum.positive();
}

bool finite(khaoz_nav_vector point) noexcept {
    return std::isfinite(point.x) && std::isfinite(point.y) && std::isfinite(point.z);
}
bool nonnegative(float value) noexcept { return std::isfinite(value) && value >= 0.0F; }
bool positive(float value) noexcept { return std::isfinite(value) && value > 0.0F; }

} // namespace

bool valid_goal(const search_goal& goal) noexcept {
    if (goal.kind == goal_kind::point)
        return finite(goal.anchor);
    if (goal.kind == goal_kind::cells)
        return true;
    if (!finite(goal.anchor) || !finite(goal.target) || !nonnegative(goal.extent) || !nonnegative(goal.range) ||
        !positive(goal.body_radius) || !nonnegative(goal.body_half_height) || goal.body_half_height < goal.body_radius)
        return false;
    switch (goal.kind) {
    case goal_kind::capsule:
        return positive(goal.target_radius) && nonnegative(goal.target_half_height) &&
               goal.target_half_height >= goal.target_radius;
    case goal_kind::box:
        return positive(goal.half_extents.x) && nonnegative(goal.half_extents.y) && positive(goal.half_extents.z) &&
               std::abs(goal.yaw_cosine) <= 1.0 && std::abs(goal.yaw_sine) <= 1.0;
    default:
        return goal.kind == goal_kind::reach_point;
    }
}

bool reaches(const search_goal& goal, khaoz_nav_vector feet) noexcept {
    const float center = feet.y + goal.body_half_height;
    if (!finite(feet) || !std::isfinite(center))
        return false;
    const float radius = goal.kind == goal_kind::capsule ? goal.target_radius : 0.0F;
    const auto boundary = expand<3>({goal.body_radius, radius, goal.range});
    if (goal.kind == goal_kind::box)
        return within(rotated(feet, goal.target, goal.yaw_cosine, -goal.yaw_sine, goal.half_extents.x),
                      vertical(goal, center, goal.half_extents.y, 0.0F),
                      rotated(feet, goal.target, goal.yaw_sine, goal.yaw_cosine, goal.half_extents.z), boundary);
    const float height = goal.kind == goal_kind::capsule ? goal.target_half_height : 0.0F;
    return within(horizontal(feet.x, goal.target.x), vertical(goal, center, height, radius),
                  horizontal(feet.z, goal.target.z), boundary);
}

} // namespace khaoz::worlddata::nav
