#include "scene_plant_chunk.hpp"

#include "plant_compact_budget.hpp"
#include "plant_dependencies.hpp"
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

scene_plant_batch generate_scene_plant_chunk(const scene_foliage_kernel& kernel, std::string_view layer,
                                              foliage::coord key, scene_plant_limits limits) noexcept {
    plant_work work;
    const auto failed = [&](plant_failure failure) {
        return scene_plant_batch{failure.status, failure.refusal, {}, work, {}};
    };
    try {
        const fp::FpScope scope;
        const auto* captured = kernel.captured_layer(layer);
        if (captured == nullptr)
            return failed(plant_status::invalid);
        const auto& description = *captured->description;
        plant_chunk_view chunk({0, 0});
        chunk.layer = &description;
        chunk.chunk = key;
        chunk.kernel = &kernel;
        chunk.captured = kernel.require_chunk(layer, key) == plant_status::complete;
        chunk.limits = limits.chunk;
        plant_dependency_parts parts;
        chunk.dependencies = &parts;
        scene_plant_input inputs(kernel);
        plant_compact_budget budget(description, limits.chunk, work, limits.bytes);
        auto rows = plant_instances(scope, chunk, {}, {.work = &work, .inputs = &inputs, .retention = &budget});
        if (rows.status != plant_status::complete)
            return failed({rows.status, rows.refusal});
        const auto rectangle = plant_chunk_rectangle(scope, chunk);
        const bool off_raster = plant_known_off_raster(scope, description, *rectangle);
        auto digest = plant_dependency_digest(scope, chunk, inputs.assets(), parts, off_raster);
        if (!budget.finish(rows.instances.size()))
            return failed(plant_status::capacity_exceeded);
        return {plant_status::complete, {}, take_columns(std::move(rows)), work, std::move(digest)};
    } catch (const std::bad_alloc&) {
        return failed(plant_allocation_failure());
    } catch (const std::length_error&) {
        return failed(plant_status::capacity_exceeded);
    }
}

} // namespace khaoz::worlddata::map
