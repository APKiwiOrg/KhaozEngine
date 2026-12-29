#include "skinned_geometry.hpp"

#include "common/fp_scope.hpp"
#include "common/matrix_inverse.hpp"
#include "coverage_source.hpp"
#include "document.hpp"
#include "finite.hpp"
#include "geometry_streams.hpp"
#include "refusal.hpp"
#include "render/frame_math.hpp"
#include "skeleton.hpp"
#include "skinned_plan.hpp"
#include "tables.hpp"
#include "tangent_directions.hpp"
#include "work.hpp"
#include "world_matrices.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <optional>
#include <span>
#include <stdexcept>
#include <utility>
#include <vector>

namespace khaoz::render::gltf {
namespace {

frame_vec4 normalized_weights(frame_vec4 weights) noexcept {
    const float total = ((weights[0] + weights[1]) + weights[2]) + weights[3];
    if (total < 1e-8F)
        return {};
    for (auto& weight : weights)
        weight /= total;
    return weights;
}

std::int32_t managed_int(float value) noexcept {
    if (std::isnan(value))
        return 0;
    constexpr auto low = std::numeric_limits<std::int32_t>::min();
    constexpr auto high = std::numeric_limits<std::int32_t>::max();
    if (value <= static_cast<float>(low))
        return low;
    if (value >= static_cast<float>(high))
        return high;
    return static_cast<std::int32_t>(value);
}

void validate_joints(const skinned_part& part, std::uint32_t part_index, skin_index skin, std::uint32_t count) {
    for (std::uint32_t vertex = 0; vertex < part.vertices.size(); ++vertex) {
        const auto joints = part.vertices[vertex].joints;
        if (std::ranges::any_of(joints, [count](float joint) {
                const auto index = managed_int(joint);
                return index < 0 || static_cast<std::uint32_t>(index) >= count;
            })) {
            throw refused({refusal_reason::skin_joint_index, gltf_table::skins, skin.get(), vertex, count},
                          joint_influence{joints, part_index, vertex});
        }
    }
}

void append_indices(std::vector<std::uint32_t>& output, const skinned_use& use, const triangle_stream& triangles,
                    work_count& work) {
    work.visit_primitive(triangles.triangle_count);
    for_triangles(triangles, [&](const std::array<std::uint32_t, 3>& triangle) {
        for (const auto vertex : triangle)
            output.push_back(use.base_vertex + vertex);
    });
}

template <class Observe>
bool append_vertices(skinned_part& part, const skinned_use& use, const loaded_document& document,
                     geometry_streams& streams, std::span<const frame_vec4> base_colors, work_count& work,
                     const Observe& observe) {
    const auto& primitive = use.primitive;
    const auto color = base_color(document.tables, primitive.material, base_colors);
    const auto stream = bind_primitive(primitive, streams, {gltf_table::primitives, use.ordinal}, color);
    const auto joints = streams.bind(use.attributes.joints);
    const auto weights = streams.bind(use.attributes.weights);
    for (std::uint32_t vertex = 0; vertex < use.vertices; ++vertex) {
        const auto corner = stream.untransformed(vertex);
        const auto& value = corner.value;
        const auto joint = joints.vector_at(vertex);
        const auto weight = weights.vector_at(vertex);
        const auto normalized = normalized_weights(weight);
        if (!finite(normalized))
            refuse(refusal_reason::arithmetic_overflow, {gltf_table::primitives, use.ordinal}, vertex);
        observe(joint, weight);
        part.vertices.push_back({value.position, corner.has_normal ? value.normal : frame_vec3{0, 1, 0}, value.color,
                                 value.uv, joint, normalized, value.tangent});
    }
    append_indices(part.indices, use, stream.triangles, work);
    return stream.tangent.shape != nullptr;
}

bool append_source(skinned_part& part, const skinned_use& use, const loaded_document& document,
                   geometry_streams& streams, std::span<const frame_vec4> base_colors, work_count& work,
                   coverage_source& record) {
    const auto first_triangle = static_cast<std::uint32_t>(part.indices.size() / 3);
    const auto tangent =
        append_vertices(part, use, document, streams, base_colors, work,
                        [&](auto joints, auto weights) { record.skin_influences.push_back({joints, weights}); });
    const auto triangles = static_cast<std::uint32_t>(part.indices.size() / 3) - first_triangle;
    record.uses.push_back(
        {use.mesh, use.primitive_in_mesh, -1, use.part, use.base_vertex, use.vertices, first_triangle, triangles});
    if (record.occurrences.empty() || record.occurrences.back().mesh != use.mesh)
        record.occurrences.push_back({use.mesh, -1, identity_matrix});
    return tangent;
}

void finish_tangents(skinned_part& part, const skinned_plan& plan, const skinned_part_plan& part_plan,
                     std::span<const std::uint8_t> source_tangents) {
    std::vector<tangent_directions> sums(part.vertices.size());
    for (std::size_t corner = 0; corner < part.indices.size(); corner += 3) {
        const auto ia = part.indices[corner], ib = part.indices[corner + 1], ic = part.indices[corner + 2];
        const auto& a = part.vertices[ia];
        const auto& b = part.vertices[ib];
        const auto& c = part.vertices[ic];
        const auto face = face_directions({a.position, b.position, c.position}, {a.uv, b.uv, c.uv});
        sums[ia].add(face);
        sums[ib].add(face);
        sums[ic].add(face);
    }

    for (const auto index : part_plan.uses) {
        const auto& use = plan.uses[index];
        for (auto vertex = use.base_vertex; vertex < use.base_vertex + use.vertices; ++vertex) {
            auto& value = part.vertices[vertex];
            const float length = dot(value.normal, value.normal);
            const auto normal = length > 1e-12F ? value.normal / std::sqrt(length) : frame_vec3{0, 1, 0};
            value.tangent = resolve_tangent(normal, sums[vertex],
                                            source_tangents[index] ? std::optional{value.tangent} : std::nullopt);
            if (!finite(value.tangent))
                refuse(refusal_reason::arithmetic_overflow, {gltf_table::primitives, use.ordinal},
                       vertex - use.base_vertex);
        }
    }
}

skinned_parts decode_skinned(const loaded_document& document, fp::runtime_math math, work_count& work,
                             std::span<const frame_vec4> base_colors, bool split_material, coverage_source* source) {
    if (!base_colors.empty() && base_colors.size() != document.tables.materials.size())
        throw std::invalid_argument("Base colours must cover the material table");

    const auto plan = plan_skinned(document, work, split_material, true);
    if (plan.uses.empty())
        refuse(refusal_reason::no_skinned_mesh, {});
    if (source)
        verify_coverage_skin(document.tables, plan);
    const auto skin = choose_skin(document.tables, plan.uses.front().mesh);
    const auto joint_count = static_cast<std::uint32_t>(document.tables.skins[skin.get()].joints.size());
    constexpr std::uint32_t joint_limit = 128;
    if (joint_count > joint_limit)
        refuse(refusal_reason::skin_joint_limit, {gltf_table::skins, skin.get()}, joint_count, joint_limit);

    const fp::FpScope scope;
    geometry_streams streams(document.content.accessors, work);
    std::vector<skinned_part> parts;
    parts.reserve(plan.parts.size());
    for (const auto& size : plan.parts) {
        auto& part = parts.emplace_back(skinned_part{size.material, {}, {}});
        part.vertices.reserve(size.vertices);
        part.indices.reserve(size.corners);
    }
    std::vector<std::uint8_t> source_tangents;
    source_tangents.reserve(plan.uses.size());
    coverage_source record;
    if (source) {
        record.skin_influences.reserve(plan.budget.vertices);
        record.uses.reserve(plan.uses.size());
        record.materials.reserve(plan.parts.size());
        for (const auto& part : plan.parts)
            record.materials.push_back(source_material(document.tables, part.material));
    }

    for (const auto& use : plan.uses) {
        auto& part = parts[use.part];
        const auto tangent = source
                                 ? append_source(part, use, document, streams, base_colors, work, record)
                                 : append_vertices(part, use, document, streams, base_colors, work, [](auto, auto) {});
        source_tangents.push_back(tangent);
    }
    for (std::uint32_t part = 0; part < parts.size(); ++part) {
        validate_joints(parts[part], part, skin, joint_count);
        finish_tangents(parts[part], plan, plan.parts[part], source_tangents);
    }
    auto rig = load_skin_rig(scope, document, skin, math, work);
    if (source)
        *source = std::move(record);
    return {std::move(parts), std::move(rig)};
}

} // namespace

skinned_mesh load_skinned(const loaded_document& document, fp::runtime_math math, work_count& work,
                          std::span<const frame_vec4> base_colors) {
    auto result = decode_skinned(document, math, work, base_colors, false, nullptr);
    return {std::move(result.parts.front()), std::move(result.rig)};
}

skinned_parts load_skinned_part_geometry(const loaded_document& document, fp::runtime_math math, work_count& work,
                                         std::span<const frame_vec4> base_colors, coverage_source* source) {
    return decode_skinned(document, math, work, base_colors, true, source);
}

std::vector<std::vector<std::uint32_t>> load_skinned_part_indices(const loaded_document& document, work_count& work) {
    const auto plan = plan_skinned(document, work, true, false);
    geometry_streams streams(document.content.accessors, work);
    std::vector<std::vector<std::uint32_t>> indices(plan.parts.size());
    for (std::size_t part = 0; part < plan.parts.size(); ++part)
        indices[part].reserve(plan.parts[part].corners);
    for (const auto& use : plan.uses)
        append_indices(indices[use.part], use,
                       bind_triangles(use.primitive, streams, use.vertices, {gltf_table::primitives, use.ordinal}),
                       work);
    return indices;
}

} // namespace khaoz::render::gltf
