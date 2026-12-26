#include "asset_store.hpp"

#include <algorithm>

namespace khaoz::render {

bool asset_store::material_entry::has_map() const noexcept {
    return std::ranges::any_of(maps, [](resource_token token) { return token != 0; });
}

rigid_material_bindings asset_store::material_bindings(const material_entry& material) const {
    rigid_material_bindings slots;
    for (std::size_t i = 0; i < material.maps.size(); ++i)
        if (material.maps[i] != 0)
            slots.maps[i] = textures_.at(material.maps[i]).image.borrow();
    slots.params = material.params.borrow();
    return slots;
}

asset_store::material_sets asset_store::create_material_sets(const material_entry& material,
                                                             gfx::sampler_handle sampler,
                                                             const rigid_binding_table& bindings) {
    const auto slots = material_bindings(material);
    material_sets sets{rigid_.create_set(programs_, slots, sampler, bindings), {}};
    if (material.has_skin())
        sets.skinned = skinned_sets_.create(programs_, bindings.for_material(slots, sampler));
    return sets;
}

void asset_store::ensure_material_sets() { replace_material_bindings(rigid_.bindings()); }

void asset_store::replace_material_bindings(const rigid_binding_table& bindings) {
    const material_generations generation{asset_generation_, bindings.generation()};
    if (material_set_generation_ == generation)
        return;

    const auto sampler = sampler_or_linear(material_sampler_);
    std::vector<std::pair<material_entry*, material_sets>> replacements;
    for (auto& [_, material] : materials_) {
        if (material.generation == generation)
            continue;
        replacements.emplace_back(&material, create_material_sets(material, sampler, bindings));
    }
    auto ground = ground_.rebind(bindings);

    for (auto& [material, replacement] : replacements) {
        // The GPU recording holds sets until their last submitted reader completes.
        std::swap(material->sets, replacement);
        material->generation = generation;
    }
    ground_.replace(ground);
    rigid_.bindings() = bindings;
    material_set_generation_ = generation;
}

} // namespace khaoz::render
