#include "ground_materials.hpp"

#include "asset_checks.hpp"
#include "gfx/readback.hpp"

#include <algorithm>
#include <cstring>
#include <string_view>
#include <utility>

namespace khaoz::render {
namespace {

using enum gfx::resource_kind;

// Set 1 of the ground programs: the params, one array or two, their sampler, then the shadow rows of the rigid set.
constexpr std::array tile_kinds{uniform_buffer, sampled_texture, sampler,        sampled_texture,
                                sampler,        sampled_texture, sampled_texture};
constexpr std::array relief_kinds{uniform_buffer,  sampled_texture, sampled_texture, sampler,
                                  sampled_texture, sampler,         sampled_texture, sampled_texture};

struct ground_layout {
    std::string_view program;
    std::span<const gfx::resource_kind> kinds;
};

constexpr std::array ground_layouts{ground_layout{"ground.tile", tile_kinds},
                                    ground_layout{"ground.relief", relief_kinds}};

ground_material_store::shadow_rows shadow_rows_of(const rigid_binding_table& bindings) {
    ground_material_store::shadow_rows rows{};
    std::ranges::transform(ground_material_store::shadow_slots, rows.begin(),
                           [&](uint32_t slot) { return bindings.shared(slot); });
    return rows;
}

} // namespace

gfx::layout_handle ground_material_store::layout(bool relief) {
    auto& owner = layouts_.at(relief ? 1 : 0);
    if (owner.borrow().id() != 0)
        return owner.borrow();
    const auto& expected = ground_layouts.at(relief ? 1 : 0);
    const auto reflection = programs_.graphics_bindings(expected.program);
    if (!reflection)
        throw asset_failure{KHAOZ_ERROR_UNSUPPORTED, KHAOZ_ASSETS_REASON_PROGRAM_REQUIRED,
                            "Register the ground programs before creating a ground material"};
    std::vector<gfx::layout_element> elements(expected.kinds.size(), {uniform_buffer, gfx::shader_stage::fragment});
    size_t count = 0;
    for (const auto& binding : *reflection) {
        if (binding.set != 1)
            continue;
        if (binding.binding >= elements.size() || binding.kind != expected.kinds[binding.binding])
            throw asset_failure{KHAOZ_ERROR_UNSUPPORTED, KHAOZ_ASSETS_REASON_PROGRAM_LAYOUT,
                                "Set one of a ground program has a binding its material cannot fill"};
        elements[binding.binding] = {binding.kind, binding.stages};
        ++count;
    }
    if (count != elements.size())
        throw asset_failure{KHAOZ_ERROR_UNSUPPORTED, KHAOZ_ASSETS_REASON_PROGRAM_LAYOUT,
                            "Set one of a ground program has an incomplete binding table"};
    owner = gpu_.create_layout(elements);
    return owner.borrow();
}

gfx::sampler_handle ground_material_store::sampler(const khaoz_assets_ground_material_desc& desc) {
    using enum gfx::sampler_address;
    const sampling wanted{desc.sampler_filter, desc.max_anisotropy, desc.mip_lod_bias};
    if (const auto held = samplers_.find(wanted); held != samplers_.end())
        return held->second.borrow();
    auto created = gpu_.create_sampler({static_cast<gfx::sampler_filter>(desc.sampler_filter), wrap, wrap, wrap,
                                        desc.max_anisotropy, desc.mip_lod_bias});
    return samplers_.emplace(wanted, std::move(created)).first->second.borrow();
}

ground_material_store::set_owner ground_material_store::create_set(const entry& material, const shadow_rows& rows,
                                                                   bool relief) {
    std::vector<gfx::resource_binding> bindings{{material.params.borrow().id(), 0, material.params_bytes},
                                                {arrays_.image(material.arrays[0]).id()}};
    bindings.reserve(relief_kinds.size());
    if (relief)
        bindings.push_back({arrays_.image(material.arrays[1]).id()});
    bindings.push_back({material.sampler.id()});
    bindings.insert(bindings.end(), rows.begin(), rows.end());
    return gpu_.create_set(layout(relief), bindings);
}

ground_material_store::material_sets ground_material_store::create_sets(const entry& material,
                                                                        const shadow_rows& rows) {
    material_sets sets{create_set(material, rows, false), {}};
    if (material.arrays[1] != 0)
        sets.relief = create_set(material, rows, true);
    return sets;
}

resource_token ground_material_store::create(const khaoz_assets_ground_material_desc& desc,
                                             const rigid_binding_table& bindings) {
    require_field(desc.caller_key != 0, KHAOZ_ASSETS_CALLER_KEY, 1, desc.caller_key);
    const auto layers = arrays_.layer_count(desc.albedo);
    require_field(layers <= KHAOZ_ASSETS_GROUND_MAX_LAYERS, KHAOZ_ASSETS_LAYER_COUNT, KHAOZ_ASSETS_GROUND_MAX_LAYERS,
                  layers);
    // Not every layer has a surface.
    if (desc.surface != 0) {
        const auto surfaces = arrays_.layer_count(desc.surface);
        require_field(surfaces <= layers, KHAOZ_ASSETS_LAYER_COUNT, layers, surfaces);
    }
    require_stream(desc.params, desc.params_bytes,
                   desc.surface == 0 ? KHAOZ_ASSETS_GROUND_TILE_PARAMS_BYTES : KHAOZ_ASSETS_GROUND_RELIEF_PARAMS_BYTES,
                   KHAOZ_ASSETS_PARAMS, KHAOZ_ASSETS_PARAMS_BYTES);
    require_field(desc.sampler_filter <= KHAOZ_GPU_FILTER_ANISOTROPIC, KHAOZ_ASSETS_SAMPLER_FILTER,
                  KHAOZ_GPU_FILTER_ANISOTROPIC, desc.sampler_filter);

    const auto token = next_asset_token(KHAOZ_ASSETS_GROUND_MATERIAL);
    const auto [name, inserted] = names_.try_emplace(desc.caller_key, token);
    if (!inserted)
        throw asset_failure{KHAOZ_ERROR_INVALID_ARGUMENT,
                            KHAOZ_ASSETS_REASON_DUPLICATE_KEY,
                            "The caller key already names a live ground material",
                            {0, desc.caller_key}};
    try {
        entry material;
        material.caller_key = desc.caller_key;
        material.arrays = {desc.albedo, desc.surface};
        material.rows = shadow_rows_of(bindings);
        material.params_bytes = desc.params_bytes;
        material.params = gpu_.create_buffer(desc.params_bytes, gfx::buffer_usage::uniform);
        gpu_.upload_buffer(material.params.borrow(), 0, byte_span(desc.params, desc.params_bytes));
        material.sampler = sampler(desc);
        material.sets = create_sets(material, material.rows);
        materials_.emplace(token, std::move(material));
    } catch (...) {
        names_.erase(name);
        throw;
    }
    for (const auto array : {desc.albedo, desc.surface})
        if (array != 0)
            arrays_.retain(array);
    return token;
}

void ground_material_store::forget_name(const entry& material, resource_token token) {
    const auto name = names_.find(material.caller_key);
    if (name != names_.end() && name->second == token)
        names_.erase(name);
}

void ground_material_store::unpublish(resource_token token) {
    auto& material = require_entry(materials_, token, KHAOZ_ASSETS_GROUND_MATERIAL)->second;
    material.published = false;
    forget_name(material, token);
}

void ground_material_store::read(resource_token token, void* bytes, uint32_t byte_count) const {
    if (asset_kind(token) == KHAOZ_ASSETS_TEXTURE_ARRAY)
        return arrays_.read(token, bytes, byte_count);
    const auto& material = require_entry(materials_, token, KHAOZ_ASSETS_GROUND_MATERIAL)->second;
    require_stream(bytes, byte_count, material.params_bytes, KHAOZ_ASSETS_PARAMS, KHAOZ_ASSETS_PARAMS_BYTES);
    const auto params = gfx::read_buffer(gpu_, material.params.borrow(), material.params_bytes);
    std::memcpy(bytes, params.data(), params.size());
}

void ground_material_store::release(resource_token token) {
    const auto found = require_live_entry(token, materials_);
    auto& material = found->second;
    material.sets.relief.reset();
    material.sets.tile.reset();
    material.params.reset();
    for (const auto array : material.arrays)
        if (array != 0)
            arrays_.drop(array);
    forget_name(material, token);
    materials_.erase(found);
}

ground_material_store::rebinding ground_material_store::rebind(const rigid_binding_table& bindings) {
    rebinding next{.rows = shadow_rows_of(bindings), .sets = {}};
    for (const auto& [token, material] : materials_)
        if (material.rows != next.rows)
            next.sets.emplace_back(token, create_sets(material, next.rows));
    return next;
}

void ground_material_store::replace(rebinding& next) {
    for (auto& [token, sets] : next.sets) {
        auto& material = materials_.find(token)->second;
        // The GPU recording holds the old sets until their last submitted reader completes.
        std::swap(material.sets, sets);
        material.rows = next.rows;
    }
}

void ground_material_store::require_program(resource_token material, uint32_t program) const {
    require_field(program <= KHAOZ_ASSETS_PROGRAM_GROUND_RELIEF_HEX, KHAOZ_ASSETS_PROGRAM,
                  KHAOZ_ASSETS_PROGRAM_GROUND_RELIEF_HEX, program);
    if (material == 0)
        return;
    const auto& held = require_entry(materials_, material, KHAOZ_ASSETS_GROUND_MATERIAL)->second;
    require_field(program == KHAOZ_ASSETS_PROGRAM_GROUND_TILE || held.arrays[1] != 0, KHAOZ_ASSETS_PROGRAM,
                  KHAOZ_ASSETS_PROGRAM_GROUND_TILE, program);
}

ground_surface ground_material_store::surface(resource_token material, uint32_t program) const noexcept {
    const auto found = materials_.find(material);
    if (found == materials_.end() || !found->second.published)
        return {program, 0, {}};
    const auto& [tile, relief] = found->second.sets;
    return {program, found->second.caller_key,
            program == KHAOZ_ASSETS_PROGRAM_GROUND_TILE ? tile.borrow() : relief.borrow()};
}

void ground_material_store::abandon() noexcept {
    for (auto& [_, material] : materials_) {
        material.sets.tile.abandon();
        material.sets.relief.abandon();
        material.params.abandon();
    }
    for (auto& [_, sampler] : samplers_)
        sampler.abandon();
    for (auto& layout : layouts_)
        layout.abandon();
    arrays_.abandon();
}

void ground_material_store::clear() noexcept {
    names_.clear();
    materials_.clear();
    samplers_.clear();
    const auto layouts = std::move(layouts_);
    arrays_.clear();
}

} // namespace khaoz::render
