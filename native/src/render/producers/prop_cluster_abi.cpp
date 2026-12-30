#include "abi/abi_guard.hpp"
#include "abi/abi_version.hpp"
#include "common/fp_scope.hpp"
#include "khaoz/khaoz_producers.h"
#include "outline_normals.hpp"
#include "prop_cluster.hpp"

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <limits>
#include <span>
#include <vector>

namespace {

using namespace khaoz::render::producers;

bool valid_input(const khaoz_producers_prop_cluster_desc& desc) noexcept {
    if (desc.placement_stride != sizeof(khaoz_producers_prop_placement) ||
        desc.mesh_stride != sizeof(khaoz_producers_prop_mesh) ||
        desc.vertex_stride != sizeof(khaoz_producers_model_vertex) || !(desc.cell >= 0.0F) ||
        (desc.placement_count != 0 && !desc.placements) || (desc.mesh_count != 0 && !desc.meshes))
        return false;
    const std::span meshes(desc.meshes, desc.mesh_count);
    const std::span placements(desc.placements, desc.placement_count);
    return std::all_of(meshes.begin(), meshes.end(),
                       [](const auto& mesh) {
                           return (mesh.vertex_count == 0 || mesh.vertices) && (mesh.index_count == 0 || mesh.indices);
                       }) &&
           std::all_of(placements.begin(), placements.end(),
                       [&](const auto& placement) { return placement.mesh < desc.mesh_count; });
}

bool valid_buffers(const khaoz_producers_prop_cluster_buffers& buffers) noexcept {
    return buffers.vertex_stride == sizeof(khaoz_producers_model_vertex) && buffers.reserved0 == 0 &&
           (buffers.vertex_capacity == 0 || (buffers.vertices && buffers.outline_normals)) &&
           (buffers.index_capacity == 0 || buffers.indices);
}

template <class T> void copy_bytes(const std::vector<T>& rows, void* into) noexcept {
    if (!rows.empty())
        std::memcpy(into, rows.data(), rows.size() * sizeof(T));
}

khaoz_status build(const khaoz::fp::FpScope& scope, const prop_cluster_input& input,
                   const khaoz_producers_prop_cluster_buffers& targets, khaoz_producers_prop_cluster_result& result) {
    constexpr auto most = static_cast<std::uint64_t>(std::numeric_limits<std::int32_t>::max());
    const auto totals = count_props(input);
    if (totals.vertices > most || totals.indices > most) {
        khaoz::abi::set_last_error("Prop cluster: the merged mesh is too large");
        return KHAOZ_ERROR_OUT_OF_MEMORY;
    }
    const auto mesh = merge_props(scope, input, totals);
    khaoz_producers_prop_cluster_result counts{};
    counts.vertex_count = static_cast<std::uint32_t>(mesh.vertices.size());
    counts.index_count = static_cast<std::uint32_t>(mesh.indices.size());
    if (counts.vertex_count > targets.vertex_capacity || counts.index_count > targets.index_capacity) {
        result = counts;
        return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
    }

    std::vector<xyz> outlines;
    if (const auto status = build_outline_normals(mesh.vertices, mesh.indices, outlines); status != KHAOZ_OK)
        return status;
    const auto last = std::max_element(mesh.indices.begin(), mesh.indices.end());
    const bool wide = last != mesh.indices.end() && *last > std::numeric_limits<std::uint16_t>::max();
    std::vector<std::uint16_t> narrow;
    if (!wide) {
        narrow.resize(mesh.indices.size());
        std::transform(mesh.indices.begin(), mesh.indices.end(), narrow.begin(),
                       [](std::uint32_t index) { return static_cast<std::uint16_t>(index); });
    }
    const auto facts = facts_of(mesh.vertices);
    counts.index_bytes = wide ? sizeof(std::uint32_t) : sizeof(std::uint16_t);
    counts.flags = facts.finite ? KHAOZ_PRODUCERS_PROP_CLUSTER_FINITE : 0U;
    counts.dropped_corners = mesh.dropped_corners;
    std::memcpy(counts.bounds_min, &facts.min, sizeof(counts.bounds_min));
    std::memcpy(counts.bounds_max, &facts.max, sizeof(counts.bounds_max));

    // Nothing below can fail, so a refusal above has written nothing.
    copy_bytes(mesh.vertices, targets.vertices);
    copy_bytes(outlines, targets.outline_normals);
    if (wide)
        copy_bytes(mesh.indices, targets.indices);
    else
        copy_bytes(narrow, targets.indices);
    result = counts;
    return KHAOZ_OK;
}

} // namespace

khaoz_status KHAOZ_CALL khaoz_producers_prop_cluster(const khaoz_producers_prop_cluster_desc* desc,
                                                     const khaoz_producers_prop_cluster_buffers* buffers,
                                                     khaoz_producers_prop_cluster_result* result) {
    if (!desc || !buffers || !result || desc->byte_size != sizeof(*desc))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (desc->abi_version != khaoz::current_abi_version())
        return KHAOZ_ERROR_UNSUPPORTED;

    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const auto settings = *desc;
        const auto targets = *buffers;
        if (!valid_input(settings) || !valid_buffers(targets))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        const prop_cluster_input input{
            {settings.placements, settings.placement_count}, {settings.meshes, settings.mesh_count}, settings.cell};
        return build(scope, input, targets, *result);
    });
}
