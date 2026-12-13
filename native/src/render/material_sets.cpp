#include "asset_store.hpp"

#include <algorithm>

namespace khaoz::render {

bool asset_store::material_entry::has_map() const noexcept {
    return std::ranges::any_of(maps, [](resource_token token) { return token != 0; });
}

rigid_material_set asset_store::create_material_set(const material_entry& material, gfx::sampler_handle sampler,
                                                    const rigid_binding_table& bindings) {
    rigid_material_bindings slots;
    for (std::size_t i = 0; i < material.maps.size(); ++i)
        if (material.maps[i] != 0)
            slots.maps[i] = textures_.at(material.maps[i]).image.borrow();
    slots.params = material.params.borrow();
    return rigid_.create_set(programs_, slots, sampler, bindings);
}

void asset_store::ensure_material_sets() { replace_material_bindings(rigid_.bindings()); }

void asset_store::replace_material_bindings(const rigid_binding_table& bindings) {
    const material_generations generation{asset_generation_, bindings.generation()};
    if (material_set_generation_ == generation)
        return;

    const auto sampler = sampler_or_linear(material_sampler_);
    std::vector<std::pair<material_entry*, rigid_material_set>> replacements;
    for (auto& [_, material] : materials_) {
        if (material.generation == generation)
            continue;
        replacements.emplace_back(&material, create_material_set(material, sampler, bindings));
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
