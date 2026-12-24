#include "rigid_binding_table.hpp"

#include <algorithm>
#include <stdexcept>

namespace khaoz::render {
namespace {

gfx::resource_binding& binding_for(std::span<gfx::resource_binding> bindings, rigid_binding_owner owner,
                                   uint32_t slot) {
    const auto& definition = rigid_binding_owners.at(slot);
    if (definition.slot != slot || definition.owner != owner)
        throw std::logic_error("Only the declared owner can publish this rigid set zero binding");
    return bindings[slot];
}

} // namespace

void rigid_binding_table::publish(rigid_binding_owner owner, uint32_t slot, gfx::resource_binding resource) {
    auto& current = binding_for(shared_, owner, slot);
    if (current.resource == resource.resource && current.offset == resource.offset &&
        current.range_bytes == resource.range_bytes)
        return;
    current = resource;
    ++generation_;
}

std::vector<uint64_t> rigid_binding_table::retired_since(const rigid_binding_table& recorded) const {
    const auto named = [](const row_set& rows, uint64_t resource) {
        return std::ranges::find(rows, resource, &gfx::resource_binding::resource) != rows.end();
    };
    std::vector<uint64_t> retired;
    for (const auto& row : recorded.shared_)
        if (row.resource != 0 && !named(shared_, row.resource) && !named(kept_, row.resource))
            retired.push_back(row.resource);
    return retired;
}

auto rigid_binding_table::for_material(const rigid_material_bindings& material, gfx::sampler_handle sampler) const
    -> std::array<gfx::resource_binding, rigid_binding_owners.size()> {
    auto bindings = shared_;
    constexpr std::array textures{3U, 4U, 5U, 20U};
    constexpr std::array samplers{6U, 18U, 19U, 21U};
    for (std::size_t slot = 0; slot < material.maps.size(); ++slot) {
        const auto texture = material.maps[slot];
        if (texture.id() == 0)
            continue;
        binding_for(bindings, rigid_binding_owner::material, textures[slot]) = {texture.id()};
        binding_for(bindings, rigid_binding_owner::material, samplers[slot]) = {sampler.id()};
    }
    if (material.params.id() != 0)
        binding_for(bindings, rigid_binding_owner::material, 22) = {material.params.id(), 0, 16};
    return bindings;
}

} // namespace khaoz::render
