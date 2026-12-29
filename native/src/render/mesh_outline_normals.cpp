#include "outline_position_table.hpp"

#include "abi/abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "khaoz/khaoz_assets.h"

#include <algorithm>
#include <array>
#include <bit>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <limits>
#include <span>
#include <vector>

extern "C" float cr_acosf(float value);

namespace khaoz::render {
namespace {

struct xyz {
    float x;
    float y;
    float z;

    xyz operator+(xyz b) const noexcept { return {x + b.x, y + b.y, z + b.z}; }
    xyz operator-(xyz b) const noexcept { return {x - b.x, y - b.y, z - b.z}; }
    xyz operator*(float b) const noexcept { return {x * b, y * b, z * b}; }
    xyz operator/(float b) const noexcept { return {x / b, y / b, z / b}; }
};

static_assert(sizeof(xyz) == sizeof(float) * 3);

float dot(xyz a, xyz b) noexcept { return (a.x * b.x + a.y * b.y) + (a.z * b.z + 0.0F); }

xyz cross(xyz a, xyz b) noexcept { return {a.y * b.z - a.z * b.y, a.z * b.x - a.x * b.z, a.x * b.y - a.y * b.x}; }

bool normalize(xyz value, xyz& unit) noexcept {
    const float squared = dot(value, value);
    if (!std::isfinite(squared) || squared <= 1e-20F)
        return false;
    unit = value / std::sqrt(squared);
    return std::isfinite(unit.x) && std::isfinite(unit.y) && std::isfinite(unit.z);
}

bool addressable(const void* data, std::uint64_t bytes, std::size_t alignment) noexcept {
    const auto address = std::bit_cast<std::uintptr_t>(data);
    return bytes == 0 || (data != nullptr && address % alignment == 0 &&
                          bytes <= static_cast<std::uint64_t>(std::numeric_limits<std::ptrdiff_t>::max()) &&
                          bytes <= std::numeric_limits<std::uintptr_t>::max() - address);
}

bool valid(const khaoz_assets_outline_part& part) noexcept {
    return part.vertex_stride >= 2 * sizeof(xyz) && part.vertex_stride % alignof(float) == 0 &&
           part.vertex_bytes == std::uint64_t{part.vertex_count} * part.vertex_stride &&
           part.index_bytes == std::uint64_t{part.index_count} * sizeof(std::uint32_t) &&
           part.normal_bytes == std::uint64_t{part.vertex_count} * sizeof(xyz) &&
           addressable(part.vertices, part.vertex_bytes, alignof(float)) &&
           addressable(part.indices, part.index_bytes, alignof(std::uint32_t)) &&
           addressable(part.normals, part.normal_bytes, alignof(float));
}

const std::byte* vertex_at(const khaoz_assets_outline_part& part, std::uint32_t index) noexcept {
    return static_cast<const std::byte*>(part.vertices) + std::size_t{index} * part.vertex_stride;
}

xyz read_xyz(const std::byte* data) noexcept {
    xyz result{};
    std::memcpy(&result, data, sizeof(result));
    return result;
}

struct outline_group {
    outline_position key;
    xyz weighted_sum{};
    xyz source_sum{};
    xyz first_source{};
    xyz first_face{};
    bool has_source = false;
    bool has_face = false;

    void add_source(xyz source) noexcept {
        xyz unit{};
        if (!normalize(source, unit))
            return;
        source_sum = source_sum + unit;
        if (!has_source) {
            first_source = unit;
            has_source = true;
        }
    }

    void add_corner(const std::array<xyz, 2>& edges, xyz face) noexcept {
        xyz unit_a{};
        xyz unit_b{};
        if (!normalize(edges[0], unit_a) || !normalize(edges[1], unit_b))
            return;
        const float angle = cr_acosf(std::clamp(dot(unit_a, unit_b), -1.0F, 1.0F));
        if (!std::isfinite(angle) || angle <= 0.0F)
            return;
        weighted_sum = weighted_sum + face * angle;
        if (!has_face) {
            first_face = face;
            has_face = true;
        }
    }

    [[nodiscard]] xyz result() const noexcept {
        xyz unit{};
        if (normalize(weighted_sum, unit) || normalize(source_sum, unit))
            return unit;
        if (has_source)
            return first_source;
        if (has_face)
            return first_face;
        return {0, 1, 0};
    }
};

void add_faces(const khaoz_assets_outline_part& part, std::span<const std::uint32_t> mapping,
               std::vector<outline_group>& groups) noexcept {
    for (std::size_t i = 0; i + 2 < part.index_count; i += 3) {
        const auto ia = part.indices[i];
        const auto ib = part.indices[i + 1];
        const auto ic = part.indices[i + 2];
        if (ia >= part.vertex_count || ib >= part.vertex_count || ic >= part.vertex_count)
            continue;

        const auto a = read_xyz(vertex_at(part, ia));
        const auto b = read_xyz(vertex_at(part, ib));
        const auto c = read_xyz(vertex_at(part, ic));
        const auto ab = b - a;
        const auto ac = c - a;
        xyz face{};
        if (!normalize(cross(ab, ac), face))
            continue;

        groups[mapping[ia]].add_corner({ab, ac}, face);
        groups[mapping[ib]].add_corner({c - b, a - b}, face);
        groups[mapping[ic]].add_corner({a - c, b - c}, face);
    }
}

void build(std::span<const khaoz_assets_outline_part> parts, std::size_t count) {
    const fp::FpScope scope;
    outline_position_table positions(count);
    std::vector<outline_group> groups;
    groups.reserve(count);
    std::vector<std::uint32_t> mapping(count);
    std::size_t offset = 0;
    for (const auto& part : parts) {
        for (std::uint32_t i = 0; i < part.vertex_count; ++i) {
            const auto* vertex = vertex_at(part, i);
            const auto p = read_xyz(vertex);
            const outline_position key{outline_position_lane(p.x), outline_position_lane(p.y),
                                       outline_position_lane(p.z)};
            const auto next = static_cast<std::uint32_t>(groups.size());
            const auto group = positions.resolve(key, next, groups);
            if (group == next)
                groups.push_back({key});
            mapping[offset++] = group;
            groups[group].add_source(read_xyz(vertex + sizeof(xyz)));
        }
    }

    offset = 0;
    for (const auto& part : parts) {
        add_faces(part, std::span<const std::uint32_t>{mapping}.subspan(offset, part.vertex_count), groups);
        offset += part.vertex_count;
    }

    for (auto& group : groups)
        group.weighted_sum = group.result();

    offset = 0;
    for (const auto& part : parts) {
        for (std::size_t i = 0; i < part.vertex_count; ++i) {
            const auto& normal = groups[mapping[offset++]].weighted_sum;
            std::memcpy(part.normals + i * 3, &normal, sizeof(normal));
        }
    }
}

khaoz_status invalid_outline_input() noexcept {
    abi::set_last_error("Invalid outline normal descriptor or stream");
    return KHAOZ_ERROR_INVALID_ARGUMENT;
}

} // namespace
} // namespace khaoz::render

khaoz_status KHAOZ_CALL khaoz_assets_outline_normals(const khaoz_assets_outline_desc* desc) {
    using namespace khaoz::render;
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (!addressable(desc, sizeof(*desc), alignof(khaoz_assets_outline_desc)) || desc->size != sizeof(*desc) ||
            desc->version != KHAOZ_ASSETS_DESCRIPTOR_VERSION ||
            !addressable(desc->parts, std::uint64_t{desc->part_count} * sizeof(khaoz_assets_outline_part),
                         alignof(khaoz_assets_outline_part)))
            return invalid_outline_input();

        const std::span parts{desc->parts, desc->part_count};
        std::uint64_t count = 0;
        for (const auto& part : parts) {
            if (!valid(part))
                return invalid_outline_input();
            count += part.vertex_count;
        }
        if (count > std::numeric_limits<std::uint32_t>::max())
            return invalid_outline_input();
        if (count != 0)
            build(parts, static_cast<std::size_t>(count));
        return KHAOZ_OK;
    });
}
