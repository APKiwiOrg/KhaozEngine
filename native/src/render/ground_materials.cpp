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
constexpr std::array paired_kinds{uniform_buffer,  sampled_texture, sampled_texture, sampler,
                                  sampled_texture, sampler,         sampled_texture, sampled_texture};

struct ground_layout {
    std::string_view program;
    std::span<const gfx::resource_kind> kinds;
};

// By ground_set.
constexpr std::array<ground_layout, ground_set_count> ground_layouts{
    {{"ground.tile", tile_kinds}, {"ground.relief", paired_kinds}, {"ground.splat", paired_kinds}}};

constexpr std::size_t place(ground_set shape) noexcept { return static_cast<std::size_t>(shape); }

constexpr ground_set shape_of(uint32_t program) noexcept {
    switch (program) {
    case KHAOZ_ASSETS_PROGRAM_GROUND_TILE:
        return ground_set::tile;
    case KHAOZ_ASSETS_PROGRAM_GROUND_SPLAT:
        return ground_set::splat;
    default:
        return ground_set::relief;
    }
}

constexpr std::array tile_shapes{ground_set::tile};
constexpr std::array relief_shapes{ground_set::tile, ground_set::relief};
constexpr std::array splat_shapes{ground_set::splat};

struct ground_family {
    std::span<const ground_set> shapes;
    uint32_t params_bytes;
    uint32_t plain_program; // Every material of the family draws it.
    bool has_surface;
    uint32_t least_layers; // Of either array.
    uint32_t most_layers;
};

// By khaoz_assets_ground_family, which starts at one.
constexpr std::array ground_families{
    ground_family{tile_shapes, KHAOZ_ASSETS_GROUND_TILE_PARAMS_BYTES, KHAOZ_ASSETS_PROGRAM_GROUND_TILE, false, 1,
                  KHAOZ_ASSETS_GROUND_MAX_LAYERS},
    ground_family{relief_shapes, KHAOZ_ASSETS_GROUND_RELIEF_PARAMS_BYTES, KHAOZ_ASSETS_PROGRAM_GROUND_TILE, true, 1,
                  KHAOZ_ASSETS_GROUND_MAX_LAYERS},
    ground_family{splat_shapes, KHAOZ_ASSETS_GROUND_SPLAT_PARAMS_BYTES, KHAOZ_ASSETS_PROGRAM_GROUND_SPLAT, true,
                  KHAOZ_ASSETS_GROUND_SPLAT_LAYERS, KHAOZ_ASSETS_GROUND_SPLAT_LAYERS}};

const ground_family& family_of(uint32_t family) { return ground_families.at(family - 1); }

ground_material_store::shadow_rows shadow_rows_of(const rigid_binding_table& bindings) {
    ground_material_store::shadow_rows rows{};
    std::ranges::transform(ground_material_store::shadow_slots, rows.begin(),
                           [&](uint32_t slot) { return bindings.shared(slot); });
    return rows;
}

} // namespace

gfx::layout_handle ground_material_store::layout(ground_set shape) {
    auto& owner = layouts_.at(place(shape));
    if (owner.borrow().id() != 0)
        return owner.borrow();
    const auto& expected = ground_layouts.at(place(shape));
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

ground_material_store::set_owner ground_material_store::create_set(const entry& material, gfx::buffer_handle params,
                                                                   const shadow_rows& rows, ground_set shape) {
    std::vector<gfx::resource_binding> bindings{{params.id(), 0, material.params_bytes},
                                                {arrays_.image(material.arrays[0]).id()}};
    bindings.reserve(paired_kinds.size());
    if (shape != ground_set::tile)
        bindings.push_back({arrays_.image(material.arrays[1]).id()});
    bindings.push_back({material.sampler.id()});
    bindings.insert(bindings.end(), rows.begin(), rows.end());
    return gpu_.create_set(layout(shape), bindings);
}

ground_material_store::material_sets
ground_material_store::create_sets(const entry& material, gfx::buffer_handle params, const shadow_rows& rows) {
    material_sets sets;
    for (const auto shape : family_of(material.family).shapes)
        sets.at(place(shape)) = create_set(material, params, rows, shape);
    return sets;
}

void ground_material_store::require_params(const khaoz_assets_ground_material_desc& desc, stream_source source) {
    require_field(desc.family != 0 && desc.family <= ground_families.size(), KHAOZ_ASSETS_FAMILY,
                  ground_families.size(), desc.family);
    require_field(desc.reserved == 0, KHAOZ_ASSETS_RESERVED, 0, desc.reserved);
    require_stream(desc.params, desc.params_bytes, family_of(desc.family).params_bytes, KHAOZ_ASSETS_PARAMS,
                   KHAOZ_ASSETS_PARAMS_BYTES, source);
    require_field(desc.sampler_filter <= KHAOZ_GPU_FILTER_ANISOTROPIC, KHAOZ_ASSETS_SAMPLER_FILTER,
                  KHAOZ_GPU_FILTER_ANISOTROPIC, desc.sampler_filter);
}

void ground_material_store::require_arrays(const khaoz_assets_ground_material_desc& desc) const {
    const auto& family = family_of(desc.family);
    require_field((desc.surface != 0) == family.has_surface, KHAOZ_ASSETS_SURFACE, uint64_t{family.has_surface},
                  desc.surface);
    const auto layers = arrays_.layer_count(desc.albedo);
    require_field(layers >= family.least_layers && layers <= family.most_layers, KHAOZ_ASSETS_LAYER_COUNT,
                  family.most_layers, layers);
    // Not every layer of relief has a surface.
    if (family.has_surface) {
        const auto surfaces = arrays_.layer_count(desc.surface);
        require_field(surfaces >= family.least_layers && surfaces <= layers, KHAOZ_ASSETS_LAYER_COUNT, layers,
                      surfaces);
    }
}

resource_token ground_material_store::create(const khaoz_assets_ground_material_desc& desc,
                                             const rigid_binding_table& bindings) {
    const auto token = next_asset_token(KHAOZ_ASSETS_GROUND_MATERIAL);
    auto params = gpu_.create_buffer(desc.params_bytes, gfx::buffer_usage::uniform);
    gpu_.upload_buffer(params.borrow(), 0, byte_span(desc.params, desc.params_bytes));
    publish(token, desc, params, bindings);
    return token;
}

void ground_material_store::publish(resource_token token, const khaoz_assets_ground_material_desc& desc,
                                    buffer_owner& params, const rigid_binding_table& bindings) {
    const auto [name, inserted] = names_.try_emplace(desc.caller_key, token);
    if (!inserted)
        throw asset_failure{KHAOZ_ERROR_INVALID_ARGUMENT,
                            KHAOZ_ASSETS_REASON_DUPLICATE_KEY,
                            "The caller key already names a live ground material",
                            {0, desc.caller_key}};
    entry material;
    material.caller_key = desc.caller_key;
    material.family = desc.family;
    material.arrays = {desc.albedo, desc.surface};
    material.rows = shadow_rows_of(bindings);
    material.params_bytes = desc.params_bytes;
    try {
        material.sampler = sampler(desc);
        material.sets = create_sets(material, params.borrow(), material.rows);
        materials_.emplace(token, std::move(material)).first->second.params = std::move(params);
    } catch (...) {
        names_.erase(name);
        throw;
    }
    for (const auto array : {desc.albedo, desc.surface})
        if (array != 0)
            arrays_.retain(array);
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
    for (auto& set : material.sets)
        set.reset();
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
            next.sets.emplace_back(token, create_sets(material, material.params.borrow(), next.rows));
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

void ground_material_store::require_program(const ground_use& use) const {
    require_field(use.program <= KHAOZ_ASSETS_PROGRAM_GROUND_SPLAT, KHAOZ_ASSETS_PROGRAM,
                  KHAOZ_ASSETS_PROGRAM_GROUND_SPLAT, use.program);
    if (use.material == 0)
        return;
    const auto& held = require_entry(materials_, use.material, KHAOZ_ASSETS_GROUND_MATERIAL)->second;
    const auto& family = family_of(held.family);
    require_field(std::ranges::find(family.shapes, shape_of(use.program)) != family.shapes.end(), KHAOZ_ASSETS_PROGRAM,
                  family.plain_program, use.program);
}

ground_surface ground_material_store::surface(const ground_use& use) const noexcept {
    uint64_t key{};
    const auto* set = surface_binding(use, key);
    return {use.program, key, set != nullptr ? set->borrow() : gfx::set_handle{}};
}

const ground_material_store::set_owner* ground_material_store::surface_binding(const ground_use& use,
                                                                               uint64_t& material_key) const noexcept {
    const auto found = materials_.find(use.material);
    if (found == materials_.end() || !found->second.published)
        return nullptr;
    const auto& held = found->second;
    material_key = held.caller_key;
    return &held.sets[place(shape_of(use.program))];
}

void ground_material_store::abandon() noexcept {
    for (auto& [_, material] : materials_) {
        for (auto& set : material.sets)
            set.abandon();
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
