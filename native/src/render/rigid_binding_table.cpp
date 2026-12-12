#include "rigid_binding_table.hpp"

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

auto rigid_binding_table::for_material(gfx::texture_handle albedo, gfx::sampler_handle sampler) const
    -> std::array<gfx::resource_binding, rigid_binding_owners.size()> {
    auto bindings = shared_;
    if (albedo.id() != 0) {
        binding_for(bindings, rigid_binding_owner::material, 3) = {albedo.id()};
        binding_for(bindings, rigid_binding_owner::material, 6) = {sampler.id()};
    }
    return bindings;
}

} // namespace khaoz::render
