#include "skinned_material_sets.hpp"

#include "asset_failure.hpp"

#include <algorithm>
#include <vector>

namespace khaoz::render {

void skinned_material_sets::clear() noexcept { const auto layout = std::move(layout_); }

void skinned_material_sets::ensure_layout(const program_table& programs) {
    if (layout_.borrow().id() != 0)
        return;
    const auto reflection = programs.graphics_bindings("model.skinned");
    if (!reflection)
        throw asset_failure{KHAOZ_ERROR_UNSUPPORTED, KHAOZ_ASSETS_REASON_PROGRAM_REQUIRED,
                            "Register the default model.skinned graphics program before loading skinned meshes"};

    std::vector<gfx::layout_element> elements(skinned_material_slots.size(),
                                              {gfx::resource_kind::uniform_buffer, gfx::shader_stage::fragment});
    size_t count = 0;
    for (const auto& binding : *reflection) {
        if (binding.set != 1)
            continue;
        if (binding.binding >= elements.size() ||
            binding.kind != rigid_binding_owners.at(skinned_material_slots[binding.binding]).kind)
            throw asset_failure{KHAOZ_ERROR_UNSUPPORTED, KHAOZ_ASSETS_REASON_PROGRAM_LAYOUT,
                                "The model.skinned set one has a binding the rigid rows cannot fill"};
        elements[binding.binding] = {binding.kind, binding.stages};
        ++count;
    }
    if (count != elements.size())
        throw asset_failure{KHAOZ_ERROR_UNSUPPORTED, KHAOZ_ASSETS_REASON_PROGRAM_LAYOUT,
                            "The model.skinned set one has an incomplete binding table"};
    layout_ = gpu_.create_layout(elements);
}

gfx::owned_handle<gfx::object_kind::resource_set> skinned_material_sets::create(const program_table& programs,
                                                                                const rigid_rows& rows) {
    ensure_layout(programs);
    std::array<gfx::resource_binding, skinned_material_slots.size()> bindings{};
    std::ranges::transform(skinned_material_slots, bindings.begin(), [&](uint32_t slot) { return rows.at(slot); });
    return gpu_.create_set(layout_.borrow(), bindings);
}

} // namespace khaoz::render
