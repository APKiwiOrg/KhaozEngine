#pragma once

#include "foliage_patches.hpp"

#include <algorithm>
#include <cmath>
#include <cstring>
#include <iterator>
#include <vector>

namespace khaoz::render::producers::foliage_kernel {

// Math.Min, Math.Max and the vector forms of .NET order the two zeros, which std::min does not.
inline float lesser(float left, float right) noexcept {
    return right < left || (right == left && std::signbit(right)) ? right : left;
}

inline float greater(float left, float right) noexcept {
    return right > left || (right == left && std::signbit(left)) ? right : left;
}

// The order of double.CompareTo, which puts NaN first and so stays a strict order for the sort.
inline int compare(double left, double right) noexcept {
    if (left < right)
        return -1;
    if (left > right)
        return 1;
    if (left == right)
        return 0;
    if (std::isnan(left))
        return std::isnan(right) ? 0 : -1;
    return 1;
}

template <class T> int compare(T left, T right) noexcept { return left < right ? -1 : (right < left ? 1 : 0); }

struct box {
    float min[3];
    float max[3];
};

template <class Address> struct entry {
    double cell_x;
    double cell_z;
    int64_t order;
    int32_t index;
    int32_t generation;
    Address input;
    uint32_t casts;
    float rank;
    float height;
    box bounds;
};

template <class Address> int compare_patch(const entry<Address>& a, const entry<Address>& b) noexcept {
    int result = compare(a.cell_x, b.cell_x);
    if (result == 0)
        result = compare(a.cell_z, b.cell_z);
    if (result == 0)
        result = compare(a.order, b.order);
    if (result == 0)
        result = compare(a.index, b.index);
    if (result == 0)
        result = compare(a.generation, b.generation);
    if (result == 0)
        result = compare(a.casts, b.casts);
    return result;
}

template <class Address> bool draws_before(const entry<Address>& a, const entry<Address>& b) noexcept {
    int result = compare_patch(a, b);
    if (result == 0)
        result = compare(a.rank, b.rank);
    return result != 0 ? result < 0 : a.input < b.input;
}

inline uint32_t check_transform(const float (&m)[16]) noexcept {
    for (const float value : m)
        if (!std::isfinite(value))
            return KHAOZ_PRODUCERS_FOLIAGE_REASON_NOT_AFFINE;
    if (m[3] != 0.0f || m[7] != 0.0f || m[11] != 0.0f || m[15] != 1.0f)
        return KHAOZ_PRODUCERS_FOLIAGE_REASON_NOT_AFFINE;

    const double m11 = m[0], m12 = m[1], m13 = m[2];
    const double m21 = m[4], m22 = m[5], m23 = m[6];
    const double m31 = m[8], m32 = m[9], m33 = m[10];
    const double determinant =
        m11 * (m22 * m33 - m23 * m32) - m12 * (m21 * m33 - m23 * m31) + m13 * (m21 * m32 - m22 * m31);
    return determinant == 0.0 ? KHAOZ_PRODUCERS_FOLIAGE_REASON_SINGULAR : KHAOZ_PRODUCERS_FOLIAGE_REASON_NONE;
}

inline bool finite(const float (&v)[3]) noexcept {
    return std::isfinite(v[0]) && std::isfinite(v[1]) && std::isfinite(v[2]);
}

// .NET fuses the multiply and add of Vector3.Transform on processors that can and not on the others. The bounds
// cover both results, so a patch never culls an instance that either of them keeps.
inline bool transform_bounds(const khaoz_producers_foliage_mesh& mesh, const float (&m)[16], box& out) noexcept {
    bool first = true;
    for (uint32_t corner = 0; corner < 8; ++corner) {
        const float x = (corner & 1u) == 0 ? mesh.bounds_min[0] : mesh.bounds_max[0];
        const float y = (corner & 2u) == 0 ? mesh.bounds_min[1] : mesh.bounds_max[1];
        const float z = (corner & 4u) == 0 ? mesh.bounds_min[2] : mesh.bounds_max[2];
        for (int axis = 0; axis < 3; ++axis) {
            const float along_x = x * m[axis];
            const float plain = ((along_x + y * m[4 + axis]) + z * m[8 + axis]) + m[12 + axis];
            const float fused = std::fma(z, m[8 + axis], std::fma(y, m[4 + axis], along_x)) + m[12 + axis];
            if (!std::isfinite(plain) || !std::isfinite(fused))
                return false;
            const float low = lesser(plain, fused), high = greater(plain, fused);
            out.min[axis] = first ? low : lesser(out.min[axis], low);
            out.max[axis] = first ? high : greater(out.max[axis], high);
        }
        first = false;
    }
    return true;
}

// The centre and radius that the managed bounds derive from these corners have to be finite too.
inline bool finite_sphere(const box& bounds) noexcept {
    const float dx = bounds.max[0] - bounds.min[0];
    const float dy = bounds.max[1] - bounds.min[1];
    const float dz = bounds.max[2] - bounds.min[2];
    const float centre[3]{(bounds.min[0] + bounds.max[0]) * 0.5f, (bounds.min[1] + bounds.max[1]) * 0.5f,
                          (bounds.min[2] + bounds.max[2]) * 0.5f};
    return finite(centre) && std::isfinite(std::sqrt(dx * dx + dy * dy + dz * dz) * 0.5f);
}

template <class Source, class Address>
uint32_t read_instance(const Source& input, Address at, std::vector<entry<Address>>& entries) {
    const auto& instance = input.instance(at);
    const float rank = instance.rank;
    if (!std::isfinite(rank) || rank < 0.0f || rank >= 1.0f)
        return KHAOZ_PRODUCERS_FOLIAGE_REASON_RANK;
    const auto& m = instance.transform;
    if (const auto reason = check_transform(m); reason != KHAOZ_PRODUCERS_FOLIAGE_REASON_NONE)
        return reason;

    const auto& mesh = input.meshes[instance.mesh];
    if (mesh.state == KHAOZ_PRODUCERS_FOLIAGE_MESH_UNUSABLE)
        return KHAOZ_PRODUCERS_FOLIAGE_REASON_MESH_UNUSABLE;
    if (mesh.state == KHAOZ_PRODUCERS_FOLIAGE_MESH_ABSENT)
        return KHAOZ_PRODUCERS_FOLIAGE_REASON_NONE;
    if (!finite(mesh.bounds_min) || !finite(mesh.bounds_max) || mesh.bounds_min[0] > mesh.bounds_max[0] ||
        mesh.bounds_min[1] > mesh.bounds_max[1] || mesh.bounds_min[2] > mesh.bounds_max[2])
        return KHAOZ_PRODUCERS_FOLIAGE_REASON_MESH_BOUNDS;

    entry<Address> item{};
    if (!transform_bounds(mesh, m, item.bounds))
        return KHAOZ_PRODUCERS_FOLIAGE_REASON_WORLD_BOUNDS;
    const double up_x = m[4], up_y = m[5], up_z = m[6];
    const double up = std::sqrt(up_x * up_x + up_y * up_y + up_z * up_z);
    item.height = static_cast<float>((static_cast<double>(mesh.bounds_max[1]) - mesh.bounds_min[1]) * up);
    if (!std::isfinite(item.height) || !finite_sphere(item.bounds))
        return KHAOZ_PRODUCERS_FOLIAGE_REASON_WORLD_HEIGHT;

    // Double division keeps tiny cells and large finite coordinates away from integer overflow.
    const auto [x, z] = input.root(at, instance);
    item.cell_x = std::floor(x / input.patch_size);
    item.cell_z = std::floor(z / input.patch_size);
    item.order = mesh.order;
    item.index = mesh.index;
    item.generation = mesh.generation;
    item.input = at;
    item.casts = instance.casts_shadows;
    item.rank = rank;
    entries.push_back(item);
    return KHAOZ_PRODUCERS_FOLIAGE_REASON_NONE;
}

template <class Source, class Address>
khaoz_producers_foliage_patch patch_of(const Source& input, const std::vector<entry<Address>>& entries, size_t start,
                                       size_t end) noexcept {
    constexpr float blade[4]{1.0f, 0.65f, 1.0f, 0.0f};
    const auto& first = entries[start];
    khaoz_producers_foliage_patch patch{};
    patch.mesh = input.instance(first.input).mesh;
    patch.first_instance = static_cast<uint32_t>(start);
    patch.instance_count = static_cast<uint32_t>(end - start);
    patch.flags = first.casts ? uint32_t{KHAOZ_PRODUCERS_FOLIAGE_PATCH_CASTS_SHADOWS} : 0u;
    patch.max_height = first.height;
    for (int axis = 0; axis < 3; ++axis) {
        patch.bounds_min[axis] = first.bounds.min[axis];
        patch.bounds_max[axis] = first.bounds.max[axis];
    }
    const auto& root = input.instance(first.input).transform;
    patch.root_min[0] = patch.root_max[0] = root[12];
    patch.root_min[1] = patch.root_max[1] = root[14];

    for (size_t at = start; at < end; ++at) {
        const auto& item = entries[at];
        const auto& instance = input.instance(item.input);
        for (int axis = 0; axis < 3; ++axis) {
            patch.bounds_min[axis] = lesser(patch.bounds_min[axis], item.bounds.min[axis]);
            patch.bounds_max[axis] = greater(patch.bounds_max[axis], item.bounds.max[axis]);
        }
        for (int axis = 0; axis < 2; ++axis) {
            const float value = instance.transform[axis == 0 ? 12 : 14];
            patch.root_min[axis] = lesser(patch.root_min[axis], value);
            patch.root_max[axis] = greater(patch.root_max[axis], value);
        }
        patch.max_height = greater(patch.max_height, item.height);
        patch.lean_height = greater(patch.lean_height, instance.motion[1] * item.height);
        patch.shiver_height = greater(patch.shiver_height, instance.motion[3] * item.height);
        patch.wind_scale_height = greater(patch.wind_scale_height, instance.motion[2] * item.height);
        if (!std::equal(std::begin(blade), std::end(blade), std::begin(instance.motion)))
            patch.flags |= uint32_t{KHAOZ_PRODUCERS_FOLIAGE_PATCH_CUSTOM_MOTION};
    }
    return patch;
}

template <class Address> struct refusal {
    uint32_t reason{};
    Address input{};
};

template <class Source, class Address>
refusal<Address> lay_out_foliage(const fp::FpScope&, const Source& input, uint32_t capacity,
                                 std::vector<Address>& order, std::vector<khaoz_producers_foliage_patch>& patches,
                                 bool exact_patch_capacity = false) {
    std::vector<entry<Address>> entries;
    entries.reserve(capacity);
    const auto refused = input.walk([&](Address at) { return read_instance(input, at, entries); });
    if (refused.reason != KHAOZ_PRODUCERS_FOLIAGE_REASON_NONE)
        return refused;

    // The input index ends every tie, so the order is total and an unstable sort keeps equal ranks in place.
    std::sort(entries.begin(), entries.end(), draws_before<Address>);

    if (exact_patch_capacity && !entries.empty()) {
        size_t patch_count = 1;
        for (size_t at = 1; at < entries.size(); ++at)
            if (compare_patch(entries[at - 1], entries[at]) != 0)
                ++patch_count;
        patches.reserve(patch_count);
    }
    order.reserve(entries.size());
    for (size_t start = 0; start < entries.size();) {
        size_t end = start;
        do
            order.push_back(entries[end++].input);
        while (end < entries.size() && compare_patch(entries[end], entries[start]) == 0);
        patches.push_back(patch_of(input, entries, start, end));
        start = end;
    }
    return {};
}

template <class Source, class Address>
void pack_foliage(const fp::FpScope&, const Source& input, std::span<const Address> order,
                  khaoz_producers_foliage_packed* packed) noexcept {
    for (size_t slot = 0; slot < order.size(); ++slot) {
        const auto& instance = input.instance(order[slot]);
        const auto& mesh = input.meshes[instance.mesh];
        const float height = mesh.bounds_max[1] - mesh.bounds_min[1];
        auto& out = packed[slot];
        std::memcpy(out.model, instance.transform, sizeof(out.model));
        out.parameters[0] = instance.rank;
        out.parameters[1] = mesh.bounds_min[1];
        out.parameters[2] = height > 0.00001f ? 1.0f / height : 0.0f;
        out.parameters[3] = mesh.alpha_cutoff;
        std::memcpy(out.motion, instance.motion, sizeof(out.motion));
    }
}

} // namespace khaoz::render::producers::foliage_kernel
