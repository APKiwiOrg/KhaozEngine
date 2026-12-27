#include "asset_store.hpp"

#include "asset_checks.hpp"
#include "gfx/readback.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cmath>
#include <cstring>

namespace khaoz::render {
namespace {

constexpr int32_t maximum_anisotropy = 16;
constexpr gfx::texture_desc grade_atlas_desc{KHAOZ_ASSETS_GRADE_ATLAS_WIDTH, KHAOZ_ASSETS_GRADE_ATLAS_HEIGHT,
                                             gfx::pixel_format::rgba16_float, gfx::texture_usage::sampled};
static_assert(grade_atlas_desc.width * grade_atlas_desc.height * 8u == KHAOZ_ASSETS_GRADE_ATLAS_BYTES);

} // namespace

void asset_store::initialize() {
    supports_anisotropy_ = gpu_.supports_sampler_anisotropy();
    material_sampler_ = create_material_sampler(anisotropy_);
    material_set_generation_ = {asset_generation_, rigid_.bindings().generation()};
}

void asset_store::abandon() noexcept {
    for (auto& [token, entry] : meshes_) {
        entry.vertices.abandon();
        entry.outline_normals.abandon();
        entry.indices.abandon();
        entry.water_domain.abandon();
    }
    for (auto& [token, entry] : skins_) {
        entry.vertices.abandon();
        entry.indices.abandon();
    }
    for (auto& [token, entry] : materials_) {
        entry.sets.rigid.handle.abandon();
        entry.sets.skinned.abandon();
        entry.params.abandon();
    }
    for (auto& [token, entry] : retired_sampling_) {
        for (auto& retired : entry.sets)
            retired.abandon();
        entry.sampler.abandon();
    }
    for (auto& [token, entry] : textures_)
        entry.image.abandon();
    for (auto& [_, entry] : grade_looks_)
        entry.atlas.abandon();
    water_fields_.abandon();
    interior_fields_.abandon();
    ground_.abandon();
    foliage_.abandon();
    staged_.abandon();
    skinned_sets_.abandon();
    material_sampler_.abandon();
}

void asset_store::clear_completed() noexcept {
    staged_.clear();
    retired_sampling_.clear();
    mesh_keys_.clear();
    meshes_.clear();
    skin_keys_.clear();
    skins_.clear();
    materials_.clear();
    skinned_sets_.clear();
    textures_.clear();
    grade_keys_.clear();
    grade_looks_.clear();
    water_fields_.clear();
    interior_fields_.clear();
    ground_.clear();
    foliage_.clear();
    const auto sampler = std::move(material_sampler_);
}

gfx::texture_desc asset_store::describe_texture(const khaoz_assets_texture_desc& desc, stream_source source) {
    require_field(desc.width != 0, KHAOZ_ASSETS_WIDTH, 1, desc.width);
    require_field(desc.height != 0, KHAOZ_ASSETS_HEIGHT, 1, desc.height);
    require_field(desc.format == KHAOZ_GPU_FORMAT_RGBA8_UNORM, KHAOZ_ASSETS_FORMAT, KHAOZ_GPU_FORMAT_RGBA8_UNORM,
                  desc.format);
    require_field(desc.mip_policy <= KHAOZ_ASSETS_MIPS_NONE, KHAOZ_ASSETS_MIP_POLICY, KHAOZ_ASSETS_MIPS_NONE,
                  desc.mip_policy);
    require_stream(desc.pixels, desc.pixel_bytes, packed_rgba8(desc.width, desc.height), KHAOZ_ASSETS_PIXELS,
                   KHAOZ_ASSETS_PIXEL_BYTES, source);

    const auto levels =
        desc.mip_policy == KHAOZ_ASSETS_MIPS_NONE ? 1u : std::bit_width(std::max(desc.width, desc.height));
    auto usage = gfx::texture_usage::sampled;
    if (levels > 1)
        usage = usage | gfx::texture_usage::generate_mipmaps;
    return {desc.width, desc.height, gfx::pixel_format::rgba8_unorm, usage, levels};
}

resource_token asset_store::create_texture(const khaoz_assets_texture_desc& desc) {
    const auto description = describe_texture(desc, stream_source::descriptor);
    const auto token = next_asset_token(KHAOZ_ASSETS_TEXTURE);
    auto image = gpu_.create_texture(description);
    gpu_.upload_texture(image.borrow(), {desc.width, desc.height}, byte_span(desc.pixels, desc.pixel_bytes));
    if (description.mip_levels > 1)
        generate_levels(gpu_, image.borrow());
    textures_.emplace(token, texture_entry{std::move(image), description});
    return token;
}

resource_token asset_store::create_grade_look(const khaoz_assets_grade_look_desc& desc) {
    require_field(desc.caller_key != 0, KHAOZ_ASSETS_CALLER_KEY, 1, desc.caller_key);
    require_stream(desc.pixels, desc.pixel_bytes, KHAOZ_ASSETS_GRADE_ATLAS_BYTES, KHAOZ_ASSETS_PIXELS,
                   KHAOZ_ASSETS_PIXEL_BYTES);
    if (grade_keys_.contains(desc.caller_key))
        throw asset_failure{KHAOZ_ERROR_INVALID_ARGUMENT,
                            KHAOZ_ASSETS_REASON_DUPLICATE_KEY,
                            "The caller key already names a live grade look",
                            {0, desc.caller_key}};

    const auto token = next_asset_token(KHAOZ_ASSETS_GRADE_LOOK);
    auto atlas = gpu_.create_texture(grade_atlas_desc);
    gpu_.upload_texture(atlas.borrow(), {grade_atlas_desc.width, grade_atlas_desc.height},
                        byte_span(desc.pixels, desc.pixel_bytes));
    grade_looks_.emplace(token, grade_look_entry{std::move(atlas), desc.caller_key});
    try {
        grade_keys_.emplace(desc.caller_key, token);
    } catch (...) {
        grade_looks_.erase(token);
        throw;
    }
    return token;
}

void asset_store::forget_grade_key(const grade_look_entry& look, resource_token token) {
    const auto lookup = grade_keys_.find(look.caller_key);
    if (lookup != grade_keys_.end() && lookup->second == token)
        grade_keys_.erase(lookup);
}

void asset_store::unpublish_grade_look(resource_token token) {
    const auto look = require_entry(grade_looks_, token, KHAOZ_ASSETS_GRADE_LOOK);
    forget_grade_key(look->second, token);
}

void asset_store::release_grade_look(resource_token token) {
    const auto look = require_live_entry(token, grade_looks_);
    look->second.atlas.reset();
    forget_grade_key(look->second, token);
    grade_looks_.erase(look);
}

gfx::texture_handle asset_store::grade_atlas(uint64_t caller_key) const noexcept {
    const auto lookup = grade_keys_.find(caller_key);
    if (lookup == grade_keys_.end())
        return {};
    const auto look = grade_looks_.find(lookup->second);
    return look == grade_looks_.end() ? gfx::texture_handle{} : look->second.atlas.borrow();
}

resource_token asset_store::grade_look(uint64_t caller_key) const noexcept {
    const auto lookup = grade_keys_.find(caller_key);
    return lookup == grade_keys_.end() ? resource_token{} : lookup->second;
}

void asset_store::read_grade_atlas(resource_token token, void* pixels, uint32_t pixel_bytes) const {
    const auto look = require_entry(grade_looks_, token, KHAOZ_ASSETS_GRADE_LOOK);
    require_stream(pixels, pixel_bytes, KHAOZ_ASSETS_GRADE_ATLAS_BYTES, KHAOZ_ASSETS_PIXELS, KHAOZ_ASSETS_PIXEL_BYTES);
    const auto image = gfx::read_rgba(gpu_, look->second.atlas.borrow(), grade_atlas_desc);
    std::memcpy(pixels, image.data(), image.size());
}

asset_store::material_entry asset_store::describe_material(const khaoz_assets_material_desc& desc) const {
    require_field(std::isfinite(desc.alpha_cutoff) && desc.alpha_cutoff >= 0.0f, KHAOZ_ASSETS_ALPHA_CUTOFF, 0,
                  std::bit_cast<uint32_t>(desc.alpha_cutoff));

    for (float channel : desc.emissive_factor)
        require_field(std::isfinite(channel), KHAOZ_ASSETS_EMISSIVE_FACTOR, 0, std::bit_cast<uint32_t>(channel));

    material_entry material;
    material.maps = {desc.albedo, desc.normal, desc.roughness, desc.emissive};
    for (const auto texture : material.maps) {
        if (texture == 0)
            continue;
        require_entry(textures_, texture, KHAOZ_ASSETS_TEXTURE);
        staged_.require_finished(texture);
    }

    material.alpha_cutoff = desc.alpha_cutoff;
    if (std::ranges::any_of(desc.emissive_factor, [](float value) { return value != 0.0F; }))
        std::ranges::copy(desc.emissive_factor, material.emissive.begin());
    return material;
}

void asset_store::keep_material(resource_token token, material_entry& material) {
    material.sets = create_material_sets(material, sampler_or_linear(material_sampler_), rigid_.bindings());
    material.generation = {asset_generation_, rigid_.bindings().generation()};
    const auto entry = materials_.emplace(token, std::move(material)).first;
    for (const auto texture : entry->second.maps)
        if (texture != 0)
            ++textures_.at(texture).references;
}

resource_token asset_store::create_material(const khaoz_assets_material_desc& desc) {
    auto material = describe_material(desc);
    if (material.glows())
        material.params = upload(gfx::buffer_usage::uniform, material.emissive.data(), sizeof(material.emissive));
    const auto token = next_asset_token(KHAOZ_ASSETS_MATERIAL);
    keep_material(token, material);
    return token;
}

asset_store::buffer_owner asset_store::upload(gfx::buffer_usage usage, const void* bytes, uint32_t size) const {
    auto buffer = gpu_.create_buffer(size, usage);
    gpu_.upload_buffer(buffer.borrow(), 0, byte_span(bytes, size));
    return buffer;
}

void asset_store::require_mesh_streams(const khaoz_assets_mesh_desc& desc, stream_source source) {
    require_field(desc.vertex_count != 0, KHAOZ_ASSETS_VERTEX_COUNT, 1, desc.vertex_count);
    require_field(desc.vertex_stride == model_vertex_bytes, KHAOZ_ASSETS_VERTEX_STRIDE, model_vertex_bytes,
                  desc.vertex_stride);
    require_stream(desc.vertices, desc.vertex_bytes, uint64_t{desc.vertex_count} * desc.vertex_stride,
                   KHAOZ_ASSETS_VERTICES, KHAOZ_ASSETS_VERTEX_BYTES, source);
    require_field(desc.outline_stride == outline_normal_bytes, KHAOZ_ASSETS_OUTLINE_STRIDE, outline_normal_bytes,
                  desc.outline_stride);
    require_stream(desc.outline_normals, desc.outline_bytes, uint64_t{desc.vertex_count} * desc.outline_stride,
                   KHAOZ_ASSETS_OUTLINE_NORMALS, KHAOZ_ASSETS_OUTLINE_BYTES, source);
    require_indices({desc.indices, desc.index_count, desc.index_bytes, desc.index_format}, source);
}

std::map<uint64_t, asset_store::mesh_name>::iterator asset_store::claim_mesh_key(uint64_t key, resource_token token) {
    const auto [entry, inserted] = mesh_keys_.try_emplace(key, mesh_name{token, take_asset_generation()});
    if (!inserted)
        throw asset_failure{KHAOZ_ERROR_INVALID_ARGUMENT,
                            KHAOZ_ASSETS_REASON_DUPLICATE_KEY,
                            "The renderer mesh caller key is already in use",
                            {0, key}};
    return entry;
}

void asset_store::require_ground_arrays(const khaoz_assets_ground_material_desc& desc) const {
    ground_.require_arrays(desc);
    for (const auto array : {desc.albedo, desc.surface})
        if (array != 0)
            staged_.require_finished(array);
}

resource_token asset_store::create_ground_material(const khaoz_assets_ground_material_desc& desc) {
    require_field(desc.caller_key != 0, KHAOZ_ASSETS_CALLER_KEY, 1, desc.caller_key);
    ground_material_store::require_params(desc, stream_source::descriptor);
    require_ground_arrays(desc);
    return ground_.create(desc, rigid_.bindings());
}

void asset_store::read_ground(resource_token token, void* bytes, uint32_t byte_count) const {
    if (asset_kind(token) == KHAOZ_ASSETS_TEXTURE_ARRAY)
        staged_.require_finished(token);
    ground_.read(token, bytes, byte_count);
}

void asset_store::read_array_level(resource_token token, array_level source, void* pixels, uint32_t pixel_bytes) const {
    if (asset_kind(token) == KHAOZ_ASSETS_TEXTURE_ARRAY)
        staged_.require_finished(token);
    ground_.arrays().read_level(token, source, pixels, pixel_bytes);
}

resource_token asset_store::create_mesh(const khaoz_assets_mesh_desc& desc) {
    require_mesh_streams(desc, stream_source::descriptor);
    require_field(desc.caller_key != 0, KHAOZ_ASSETS_CALLER_KEY, 1, desc.caller_key);
    require_field(desc.reserved == 0, KHAOZ_ASSETS_RESERVED, 0, desc.reserved);
    const bool ground = desc.program != KHAOZ_ASSETS_PROGRAM_MODEL;
    if (ground)
        ground_.require_program({.material = desc.material, .program = desc.program});
    else
        require_entry(materials_, desc.material, KHAOZ_ASSETS_MATERIAL);
    const auto token = next_asset_token(KHAOZ_ASSETS_MESH);
    const auto name = claim_mesh_key(desc.caller_key, token);

    try {
        vertex_scan scan;
        scan.add(byte_span(desc.vertices, desc.vertex_bytes));
        const bool opaque_foliage = !ground && materials_.at(desc.material).plain() && !scan.has_tangents();
        meshes_.emplace(token,
                        mesh_entry{upload(gfx::buffer_usage::vertex, desc.vertices, desc.vertex_bytes),
                                   upload(gfx::buffer_usage::vertex, desc.outline_normals, desc.outline_bytes),
                                   upload(gfx::buffer_usage::index, desc.indices, desc.index_bytes), desc.material,
                                   desc.program, desc.caller_key, desc.vertex_count, desc.index_count,
                                   static_cast<gfx::index_format>(desc.index_format), scan.bounds(), opaque_foliage});
    } catch (...) {
        mesh_keys_.erase(name);
        throw;
    }
    // Ground may outlive its material, so its meshes do not hold it.
    if (!ground)
        ++materials_.at(desc.material).references;
    return token;
}

gfx::sampler_desc asset_store::material_sampling(int32_t requested, bool supported) noexcept {
    const bool use_anisotropy = supported && requested > 1;
    using enum gfx::sampler_address;
    return {use_anisotropy ? gfx::sampler_filter::anisotropic : gfx::sampler_filter::linear, wrap, wrap, wrap,
            use_anisotropy ? static_cast<uint32_t>(std::min(requested, maximum_anisotropy)) : 0u};
}

asset_store::sampler_owner asset_store::create_material_sampler(int32_t requested) const {
    const auto desc = material_sampling(requested, supports_anisotropy_);
    return desc.filter == gfx::sampler_filter::anisotropic ? gpu_.create_sampler(desc) : sampler_owner{};
}

gfx::sampler_handle asset_store::sampler_or_linear(const sampler_owner& sampler) const {
    return sampler.borrow().id() == 0 ? rigid_.linear_sampler() : sampler.borrow();
}

resource_token asset_store::set_anisotropy(int32_t requested) {
    const auto next = std::clamp(requested, 1, maximum_anisotropy);
    if (next == anisotropy_)
        return 0;

    auto sampler = create_material_sampler(next);
    std::vector<std::pair<material_entry*, material_sets>> replacements;
    const bool changed = sampler.borrow().id() != material_sampler_.borrow().id();
    if (changed) {
        for (auto& [token, material] : materials_) {
            if (!material.has_map())
                continue;
            replacements.emplace_back(&material,
                                      create_material_sets(material, sampler_or_linear(sampler), rigid_.bindings()));
        }
    }

    resource_token retirement{};
    if (!replacements.empty()) {
        retirement = next_asset_token(KHAOZ_ASSETS_SAMPLING_RETIREMENT);
        auto& old = retired_sampling_
                        .emplace(retirement, sampling_retirement{{}, std::vector<set_owner>(replacements.size() * 2)})
                        .first->second;
        old.sampler = std::move(material_sampler_);
        size_t index = 0;
        for (auto& [material, replacement] : replacements) {
            old.sets[index++] = std::move(material->sets.rigid.handle);
            old.sets[index++] = std::move(material->sets.skinned);
            material->sets = std::move(replacement);
            material->generation = {asset_generation_ + 1, rigid_.bindings().generation()};
        }
    }

    if (changed) {
        ++asset_generation_;
        material_set_generation_.assets = asset_generation_;
        for (auto& [_, material] : materials_)
            if (!material.has_map())
                material.generation.assets = asset_generation_;
    }
    material_sampler_ = std::move(sampler);
    anisotropy_ = next;
    return retirement;
}

void asset_store::release_texture(resource_token token) {
    const auto found = require_live_entry(token, textures_);
    require_unused(token, found->second.references);
    found->second.image.reset();
    textures_.erase(found);
}

void asset_store::release_material(resource_token token) {
    const auto found = require_live_entry(token, materials_);
    auto& entry = found->second;
    require_unused(token, entry.references);
    entry.sets.skinned.reset();
    entry.sets.rigid.handle.reset();
    entry.params.reset();
    for (const auto texture : entry.maps)
        if (texture != 0)
            --textures_.at(texture).references;
    materials_.erase(found);
}

void asset_store::release_mesh(resource_token token) {
    const auto found = require_live_entry(token, meshes_);
    auto& entry = found->second;
    entry.water_domain.reset();
    entry.indices.reset();
    entry.outline_normals.reset();
    entry.vertices.reset();
    forget_key(entry, token);
    if (entry.program == KHAOZ_ASSETS_PROGRAM_MODEL)
        --materials_.at(entry.material).references;
    meshes_.erase(found);
}

uint64_t asset_store::water_resource(resource_token token) const noexcept {
    const auto mesh = meshes_.find(token);
    return mesh != meshes_.end() ? mesh->second.water_domain.borrow().id() : water_fields_.texels(token).id();
}

void asset_store::forget_key(const mesh_entry& mesh, resource_token token) {
    const auto found = mesh_keys_.find(mesh.caller_key);
    if (found != mesh_keys_.end() && found->second.token == token)
        mesh_keys_.erase(found);
}

void asset_store::unpublish_mesh(resource_token token) {
    if (asset_kind(token) == KHAOZ_ASSETS_SKINNED_MESH)
        return unpublish_skinned_mesh(token);
    const auto mesh = require_entry(meshes_, token, KHAOZ_ASSETS_MESH);
    forget_key(mesh->second, token);
}

void asset_store::release_sampling(resource_token token) {
    const auto found = require_live_entry(token, retired_sampling_);
    auto& entry = found->second;
    for (auto& retired : entry.sets)
        retired.reset();
    entry.sampler.reset();
    retired_sampling_.erase(found);
}

void asset_store::release(resource_token token) {
    // The image of a staged texture or array is among the others.
    if (const auto kind = asset_kind(token);
        staged_.release(token) && kind != KHAOZ_ASSETS_TEXTURE && kind != KHAOZ_ASSETS_TEXTURE_ARRAY)
        return;
    switch (asset_kind(token)) {
    case KHAOZ_ASSETS_TEXTURE:
        return release_texture(token);
    case KHAOZ_ASSETS_MATERIAL:
        return release_material(token);
    case KHAOZ_ASSETS_MESH:
        return release_mesh(token);
    case KHAOZ_ASSETS_SAMPLING_RETIREMENT:
        return release_sampling(token);
    case KHAOZ_ASSETS_GRADE_LOOK:
        return release_grade_look(token);
    case KHAOZ_ASSETS_SKINNED_MESH:
        return release_skinned_mesh(token);
    case KHAOZ_ASSETS_WATER_OPTICS:
    case KHAOZ_ASSETS_WATER_BATHYMETRY:
    case KHAOZ_ASSETS_WATER_SPECTRUM:
        return water_fields_.release(token);
    case KHAOZ_ASSETS_INTERIOR_FIELD:
        return interior_fields_.release(token);
    case KHAOZ_ASSETS_TEXTURE_ARRAY:
        return ground_.arrays().release(token);
    case KHAOZ_ASSETS_GROUND_MATERIAL:
        return ground_.release(token);
    case KHAOZ_ASSETS_FOLIAGE_BATCH:
        return foliage_.release(token);
    case KHAOZ_ASSETS_TRANSFER:
        return staged_.release_transfer(token);
    default:
        throw asset_failure{token == 0 ? KHAOZ_ERROR_STALE_HANDLE : KHAOZ_ERROR_WRONG_KIND,
                            token == 0 ? KHAOZ_ASSETS_REASON_STALE : KHAOZ_ASSETS_REASON_KIND,
                            "The renderer asset token is not valid",
                            {0, token}};
    }
}

std::optional<mesh_view> asset_store::mesh(resource_token token) const {
    const auto found = meshes_.find(token);
    if (found == meshes_.end())
        return std::nullopt;
    const auto& mesh = found->second;
    mesh_view view{token,
                   mesh.vertices.borrow(),
                   mesh.outline_normals.borrow(),
                   mesh.indices.borrow(),
                   mesh.index_count,
                   mesh.index_format,
                   {},
                   {},
                   mesh.shadow_bounds,
                   {},
                   {mesh.water_domain.borrow().id(), 0, mesh.water_domain_bytes},
                   {}};
    if (mesh.program != KHAOZ_ASSETS_PROGRAM_MODEL) {
        view.ground = ground_.surface({.material = mesh.material, .program = mesh.program});
        return view;
    }
    const auto& material = materials_.at(mesh.material);
    view.material_set = material.sets.rigid.handle.borrow();
    view.material = {material.emissive, material.alpha_cutoff, material.sets.rigid.overrides};
    view.albedo = albedo_of(material);
    view.opaque_foliage = mesh.opaque_foliage;
    return view;
}

gfx::texture_handle asset_store::albedo_of(const material_entry& material) const {
    return material.maps[0] == 0 ? gfx::texture_handle{} : textures_.at(material.maps[0]).image.borrow();
}

std::optional<mesh_view> asset_store::mesh_for_packet(uint64_t caller_key) const {
    const auto found = mesh_keys_.find(caller_key);
    return found == mesh_keys_.end() || !in_packet(found->second.given) ? std::nullopt : mesh(found->second.token);
}

foliage_batch_view asset_store::foliage_for_packet(uint64_t caller_key) const noexcept {
    const auto batch = foliage_.published(caller_key);
    return in_packet(batch.given) ? batch : foliage_batch_view{};
}

std::optional<mesh_view> asset_store::plant_mesh(uint64_t caller_key) const {
    auto mesh = mesh_for_packet(caller_key);
    if (mesh && mesh->ground.is_ground())
        mesh.reset();
    return mesh;
}

outline_mesh_lookup asset_store::outline_meshes(skinned_mesh_lookup skins) const noexcept {
    return {this,
            [](const void* store, uint64_t key) {
                const auto mesh = static_cast<const asset_store*>(store)->mesh_for_packet(key);
                return mesh ? std::optional{mesh->material.alpha_cutoff} : std::nullopt;
            },
            skins};
}

std::optional<texture_view> asset_store::texture(resource_token token) const {
    const auto found = textures_.find(token);
    if (found == textures_.end())
        return std::nullopt;
    return texture_view{found->second.image.borrow(), found->second.description};
}

} // namespace khaoz::render
