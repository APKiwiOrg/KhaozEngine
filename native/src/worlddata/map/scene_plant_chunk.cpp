#include "scene_plant_chunk.hpp"

#include "plant_compact_budget.hpp"
#include "plant_dependencies.hpp"
#include "plant_ledger.hpp"
#include "refusal_error.hpp"
#include "scene_plant_input.hpp"

#include "common/fp_scope.hpp"

#include <new>
#include <stdexcept>

namespace khaoz::worlddata::map {
namespace {

plant_columns take_columns(plant_batch batch) {
    plant_columns columns;
    const auto rows = batch.instances.size();
    columns.transforms.reserve(rows);
    columns.positions.reserve(rows);
    columns.ranks.reserve(rows);
    columns.model_indices.reserve(rows);
    columns.xs.reserve(rows);
    columns.zs.reserve(rows);
    columns.support_indices.reserve(rows);
    for (const auto& row : batch.instances) {
        columns.transforms.push_back(row.transform);
        columns.positions.push_back(row.position);
        columns.ranks.push_back(row.rank);
        columns.model_indices.push_back(row.model);
        columns.xs.push_back(row.x);
        columns.zs.push_back(row.z);
        columns.support_indices.push_back(row.support);
    }
    columns.models = std::move(batch.models);
    columns.supports = std::move(batch.supports);
    return columns;
}

} // namespace

bool valid_scene_plant_limits(const scene_plant_limits& limits) noexcept {
    const auto& chunk = limits.chunk;
    return chunk.candidates >= 0 && chunk.samples >= 0 && chunk.prepare_scopes >= 0 && chunk.faces >= 0 &&
           chunk.rule_candidates >= 0 && chunk.mask_candidates >= 0 && chunk.query_samples >= 0 && limits.bytes >= 0 &&
           limits.query_chunks >= 0;
}

namespace {

scene_plant_batch scan_with_view(const fp::FpScope& scope, const scene_foliage_kernel& kernel,
                                 const foliage::layer& layer, plant_chunk_request request, plant_retention& retention,
                                 plant_work& work, plant_clearance_work& clearance_work,
                                 const map_effective_view* source) {
    const auto initial_clearance = clearance_work.used();
    plant_ledger ledger(request.admission, work, request.limits);
    const auto failed = [&](plant_failure failure) {
        const auto& full = ledger.refused();
        return scene_plant_batch{failure.status,
                                 full ? std::optional(full->reason) : failure.refusal,
                                 {},
                                 work,
                                 {},
                                 full ? full : clearance_work.capacity(),
                                 clearance_work.used() - initial_clearance};
    };
    plant_chunk_view chunk({0, 0});
    chunk.layer = &layer;
    chunk.chunk = request.key;
    chunk.kernel = &kernel;
    chunk.captured = kernel.require_chunk(layer.id, request.key) == plant_status::complete;
    chunk.limits = request.limits;
    chunk.admission = request.admission;
    chunk.ledger = &ledger;
    plant_dependency_parts parts;
    chunk.dependencies = &parts;
    scene_plant_input inputs(kernel, source);
    auto rows = plant_instances(scope, chunk, {},
                                {.work = &work,
                                 .inputs = &inputs,
                                 .retention = &retention,
                                 .clip = request.clip,
                                 .clearance_work = &clearance_work});
    if (rows.status != plant_status::complete)
        return failed({rows.status, rows.refusal});
    const auto rectangle = plant_chunk_rectangle(scope, chunk);
    if (!rectangle)
        return failed(plant_status::not_representable);
    const bool off_raster = plant_known_off_raster(scope, layer, *rectangle);
    try {
        auto digest = off_raster ? plant_off_raster_digest(scope, layer, chunk.chunk)
                                 : plant_dependency_digest(scope, chunk, inputs.assets(), parts);
        if (!retention.finish(rows.instances.size()))
            return failed(plant_status::capacity_exceeded);
        return {plant_status::complete,
                {},
                take_columns(std::move(rows)),
                work,
                std::move(digest),
                {},
                clearance_work.used() - initial_clearance};
    } catch (const refusal_error& error) {
        return failed({plant_status::invalid, error.detail.reason});
    }
}

scene_plant_batch generate_with_view(const scene_foliage_kernel& kernel, std::string_view layer, foliage::coord key,
                                     scene_plant_limits limits, const map_effective_view* source) noexcept {
    plant_work work;
    try {
        const auto* captured = kernel.captured_layer(layer);
        if (captured == nullptr || !valid_scene_plant_limits(limits))
            return {plant_status::invalid};
        const fp::FpScope scope;
        const auto& description = *captured->description;
        plant_compact_budget budget(description, limits.chunk, work, limits.bytes);
        plant_clearance_work clearance_work(limits.clearance_limit);
        return scan_with_view(scope, kernel, description, {key, limits.chunk, {}, limits.admission}, budget, work,
                              clearance_work, source);
    } catch (const std::bad_alloc&) {
        return {plant_status::capacity_exceeded, refusal_reason::out_of_memory, {}, work};
    } catch (const std::length_error&) {
        return {plant_status::capacity_exceeded, {}, {}, work};
    }
}

} // namespace

scene_plant_batch scan_scene_plant_chunk(const fp::FpScope& scope, const scene_foliage_kernel& kernel,
                                         const foliage::layer& layer, plant_chunk_request request,
                                         plant_retention& retention, plant_work& work,
                                         plant_clearance_work& clearance_work) {
    return scan_with_view(scope, kernel, layer, request, retention, work, clearance_work, nullptr);
}

scene_plant_batch generate_scene_plant_chunk(const scene_foliage_kernel& kernel, std::string_view layer,
                                             foliage::coord key, scene_plant_limits limits) noexcept {
    return generate_with_view(kernel, layer, key, limits, nullptr);
}

scene_plant_batch generate_scene_plant_chunk(const scene_foliage_kernel& kernel, std::string_view layer,
                                             foliage::coord key, const map_effective_view& source,
                                             scene_plant_limits limits) noexcept {
    return generate_with_view(kernel, layer, key, limits, &source);
}

} // namespace khaoz::worlddata::map
