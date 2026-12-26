#include "asset_checks.hpp"
#include "asset_store.hpp"

namespace khaoz::render {
namespace {

constexpr uint32_t rest_vertex_bytes = 96;

} // namespace

resource_token asset_store::create_skinned_mesh(const khaoz_assets_skinned_mesh_desc& desc) {
    skinned_mesh_entry* source = nullptr;
    if (desc.source != 0) {
        source = &require_entry(skins_, desc.source, KHAOZ_ASSETS_SKINNED_MESH)->second;
        require_field(source->source == 0, KHAOZ_ASSETS_SOURCE, 0, source->source);
        require_field(desc.bone_count == source->bone_count, KHAOZ_ASSETS_BONE_COUNT, source->bone_count,
                      desc.bone_count);
    }
    const bool shares_vertices = source != nullptr && desc.vertices == nullptr;
    const auto stride = shares_vertices ? 0U : rest_vertex_bytes;
    require_field((desc.vertex_count == 0) == shares_vertices, KHAOZ_ASSETS_VERTEX_COUNT, shares_vertices ? 0U : 1U,
                  desc.vertex_count);
    require_field(desc.vertex_stride == stride, KHAOZ_ASSETS_VERTEX_STRIDE, stride, desc.vertex_stride);
    require_field(shares_vertices || desc.vertices != nullptr, KHAOZ_ASSETS_VERTICES, 1, 0);
    require_field(desc.vertex_bytes == uint64_t{desc.vertex_count} * stride, KHAOZ_ASSETS_VERTEX_BYTES,
                  uint64_t{desc.vertex_count} * stride, desc.vertex_bytes);
    require_indices({desc.indices, desc.index_count, desc.index_bytes, desc.index_format});
    require_field(desc.caller_key != 0, KHAOZ_ASSETS_CALLER_KEY, 1, desc.caller_key);

    auto& material = require_entry(materials_, desc.material, KHAOZ_ASSETS_MATERIAL)->second;
    const auto token = next_asset_token(KHAOZ_ASSETS_SKINNED_MESH);
    const auto [key_entry, inserted] = skin_keys_.try_emplace(desc.caller_key, token);
    if (!inserted)
        throw asset_failure{KHAOZ_ERROR_INVALID_ARGUMENT,
                            KHAOZ_ASSETS_REASON_DUPLICATE_KEY,
                            "The skinned mesh caller key is already in use",
                            {0, desc.caller_key}};

    try {
        set_owner skinned;
        if (!material.has_skin())
            skinned =
                skinned_sets_.create(programs_, rigid_.bindings().for_material(material_bindings(material),
                                                                               sampler_or_linear(material_sampler_)));
        auto vertices =
            shares_vertices ? buffer_owner{} : upload(gfx::buffer_usage::vertex, desc.vertices, desc.vertex_bytes);
        auto rest = shares_vertices ? rest_pose{} : rest_pose{byte_span(desc.vertices, desc.vertex_bytes)};
        const auto& sphere = desc.bounds;
        skins_.emplace(token, skinned_mesh_entry{std::move(vertices),
                                                 std::move(rest),
                                                 upload(gfx::buffer_usage::index, desc.indices, desc.index_bytes),
                                                 desc.material,
                                                 desc.source,
                                                 desc.caller_key,
                                                 desc.index_count,
                                                 static_cast<gfx::index_format>(desc.index_format),
                                                 desc.bone_count,
                                                 {{sphere[0], sphere[1], sphere[2]}, sphere[3]}});
        if (skinned.borrow().id() != 0)
            material.sets.skinned = std::move(skinned);
    } catch (...) {
        skin_keys_.erase(key_entry);
        throw;
    }
    ++material.references;
    if (source != nullptr)
        ++source->views;
    return token;
}

void asset_store::set_skinned_bounds(resource_token token, mesh_shadow_bounds bounds) {
    require_entry(skins_, token, KHAOZ_ASSETS_SKINNED_MESH)->second.bounds = bounds;
}

void asset_store::release_skinned_mesh(resource_token token) {
    const auto found = require_live_entry(token, skins_);
    auto& entry = found->second;
    require_unused(token, entry.views);
    entry.indices.reset();
    entry.vertices.reset();
    forget_skin_key(entry, token);
    --materials_.at(entry.material).references;
    if (entry.source != 0)
        --skins_.at(entry.source).views;
    skins_.erase(found);
}

void asset_store::unpublish_skinned_mesh(resource_token token) {
    forget_skin_key(require_entry(skins_, token, KHAOZ_ASSETS_SKINNED_MESH)->second, token);
}

void asset_store::forget_skin_key(const skinned_mesh_entry& mesh, resource_token token) {
    const auto found = skin_keys_.find(mesh.caller_key);
    if (found != skin_keys_.end() && found->second == token)
        skin_keys_.erase(found);
}

std::optional<skinned_mesh_view> asset_store::skinned_mesh(resource_token token) const {
    const auto found = skins_.find(token);
    if (found == skins_.end())
        return std::nullopt;
    const auto& mesh = found->second;
    const auto& material = materials_.at(mesh.material);
    const auto& geometry = mesh.vertices.borrow().id() != 0 ? mesh : skins_.at(mesh.source);
    return skinned_mesh_view{geometry.vertices.borrow(),
                             mesh.indices.borrow(),
                             mesh.index_count,
                             mesh.index_format,
                             material.sets.rigid.handle.borrow(),
                             material.sets.skinned.borrow(),
                             material.alpha_cutoff,
                             mesh.bone_count,
                             mesh.bounds,
                             &geometry.rest,
                             albedo_of(material)};
}

std::optional<skinned_mesh_view> asset_store::skinned_mesh_for_packet(uint64_t caller_key) const {
    const auto found = skin_keys_.find(caller_key);
    return found == skin_keys_.end() || !in_packet(found->second) ? std::nullopt : skinned_mesh(found->second);
}

} // namespace khaoz::render
