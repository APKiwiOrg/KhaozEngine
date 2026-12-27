#include "matrix_checks.hpp"

#include "render/frame_math.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>
#include <limits>

// Compiled without contraction, because a fused product would round a determinant near zero differently.
namespace khaoz::render::gltf {
namespace {

using axis = frame_vec3;

constexpr float small_scale = 0.0001F;

float length_of(const axis& value) noexcept {
    return std::sqrt(value[0] * value[0] + value[1] * value[1] + value[2] * value[2]);
}

axis normalized(const axis& value) noexcept {
    const float length = length_of(value);
    return {value[0] / length, value[1] / length, value[2] / length};
}

float determinant(const std::array<axis, 3>& m) noexcept {
    return m[0][0] * (m[1][1] * m[2][2] - m[1][2] * m[2][1]) - m[0][1] * (m[1][0] * m[2][2] - m[1][2] * m[2][0]) +
           m[0][2] * (m[1][0] * m[2][1] - m[1][1] * m[2][0]);
}

} // namespace

bool affine(const matrix_values& m) noexcept {
    const bool finite = std::all_of(m.begin(), m.end(), [](float value) { return std::isfinite(value); });
    return finite && m[3] == 0 && m[7] == 0 && m[11] == 0 && m[15] == 1;
}

bool invertible(const matrix_values& m) noexcept {
    const float a = m[10] * m[15] - m[11] * m[14];
    const float b = m[9] * m[15] - m[11] * m[13];
    const float c = m[9] * m[14] - m[10] * m[13];
    const float d = m[8] * m[15] - m[11] * m[12];
    const float e = m[8] * m[14] - m[10] * m[12];
    const float f = m[8] * m[13] - m[9] * m[12];
    const float first = m[5] * a - m[6] * b + m[7] * c;
    const float second = -(m[4] * a - m[6] * d + m[7] * e);
    const float third = m[4] * b - m[5] * d + m[7] * f;
    const float fourth = -(m[4] * c - m[5] * e + m[6] * f);
    const float det = m[0] * first + m[1] * second + m[2] * third + m[3] * fourth;
    return !(std::fabs(det) < std::numeric_limits<float>::denorm_min());
}

namespace {

struct decomposition {
    std::array<axis, 3> basis;
    frame_vec3 scales;
    bool succeeded;
};

decomposition split_basis(const matrix_values& m) noexcept {
    constexpr std::array<axis, 3> unit{{{1, 0, 0}, {0, 1, 0}, {0, 0, 1}}};
    std::array<axis, 3> rows{{{m[0], m[1], m[2]}, {m[4], m[5], m[6]}, {m[8], m[9], m[10]}}};
    frame_vec3 scales{length_of(rows[0]), length_of(rows[1]), length_of(rows[2])};
    // The largest scale first, then the next.
    std::array<std::size_t, 3> order{};
    const float x = scales[0];
    const float y = scales[1];
    const float z = scales[2];
    if (x < y)
        order = y < z ? std::array<std::size_t, 3>{2, 1, 0}
                      : (x < z ? std::array<std::size_t, 3>{1, 2, 0} : std::array<std::size_t, 3>{1, 0, 2});
    else
        order = x < z ? std::array<std::size_t, 3>{2, 0, 1}
                      : (y < z ? std::array<std::size_t, 3>{0, 2, 1} : std::array<std::size_t, 3>{0, 1, 2});
    const auto [largest, middle, smallest] = order;
    if (scales[largest] < small_scale)
        rows[largest] = unit[largest];
    rows[largest] = normalized(rows[largest]);
    if (scales[middle] < small_scale) {
        const float ax = std::fabs(rows[largest][0]);
        const float ay = std::fabs(rows[largest][1]);
        const float az = std::fabs(rows[largest][2]);
        const std::size_t away =
            ax < ay ? (!(ay < az) ? (!(ax < az) ? 2U : 0U) : 0U) : (ax < az ? 1U : (ay < az ? 1U : 2U));
        rows[middle] = cross(rows[largest], unit[away]);
    }
    rows[middle] = normalized(rows[middle]);
    if (scales[smallest] < small_scale)
        rows[smallest] = cross(rows[largest], rows[middle]);
    rows[smallest] = normalized(rows[smallest]);
    float det = determinant(rows);
    if (det < 0) {
        rows[largest] = {-rows[largest][0], -rows[largest][1], -rows[largest][2]};
        scales[largest] = -scales[largest];
        det = -det;
    }
    const float off = det - 1;
    return {rows, scales, !(small_scale < off * off)};
}

frame_vec4 quaternion_from_basis(const std::array<axis, 3>& basis) noexcept {
    const auto& [x, y, z] = basis;
    const float trace = (x[0] + y[1]) + z[2];
    if (trace > 0.0F) {
        const float root = std::sqrt(trace + 1.0F);
        const float inverse = 0.5F / root;
        return {(y[2] - z[1]) * inverse, (z[0] - x[2]) * inverse, (x[1] - y[0]) * inverse, root * 0.5F};
    }
    if (x[0] >= y[1] && x[0] >= z[2]) {
        const float root = std::sqrt(((1.0F + x[0]) - y[1]) - z[2]);
        const float inverse = 0.5F / root;
        return {0.5F * root, (x[1] + y[0]) * inverse, (x[2] + z[0]) * inverse, (y[2] - z[1]) * inverse};
    }
    if (y[1] > z[2]) {
        const float root = std::sqrt(((1.0F + y[1]) - x[0]) - z[2]);
        const float inverse = 0.5F / root;
        return {(y[0] + x[1]) * inverse, 0.5F * root, (z[1] + y[2]) * inverse, (z[0] - x[2]) * inverse};
    }
    const float root = std::sqrt(((1.0F + z[2]) - x[0]) - y[1]);
    const float inverse = 0.5F / root;
    return {(z[0] + x[2]) * inverse, (z[1] + y[2]) * inverse, 0.5F * root, (x[1] - y[0]) * inverse};
}

} // namespace

bool decomposable(const matrix_values& m) noexcept { return split_basis(m).succeeded; }

joint_pose pose_from_matrix(const matrix_values& m) noexcept {
    joint_pose pose{.translation = {m[12], m[13], m[14]}};
    const auto basis = split_basis(m);
    if (basis.succeeded) {
        pose.scale = basis.scales;
        pose.rotation = quaternion_from_basis(basis.basis);
    }
    return pose;
}

} // namespace khaoz::render::gltf
