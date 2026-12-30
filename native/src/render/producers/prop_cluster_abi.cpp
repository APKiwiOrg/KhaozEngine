#include "abi/abi_guard.hpp"
#include "abi/abi_version.hpp"
#include "common/fp_scope.hpp"
#include "khaoz/khaoz_producers.h"
#include "outline_normals.hpp"
#include "producer_results.hpp"
#include "prop_cluster.hpp"

#include <algorithm>
#include <cstdint>
#include <cstring>
#include <limits>
#include <memory>
#include <span>
#include <utility>
#include <vector>

namespace {

using namespace khaoz::render::producers;

struct cluster_rows final : producer_result {
    std::vector<model_vertex> vertices;
    std::vector<xyz> outline_normals;
    /// The indices are in one of the two.
    std::vector<std::uint16_t> narrow;
    std::vector<std::uint32_t> wide;
};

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

khaoz_status build(const khaoz::fp::FpScope& scope, const prop_cluster_input& input,
                   khaoz_producers_prop_cluster_result& result) {
    constexpr auto most = static_cast<std::uint64_t>(std::numeric_limits<std::int32_t>::max());
    const auto totals = count_props(input);
    if (totals.vertices > most || totals.indices > most) {
        khaoz::abi::set_last_error("Prop cluster: the merged mesh is too large");
        return KHAOZ_ERROR_OUT_OF_MEMORY;
    }
    auto mesh = merge_props(scope, input, totals);
    const auto rows = std::make_shared<cluster_rows>();
    if (const auto status = build_outline_normals(mesh.vertices, mesh.indices, rows->outline_normals);
        status != KHAOZ_OK)
        return status;
    const auto facts = facts_of(mesh.vertices);
    rows->vertices = std::move(mesh.vertices);

    khaoz_producers_prop_cluster_result made{};
    made.index_count = static_cast<std::uint32_t>(mesh.indices.size());
    const auto last = std::max_element(mesh.indices.begin(), mesh.indices.end());
    if (last != mesh.indices.end() && *last > std::numeric_limits<std::uint16_t>::max()) {
        rows->wide = std::move(mesh.indices);
        made.indices = rows_of<std::uint32_t>(rows->wide);
        made.index_bytes = sizeof(std::uint32_t);
    } else {
        rows->narrow.resize(mesh.indices.size());
        std::transform(mesh.indices.begin(), mesh.indices.end(), rows->narrow.begin(),
                       [](std::uint32_t index) { return static_cast<std::uint16_t>(index); });
        made.indices = rows_of<std::uint16_t>(rows->narrow);
        made.index_bytes = sizeof(std::uint16_t);
    }
    made.vertices = rows_of<khaoz_producers_model_vertex>(rows->vertices);
    made.outline_normals = rows_of<float>(rows->outline_normals);
    made.vertex_count = static_cast<std::uint32_t>(rows->vertices.size());
    made.flags = facts.finite ? KHAOZ_PRODUCERS_PROP_CLUSTER_FINITE : 0U;
    made.dropped_corners = mesh.dropped_corners;
    std::memcpy(made.bounds_min, &facts.min, sizeof(made.bounds_min));
    std::memcpy(made.bounds_max, &facts.max, sizeof(made.bounds_max));
    if (const auto status = keep_result(rows, made.token); status != KHAOZ_OK)
        return status;
    result = made;
    return KHAOZ_OK;
}

} // namespace

khaoz_status KHAOZ_CALL khaoz_producers_prop_cluster(const khaoz_producers_prop_cluster_desc* desc,
                                                     khaoz_producers_prop_cluster_result* result) {
    if (!desc || !result || desc->byte_size != sizeof(*desc))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (desc->abi_version != khaoz::current_abi_version())
        return KHAOZ_ERROR_UNSUPPORTED;

    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const auto settings = *desc;
        if (!valid_input(settings))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        const prop_cluster_input input{
            {settings.placements, settings.placement_count}, {settings.meshes, settings.mesh_count}, settings.cell};
        return build(scope, input, *result);
    });
}
