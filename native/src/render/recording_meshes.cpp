#include "recording_meshes.hpp"

#include "asset_store.hpp"
#include "rigid_run_draws.hpp"

#include <algorithm>
#include <span>

namespace khaoz::render {
namespace {

bool has_caster(const packed_rigid_instances& rigid, const rigid_run& run) {
    return !rigid.shadow_sources.empty() &&
           std::ranges::any_of(std::span{rigid.shadow_sources}.subspan(run.start, run.count),
                               &rigid_shadow_source::casts);
}

} // namespace

recording_meshes::recording_meshes(std::span<const recording_mesh> meshes) {
    runs_.reserve(meshes.size());
    for (const auto& mesh : meshes)
        runs_.push_back({mesh});
}

void recording_meshes::resolve(const packed_rigid_instances& rigid, const asset_store& assets) {
    runs_.clear();
    runs_.resize(rigid.runs.size());
    visible_models_.clear();
    // Packing emits one run per caller key. Its index follows the mesh into the cascade and point-shadow spans.
    for (std::size_t index = 0; const auto& run : rigid.runs) {
        const auto number = index++;
        auto& entry = runs_[number];
        if (run.count == 0)
            continue;
        const bool visible = in_main_pass(rigid, run);
        if (!visible && !has_caster(rigid, run))
            continue;
        const auto* name = assets.packet_mesh_name(run.mesh_key);
        if (name == nullptr)
            continue;
        const auto found = assets.meshes_.find(name->token);
        if (found == assets.meshes_.end())
            continue;
        const auto& mesh = found->second;
        entry.mesh = {.vertices = mesh.vertices.borrow(),
                      .outline_normals = mesh.outline_normals.borrow(),
                      .indices = mesh.indices.borrow(),
                      .index_count = mesh.index_count,
                      .index_format = mesh.index_format,
                      .shadow_bounds = mesh.shadow_bounds,
                      .water_domain = {mesh.water_domain.borrow().id(), 0, mesh.water_domain_bytes},
                      .ground_program = mesh.program,
                      .opaque_foliage = mesh.opaque_foliage};
        if (mesh.program == KHAOZ_ASSETS_PROGRAM_MODEL) {
            const auto& material = assets.materials_.at(mesh.material);
            entry.mesh.alpha_cutoff = material.alpha_cutoff;
            entry.mesh.albedo = assets.albedo_of(material);
            entry.draw_set = &material.sets.rigid.handle;
            if (visible)
                visible_models_.push_back(number);
        } else {
            entry.draw_set =
                assets.ground_.surface_binding({mesh.material, mesh.program}, entry.mesh.ground_material_key);
        }
    }
}

void recording_mesh_bindings::resolve(const recording_meshes& meshes) {
    sets_.resize(meshes.runs_.size());
    // The owners keep their addresses when the store swaps in material sets for the new shared rows.
    std::ranges::transform(meshes.runs_, sets_.begin(), [](const auto& entry) {
        return entry.draw_set != nullptr ? entry.draw_set->borrow() : gfx::set_handle{};
    });
}

} // namespace khaoz::render
