#include "asset_store.hpp"

namespace khaoz::render {

asset_store::set_owner asset_store::create_material_set(resource_token albedo, gfx::sampler_handle sampler) {
    const auto texture = albedo == 0 ? gfx::texture_handle{} : textures_.at(albedo).image.borrow();
    return rigid_.create_set(programs_, texture, sampler);
}

void asset_store::ensure_material_sets(uint64_t target_generation) {
    const material_generations generation{target_generation, asset_generation_, rigid_.bindings().generation()};
    if (target_generation_ == generation.targets && material_binding_generation_ == generation.bindings)
        return;

    const auto sampler = sampler_or_linear(material_sampler_);
    std::vector<std::pair<material_entry*, set_owner>> replacements;
    for (auto& [_, material] : materials_)
        if (material.generation != generation)
            replacements.emplace_back(&material, create_material_set(material.albedo, sampler));

    for (auto& [material, replacement] : replacements) {
        // The GPU recording holds sets until their last submitted reader completes.
        std::swap(material->set, replacement);
        material->generation = generation;
    }
    target_generation_ = target_generation;
    material_binding_generation_ = generation.bindings;
}

} // namespace khaoz::render
