#include "asset_checks.hpp"
#include "asset_store.hpp"
#include "gfx/readback.hpp"
#include "water_domain_layout.hpp"

#include <algorithm>
#include <cstddef>
#include <cstring>
#include <span>
#include <utility>
#include <vector>

namespace khaoz::render {
namespace {

void require_key(const khaoz_assets_publish_desc& desc, bool named) {
    require_field((desc.caller_key != 0) == named, KHAOZ_ASSETS_CALLER_KEY, uint64_t{named}, desc.caller_key);
}

// Refuses a reference past the ones that this kind has.
void require_references(const khaoz_assets_publish_desc& desc, std::size_t count) {
    for (const auto unused : std::span{desc.references}.subspan(count))
        require_field(unused == 0, KHAOZ_ASSETS_REFERENCE, 0, unused);
}

} // namespace

resource_token asset_store::begin_staged(const khaoz_assets_staged_desc& desc) {
    require_field(desc.kind == KHAOZ_ASSETS_MESH || desc.water_domain_bytes == 0, KHAOZ_ASSETS_WATER_DOMAIN_BYTES, 0,
                  desc.water_domain_bytes);
    switch (desc.kind) {
    case KHAOZ_ASSETS_TEXTURE:
        return begin_texture(require_descriptor(desc.texture));
    case KHAOZ_ASSETS_MATERIAL:
        return begin_material(require_descriptor(desc.material));
    case KHAOZ_ASSETS_MESH:
        return begin_mesh(require_descriptor(desc.mesh), desc.water_domain_bytes);
    case KHAOZ_ASSETS_TEXTURE_ARRAY:
        return begin_texture_array(require_descriptor(desc.texture_array));
    case KHAOZ_ASSETS_GROUND_MATERIAL:
        return begin_ground_material(require_descriptor(desc.ground_material));
    case KHAOZ_ASSETS_FOLIAGE_BATCH:
        return begin_foliage_batch(require_descriptor(desc.foliage_batch));
    case KHAOZ_ASSETS_TRANSFER:
        return staged_.begin_transfer();
    default:
        throw asset_failure{KHAOZ_ERROR_INVALID_ARGUMENT,
                            KHAOZ_ASSETS_REASON_DESCRIPTOR_FIELD,
                            "No renderer asset of this kind can be staged",
                            {KHAOZ_ASSETS_TRANSFER, desc.kind, KHAOZ_ASSETS_KIND}};
    }
}

resource_token asset_store::begin_texture(const khaoz_assets_texture_desc& desc) {
    const auto description = describe_texture(desc, stream_source::staged);
    auto image = gpu_.create_texture(description);
    staged_asset texture;
    texture.image = {.texture = image.borrow(),
                     .width = description.width,
                     .height = description.height,
                     .generates = description.mip_levels > 1};
    texture.streams.push_back({KHAOZ_ASSETS_STREAM_TEXELS, desc.pixel_bytes});
    const auto token = next_asset_token(KHAOZ_ASSETS_TEXTURE);
    const auto held = textures_.emplace(token, texture_entry{std::move(image), description}).first;
    try {
        staged_.add(token, std::move(texture));
    } catch (...) {
        textures_.erase(held);
        throw;
    }
    return token;
}

resource_token asset_store::begin_material(const khaoz_assets_material_desc& desc) {
    for (const auto map : {desc.albedo, desc.normal, desc.roughness, desc.emissive})
        require_field(map == 0, KHAOZ_ASSETS_REFERENCE, 0, map);
    staged_asset material;
    material.material = desc;
    if (describe_material(desc).glows()) {
        staged_stream params{KHAOZ_ASSETS_STREAM_PARAMS, sizeof(material_entry::emissive)};
        params.buffer = staged_.create(params);
        material.streams.push_back(std::move(params));
    }
    const auto token = next_asset_token(KHAOZ_ASSETS_MATERIAL);
    staged_.add(token, std::move(material));
    return token;
}

resource_token asset_store::begin_texture_array(const khaoz_assets_texture_array_desc& desc) {
    auto& arrays = ground_.arrays();
    const auto token = arrays.begin(desc);
    try {
        staged_asset texels;
        texels.image = {.texture = arrays.image(token),
                        .width = desc.width,
                        .height = desc.height,
                        .written_levels = desc.level_count};
        texels.streams.push_back({KHAOZ_ASSETS_STREAM_TEXELS, arrays.texel_bytes(token)});
        staged_.add(token, std::move(texels));
    } catch (...) {
        arrays.release(token);
        throw;
    }
    return token;
}

resource_token asset_store::begin_ground_material(const khaoz_assets_ground_material_desc& desc) {
    require_field(desc.caller_key == 0, KHAOZ_ASSETS_CALLER_KEY, 0, desc.caller_key);
    for (const auto array : {desc.albedo, desc.surface})
        require_field(array == 0, KHAOZ_ASSETS_REFERENCE, 0, array);
    ground_material_store::require_params(desc, stream_source::staged);
    staged_asset material;
    material.ground = desc;
    staged_stream params{KHAOZ_ASSETS_STREAM_PARAMS, desc.params_bytes};
    params.buffer = staged_.create(params);
    material.streams.push_back(std::move(params));
    const auto token = next_asset_token(KHAOZ_ASSETS_GROUND_MATERIAL);
    staged_.add(token, std::move(material));
    return token;
}

resource_token asset_store::begin_foliage_batch(const khaoz_assets_foliage_batch_desc& desc) {
    require_field(desc.caller_key == 0, KHAOZ_ASSETS_CALLER_KEY, 0, desc.caller_key);
    staged_asset batch;
    batch.plants = foliage_.begin(desc, stream_source::staged);
    staged_stream instances{KHAOZ_ASSETS_STREAM_INSTANCES, desc.instance_bytes};
    instances.buffer = staged_.create(instances);
    batch.streams.push_back(std::move(instances));
    const auto token = next_asset_token(KHAOZ_ASSETS_FOLIAGE_BATCH);
    staged_.add(token, std::move(batch));
    return token;
}

resource_token asset_store::begin_mesh(const khaoz_assets_mesh_desc& desc, uint32_t water_domain_bytes) {
    require_mesh_streams(desc, stream_source::staged);
    require_field(desc.caller_key == 0, KHAOZ_ASSETS_CALLER_KEY, 0, desc.caller_key);
    require_field(desc.material == 0, KHAOZ_ASSETS_REFERENCE, 0, desc.material);
    require_field(desc.reserved == 0, KHAOZ_ASSETS_RESERVED, 0, desc.reserved);
    ground_.require_program({.material = 0, .program = desc.program});

    staged_asset mesh;
    mesh.mesh = desc;
    mesh.streams.push_back({KHAOZ_ASSETS_STREAM_VERTICES, desc.vertex_bytes});
    mesh.streams.push_back({KHAOZ_ASSETS_STREAM_OUTLINE_NORMALS, desc.outline_bytes});
    mesh.streams.push_back({KHAOZ_ASSETS_STREAM_INDICES, desc.index_bytes});
    if (water_domain_bytes != 0) {
        static_cast<void>(water_domain_triangles(water_domain_bytes, KHAOZ_ASSETS_WATER_DOMAIN_BYTES));
        mesh.streams.push_back({KHAOZ_ASSETS_STREAM_WATER_DOMAIN, water_domain_bytes});
    }
    for (auto& stream : mesh.streams)
        stream.buffer = staged_.create(stream);
    const auto token = next_asset_token(KHAOZ_ASSETS_MESH);
    staged_.add(token, std::move(mesh));
    return token;
}

void asset_store::publish_staged(resource_token token, const khaoz_assets_publish_desc& desc) {
    switch (asset_kind(token)) {
    case KHAOZ_ASSETS_MATERIAL:
        return publish_material(token, desc);
    case KHAOZ_ASSETS_GROUND_MATERIAL:
        return publish_ground_material(token, desc);
    case KHAOZ_ASSETS_FOLIAGE_BATCH:
        return publish_foliage_batch(token, desc);
    default:
        return publish_mesh(token, desc);
    }
}

void asset_store::publish_material(resource_token token, const khaoz_assets_publish_desc& desc) {
    auto& staged = staged_.complete(token, KHAOZ_ASSETS_MATERIAL);
    require_key(desc, false);
    auto named = staged.material;
    named.albedo = desc.references[0];
    named.normal = desc.references[1];
    named.roughness = desc.references[2];
    named.emissive = desc.references[3];
    auto material = describe_material(named);
    material.params = staged.take(KHAOZ_ASSETS_STREAM_PARAMS);
    try {
        keep_material(token, material);
    } catch (...) {
        if (auto* const params = staged.find(KHAOZ_ASSETS_STREAM_PARAMS); params != nullptr)
            params->buffer = std::move(material.params);
        throw;
    }
    staged_.forget(token);
}

void asset_store::publish_ground_material(resource_token token, const khaoz_assets_publish_desc& desc) {
    auto& staged = staged_.complete(token, KHAOZ_ASSETS_GROUND_MATERIAL);
    require_key(desc, true);
    require_references(desc, 2);
    auto named = staged.ground;
    named.caller_key = desc.caller_key;
    named.albedo = desc.references[0];
    named.surface = desc.references[1];
    require_ground_arrays(named);
    ground_.publish(token, named, staged.find(KHAOZ_ASSETS_STREAM_PARAMS)->buffer, rigid_.bindings());
    staged_.forget(token);
}

void asset_store::publish_foliage_batch(resource_token token, const khaoz_assets_publish_desc& desc) {
    auto& staged = staged_.complete(token, KHAOZ_ASSETS_FOLIAGE_BATCH);
    require_key(desc, true);
    require_references(desc, 0);
    auto& instances = *staged.find(KHAOZ_ASSETS_STREAM_INSTANCES);
    foliage_.publish(
        token,
        {.caller_key = desc.caller_key, .instance_bytes = static_cast<uint32_t>(instances.size), .counted = true},
        instances.buffer, staged.plants);
    staged_.forget(token);
}

void asset_store::publish_mesh(resource_token token, const khaoz_assets_publish_desc& desc) {
    auto& staged = staged_.complete(token, KHAOZ_ASSETS_MESH);
    require_key(desc, true);
    require_references(desc, 1);
    const auto material = desc.references[0];
    material_entry* surface = nullptr;
    if (staged.mesh.program == KHAOZ_ASSETS_PROGRAM_MODEL)
        surface = &require_entry(materials_, material, KHAOZ_ASSETS_MATERIAL)->second;
    else
        ground_.require_program({.material = material, .program = staged.mesh.program});

    const auto name = claim_mesh_key(desc.caller_key, token);
    mesh_entry* mesh{};
    try {
        mesh = &meshes_[token];
    } catch (...) {
        mesh_keys_.erase(name);
        throw;
    }
    const auto& layout = staged.mesh;
    mesh->vertices = staged.take(KHAOZ_ASSETS_STREAM_VERTICES);
    mesh->outline_normals = staged.take(KHAOZ_ASSETS_STREAM_OUTLINE_NORMALS);
    mesh->indices = staged.take(KHAOZ_ASSETS_STREAM_INDICES);
    mesh->material = material;
    mesh->program = layout.program;
    mesh->caller_key = desc.caller_key;
    mesh->index_count = layout.index_count;
    mesh->index_format = static_cast<gfx::index_format>(layout.index_format);
    mesh->shadow_bounds = staged.vertices.bounds();
    mesh->opaque_foliage = surface != nullptr && surface->plain() && !staged.vertices.has_tangents();
    mesh->vertex_count = layout.vertex_count;
    if (const auto* const domain = staged.find(KHAOZ_ASSETS_STREAM_WATER_DOMAIN); domain != nullptr) {
        mesh->water_domain_bytes = static_cast<uint32_t>(domain->size);
        mesh->water_domain = staged.take(KHAOZ_ASSETS_STREAM_WATER_DOMAIN);
    }
    if (surface != nullptr)
        ++surface->references;
    staged_.forget(token);
}

asset_store::held_stream asset_store::stream_of(const mesh_entry& mesh, uint32_t stream) noexcept {
    const auto index_bytes = mesh.index_format == gfx::index_format::uint16 ? sizeof(uint16_t) : sizeof(uint32_t);
    switch (stream) {
    case KHAOZ_ASSETS_STREAM_VERTICES:
        return {mesh.vertices.borrow(), uint64_t{mesh.vertex_count} * model_vertex_bytes};
    case KHAOZ_ASSETS_STREAM_OUTLINE_NORMALS:
        return {mesh.outline_normals.borrow(), uint64_t{mesh.vertex_count} * outline_normal_bytes};
    case KHAOZ_ASSETS_STREAM_INDICES:
        return {mesh.indices.borrow(), uint64_t{mesh.index_count} * index_bytes};
    case KHAOZ_ASSETS_STREAM_WATER_DOMAIN:
        return {mesh.water_domain.borrow(), mesh.water_domain_bytes};
    default:
        return {};
    }
}

asset_store::held_stream asset_store::instances_of(resource_token batch, uint32_t stream) const {
    const auto bytes = foliage_.instance_bytes(batch);
    return stream == KHAOZ_ASSETS_STREAM_INSTANCES ? held_stream{foliage_.batch(batch).instances, bytes}
                                                   : held_stream{};
}

void asset_store::read_stream(resource_token token, uint32_t stream, void* bytes, uint32_t byte_count) const {
    std::vector<uint8_t> held;
    const auto require_target = [&](uint64_t size) {
        require_stream(bytes, byte_count, size, KHAOZ_ASSETS_BYTES, KHAOZ_ASSETS_BYTE_COUNT);
    };
    if (asset_kind(token) == KHAOZ_ASSETS_TEXTURE) {
        const auto& texture = require_entry(textures_, token, KHAOZ_ASSETS_TEXTURE)->second;
        staged_.require_finished(token);
        require_field(stream == KHAOZ_ASSETS_STREAM_TEXELS, KHAOZ_ASSETS_STREAM, KHAOZ_ASSETS_STREAM_TEXELS, stream);
        held = gfx::read_rgba(gpu_, texture.image.borrow(), texture.description);
        require_target(held.size());
    } else {
        const auto source = asset_kind(token) == KHAOZ_ASSETS_FOLIAGE_BATCH
                                ? instances_of(token, stream)
                                : stream_of(require_entry(meshes_, token, KHAOZ_ASSETS_MESH)->second, stream);
        require_field(source.buffer.id() != 0, KHAOZ_ASSETS_STREAM, 0, stream);
        require_target(source.size);
        held = gfx::read_buffer(gpu_, source.buffer, byte_count);
    }
    std::memcpy(bytes, held.data(), held.size());
}

} // namespace khaoz::render
