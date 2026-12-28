#include "pose_kernels.hpp"

#include <array>

namespace khaoz::render::animation {

quaternion normalize(quaternion value) noexcept {
    lanes::store(value.data(), kernels::normalize(lanes::load(value.data())));
    return value;
}

quaternion multiply(quaternion left, quaternion right) noexcept {
    quaternion result;
    lanes::store(result.data(), kernels::multiply(lanes::load(left.data()), lanes::load(right.data())));
    return result;
}

template <form Form> frame_vec3 lerp(const frame_vec3& from, const frame_vec3& to, float amount) noexcept {
    frame_vec3 result;
    lanes::store3(result.data(), lanes::lerp<Form>(lanes::load3(from.data()), lanes::load3(to.data()), amount));
    return result;
}

template <form Form> matrix product(const matrix& left, const matrix& right) noexcept {
    matrix result;
    lanes::store_matrix(
        result.data(), lanes::multiply_matrix<Form>(lanes::load_matrix(left.data()), lanes::load_matrix(right.data())));
    return result;
}

template frame_vec3 lerp<form::two_step>(const frame_vec3&, const frame_vec3&, float) noexcept;
template frame_vec3 lerp<form::fused_fast>(const frame_vec3&, const frame_vec3&, float) noexcept;
template frame_vec3 lerp<form::fused_slow>(const frame_vec3&, const frame_vec3&, float) noexcept;
template matrix product<form::two_step>(const matrix&, const matrix&) noexcept;
template matrix product<form::fused_fast>(const matrix&, const matrix&) noexcept;
template matrix product<form::fused_slow>(const matrix&, const matrix&) noexcept;

matrix to_matrix_by_products(const pose& local, bool fused) noexcept {
    const std::array<float, 9> rows = kernels::rotation_rows(lanes::load(local.rotation.data()));
    const matrix scale{local.scale[0], 0.0F, 0.0F,           0.0F, 0.0F, local.scale[1], 0.0F, 0.0F,
                       0.0F,           0.0F, local.scale[2], 0.0F, 0.0F, 0.0F,           0.0F, 1.0F};
    const matrix rotation{rows[0], rows[1], rows[2], 0.0F, rows[3], rows[4], rows[5], 0.0F,
                          rows[6], rows[7], rows[8], 0.0F, 0.0F,    0.0F,    0.0F,    1.0F};
    const matrix translation{1.0F,
                             0.0F,
                             0.0F,
                             0.0F,
                             0.0F,
                             1.0F,
                             0.0F,
                             0.0F,
                             0.0F,
                             0.0F,
                             1.0F,
                             0.0F,
                             local.translation[0],
                             local.translation[1],
                             local.translation[2],
                             1.0F};
    return frame_multiply(frame_multiply(scale, rotation, fused), translation, fused);
}

matrix to_matrix(const pose& local, bool fused) noexcept {
    matrix result;
    lanes::store_matrix(result.data(), kernels::local_matrix(local, fused));
    return result;
}

} // namespace khaoz::render::animation
