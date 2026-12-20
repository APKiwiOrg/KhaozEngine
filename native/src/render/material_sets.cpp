#include "asset_store.hpp"

namespace khaoz::render {

asset_store::set_owner asset_store::create_material_set(resource_token albedo, gfx::sampler_handle sampler) {
    const auto texture = albedo == 0 ? gfx::texture_handle{} : textures_.at(albedo).image.borrow();
    return rigid_.create_set(programs_, texture, sampler);
}

void asset_store::ensure_material_sets() { replace_material_bindings(rigid_.bindings()); }

void asset_store::replace_material_bindings(const rigid_binding_table& bindings) {
    const material_generations generation{asset_generation_, bindings.generation()};
    if (material_set_generation_ == generation)
        return;

    const auto sampler = sampler_or_linear(material_sampler_);
    std::vector<std::pair<material_entry*, set_owner>> replacements;
    for (auto& [_, material] : materials_) {
        if (material.generation == generation)
            continue;
        const auto texture =
            material.albedo == 0 ? gfx::texture_handle{} : textures_.at(material.albedo).image.borrow();
        replacements.emplace_back(&material, rigid_.create_set(programs_, texture, sampler, bindings));
    }

    for (auto& [material, replacement] : replacements) {
        // The GPU recording holds sets until their last submitted reader completes.
        std::swap(material->set, replacement);
        material->generation = generation;
    }
    rigid_.bindings() = bindings;
    material_set_generation_ = generation;
}

} // namespace khaoz::render
