#include "abi/abi_guard.hpp"
#include "asset_checks.hpp"
#include "gfx/error.hpp"
#include "renderer_state.hpp"

namespace {
using namespace khaoz::render;

khaoz_status fail(khaoz_render_refusal* refusal, khaoz_render_refusal details, const asset_failure& error) {
    details.reason = error.reason;
    details.expected = error.values.expected;
    details.actual = error.values.actual;
    details.block_index = error.values.field;
    if (refusal != nullptr)
        *refusal = details;
    khaoz::abi::set_last_error(error.what());
    return error.status;
}

struct asset_request {
    khaoz_renderer_token renderer;
    uint32_t kind;
};

template <class Action> khaoz_status with_state(asset_request request, khaoz_render_refusal* refusal, Action action) {
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (refusal != nullptr)
            *refusal = {};
        renderer_state* state{};
        if (const auto status = resolve_renderer(request.renderer, state, refusal); status != KHAOZ_OK)
            return status;
        khaoz_render_refusal details{};
        details.renderer = request.renderer;
        details.device = state->gpu.borrow().id();
        details.block_kind = request.kind;
        try {
            action(*state);
            return KHAOZ_OK;
        } catch (const asset_failure& error) {
            return fail(refusal, details, error);
        } catch (const gfx::error& error) {
            details.descriptor_value = error.refusal.reason;
            return fail(
                refusal, details,
                {KHAOZ_ERROR_FAULTED, KHAOZ_ASSETS_REASON_GPU_FAILURE, "The GPU refused a renderer asset operation"});
        } catch (const std::bad_alloc&) {
            return fail(refusal, details,
                        {KHAOZ_ERROR_OUT_OF_MEMORY, KHAOZ_ASSETS_REASON_HOST_ALLOCATION,
                         "The renderer could not allocate an asset or its token"});
        }
    });
}

khaoz_status with_assets(asset_request request, khaoz_render_refusal* refusal, const auto& action) {
    return with_state(request, refusal, [&](renderer_state& state) { action(state.assets); });
}

khaoz_status output_required(khaoz_renderer_token renderer, khaoz_render_refusal* refusal) {
    if (refusal != nullptr) {
        *refusal = {};
        refusal->renderer = renderer;
        refusal->reason = KHAOZ_RENDER_REASON_OUTPUT_REQUIRED;
    }
    khaoz::abi::set_last_error("A renderer asset output pointer is required");
    return KHAOZ_ERROR_INVALID_ARGUMENT;
}

template <class Desc>
khaoz_status create(khaoz_renderer_token renderer, uint32_t kind, const Desc* desc, resource_token* output,
                    khaoz_render_refusal* refusal, resource_token (asset_store::*operation)(const Desc&)) {
    if (output == nullptr)
        return output_required(renderer, refusal);
    *output = 0;
    return with_assets({renderer, kind}, refusal,
                       [&](asset_store& assets) { *output = (assets.*operation)(require_descriptor(desc)); });
}

khaoz_status with_asset(khaoz_renderer_token renderer, resource_token asset, khaoz_render_refusal* refusal,
                        const auto& action) {
    return with_assets({renderer, khaoz::render::asset_kind(asset)}, refusal, action);
}
} // namespace

khaoz_status KHAOZ_CALL khaoz_assets_texture_create(khaoz_renderer_token renderer,
                                                    const khaoz_assets_texture_desc* desc,
                                                    khaoz_render_resource_token* texture,
                                                    khaoz_render_refusal* refusal) {
    return create(renderer, KHAOZ_ASSETS_TEXTURE, desc, texture, refusal, &asset_store::create_texture);
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_assets_texture_unpublish(khaoz_renderer_token renderer,
                                                       khaoz_render_resource_token texture,
                                                       khaoz_render_refusal* refusal) {
    return with_assets({renderer, KHAOZ_ASSETS_TEXTURE}, refusal,
                       [&](asset_store& assets) { assets.unpublish_texture(texture); });
}

khaoz_status KHAOZ_CALL khaoz_assets_material_create(khaoz_renderer_token renderer,
                                                     const khaoz_assets_material_desc* desc,
                                                     khaoz_render_resource_token* material,
                                                     khaoz_render_refusal* refusal) {
    return create(renderer, KHAOZ_ASSETS_MATERIAL, desc, material, refusal, &asset_store::create_material);
}

khaoz_status KHAOZ_CALL khaoz_assets_mesh_create(khaoz_renderer_token renderer, const khaoz_assets_mesh_desc* desc,
                                                 khaoz_render_resource_token* mesh, khaoz_render_refusal* refusal) {
    return create(renderer, KHAOZ_ASSETS_MESH, desc, mesh, refusal, &asset_store::create_mesh);
}

khaoz_status KHAOZ_CALL khaoz_assets_skinned_mesh_create(khaoz_renderer_token renderer,
                                                         const khaoz_assets_skinned_mesh_desc* desc,
                                                         khaoz_render_resource_token* mesh,
                                                         khaoz_render_refusal* refusal) {
    return create(renderer, KHAOZ_ASSETS_SKINNED_MESH, desc, mesh, refusal, &asset_store::create_skinned_mesh);
}

// The ABI checks the owner and kind of both handles.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_assets_skinned_mesh_set_bounds(khaoz_renderer_token renderer,
                                                             khaoz_render_resource_token mesh, const float bounds[4],
                                                             khaoz_render_refusal* refusal) {
    return with_assets({renderer, KHAOZ_ASSETS_SKINNED_MESH}, refusal, [&](asset_store& assets) {
        if (bounds == nullptr)
            throw asset_failure{KHAOZ_ERROR_INVALID_ARGUMENT,
                                KHAOZ_ASSETS_REASON_DESCRIPTOR_FIELD,
                                "A skinned mesh needs a bounding sphere",
                                {1, 0, KHAOZ_ASSETS_BOUNDS}};
        assets.set_skinned_bounds(mesh, {{bounds[0], bounds[1], bounds[2]}, bounds[3]});
    });
}

// The public C ABI fixes the argument order and representation.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_assets_set_anisotropy(khaoz_renderer_token renderer, int32_t requested,
                                                    khaoz_render_resource_token* retired,
                                                    khaoz_render_refusal* refusal) {
    if (retired == nullptr)
        return output_required(renderer, refusal);
    *retired = 0;
    return with_assets({renderer, KHAOZ_ASSETS_SAMPLING_RETIREMENT}, refusal,
                       [&](asset_store& assets) { *retired = assets.set_anisotropy(requested); });
}

// The public C ABI fixes the argument order and representation.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_assets_mesh_unpublish(khaoz_renderer_token renderer, khaoz_render_resource_token mesh,
                                                    khaoz_render_refusal* refusal) {
    const auto kind =
        khaoz::render::asset_kind(mesh) == KHAOZ_ASSETS_SKINNED_MESH ? KHAOZ_ASSETS_SKINNED_MESH : KHAOZ_ASSETS_MESH;
    return with_assets({renderer, static_cast<uint32_t>(kind)}, refusal,
                       [&](asset_store& assets) { assets.unpublish_mesh(mesh); });
}

// The ABI checks the owner and kind of both handles.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_assets_mesh_attach_water_domain(khaoz_renderer_token renderer,
                                                              khaoz_render_resource_token mesh, const void* domain,
                                                              uint32_t domain_bytes, khaoz_render_refusal* refusal) {
    return with_assets({renderer, KHAOZ_ASSETS_MESH}, refusal,
                       [&](asset_store& assets) { assets.attach_water_domain(mesh, domain, domain_bytes); });
}

khaoz_status KHAOZ_CALL khaoz_assets_grade_look_create(khaoz_renderer_token renderer,
                                                       const khaoz_assets_grade_look_desc* desc,
                                                       khaoz_render_resource_token* look,
                                                       khaoz_render_refusal* refusal) {
    return create(renderer, KHAOZ_ASSETS_GRADE_LOOK, desc, look, refusal, &asset_store::create_grade_look);
}

// The ABI checks the owner and kind of both handles.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_assets_grade_look_unpublish(khaoz_renderer_token renderer,
                                                          khaoz_render_resource_token look,
                                                          khaoz_render_refusal* refusal) {
    return with_assets({renderer, KHAOZ_ASSETS_GRADE_LOOK}, refusal,
                       [&](asset_store& assets) { assets.unpublish_grade_look(look); });
}

// The ABI checks the owner and kind of both handles.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_assets_grade_look_read_atlas(khaoz_renderer_token renderer,
                                                           khaoz_render_resource_token look, void* pixels,
                                                           uint32_t pixel_bytes, khaoz_render_refusal* refusal) {
    return with_assets({renderer, KHAOZ_ASSETS_GRADE_LOOK}, refusal,
                       [&](asset_store& assets) { assets.read_grade_atlas(look, pixels, pixel_bytes); });
}

khaoz_status KHAOZ_CALL khaoz_assets_water_optics_create(khaoz_renderer_token renderer,
                                                         const khaoz_assets_water_optics_desc* desc,
                                                         khaoz_render_resource_token* field,
                                                         khaoz_render_refusal* refusal) {
    return create(renderer, KHAOZ_ASSETS_WATER_OPTICS, desc, field, refusal, &asset_store::create_water_optics);
}

khaoz_status KHAOZ_CALL khaoz_assets_water_bathymetry_create(khaoz_renderer_token renderer,
                                                             const khaoz_assets_water_bathymetry_desc* desc,
                                                             khaoz_render_resource_token* field,
                                                             khaoz_render_refusal* refusal) {
    return create(renderer, KHAOZ_ASSETS_WATER_BATHYMETRY, desc, field, refusal, &asset_store::create_water_bathymetry);
}

khaoz_status KHAOZ_CALL khaoz_assets_water_spectrum_create(khaoz_renderer_token renderer,
                                                           const khaoz_assets_water_spectrum_desc* desc,
                                                           khaoz_render_resource_token* field,
                                                           khaoz_render_refusal* refusal) {
    return create(renderer, KHAOZ_ASSETS_WATER_SPECTRUM, desc, field, refusal, &asset_store::create_water_spectrum);
}

// The ABI checks the owner and kind of both handles.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_assets_water_field_unpublish(khaoz_renderer_token renderer,
                                                           khaoz_render_resource_token field,
                                                           khaoz_render_refusal* refusal) {
    return with_assets({renderer, static_cast<uint32_t>(water_field_store::kind_of(field))}, refusal,
                       [&](asset_store& assets) { assets.water_fields().unpublish(field); });
}

// The ABI checks the owner and kind of both handles.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_assets_water_field_read(khaoz_renderer_token renderer, khaoz_render_resource_token field,
                                                      void* pixels, uint32_t pixel_bytes,
                                                      khaoz_render_refusal* refusal) {
    return with_assets({renderer, static_cast<uint32_t>(water_field_store::kind_of(field))}, refusal,
                       [&](asset_store& assets) { assets.water_fields().read(field, pixels, pixel_bytes); });
}

khaoz_status KHAOZ_CALL khaoz_assets_interior_field_create(khaoz_renderer_token renderer,
                                                           const khaoz_assets_interior_field_desc* desc,
                                                           khaoz_render_resource_token* field,
                                                           khaoz_render_refusal* refusal) {
    return create(renderer, KHAOZ_ASSETS_INTERIOR_FIELD, desc, field, refusal, &asset_store::create_interior_field);
}

khaoz_status KHAOZ_CALL khaoz_assets_texture_array_create(khaoz_renderer_token renderer,
                                                          const khaoz_assets_texture_array_desc* desc,
                                                          khaoz_render_resource_token* array,
                                                          khaoz_render_refusal* refusal) {
    return create(renderer, KHAOZ_ASSETS_TEXTURE_ARRAY, desc, array, refusal, &asset_store::create_texture_array);
}

khaoz_status KHAOZ_CALL khaoz_assets_ground_material_create(khaoz_renderer_token renderer,
                                                            const khaoz_assets_ground_material_desc* desc,
                                                            khaoz_render_resource_token* material,
                                                            khaoz_render_refusal* refusal) {
    return create(renderer, KHAOZ_ASSETS_GROUND_MATERIAL, desc, material, refusal,
                  &asset_store::create_ground_material);
}

// The ABI checks the owner and kind of both handles.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_assets_interior_field_unpublish(khaoz_renderer_token renderer,
                                                              khaoz_render_resource_token field,
                                                              khaoz_render_refusal* refusal) {
    return with_assets({renderer, KHAOZ_ASSETS_INTERIOR_FIELD}, refusal,
                       [&](asset_store& assets) { assets.interior_fields().unpublish(field); });
}

// The ABI checks the owner and kind of both handles.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_assets_ground_material_unpublish(khaoz_renderer_token renderer,
                                                               khaoz_render_resource_token material,
                                                               khaoz_render_refusal* refusal) {
    return with_assets({renderer, KHAOZ_ASSETS_GROUND_MATERIAL}, refusal,
                       [&](asset_store& assets) { assets.ground().unpublish(material); });
}

// The ABI checks the owner and kind of both handles.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_assets_interior_field_read(khaoz_renderer_token renderer,
                                                         khaoz_render_resource_token field, void* pixels,
                                                         uint32_t pixel_bytes, khaoz_render_refusal* refusal) {
    return with_assets({renderer, KHAOZ_ASSETS_INTERIOR_FIELD}, refusal,
                       [&](asset_store& assets) { assets.interior_fields().read(field, pixels, pixel_bytes); });
}

// The ABI checks the owner and kind of both handles.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_assets_ground_read(khaoz_renderer_token renderer, khaoz_render_resource_token asset,
                                                 void* bytes, uint32_t byte_count, khaoz_render_refusal* refusal) {
    const auto kind = khaoz::render::asset_kind(asset) == KHAOZ_ASSETS_TEXTURE_ARRAY ? KHAOZ_ASSETS_TEXTURE_ARRAY
                                                                                     : KHAOZ_ASSETS_GROUND_MATERIAL;
    return with_assets({renderer, static_cast<uint32_t>(kind)}, refusal,
                       [&](asset_store& assets) { assets.read_ground(asset, bytes, byte_count); });
}

// The ABI checks the owner and kind of both handles.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_assets_texture_array_read_level(khaoz_renderer_token renderer,
                                                              khaoz_render_resource_token array, uint32_t level,
                                                              uint32_t layer, void* pixels, uint32_t pixel_bytes,
                                                              khaoz_render_refusal* refusal) {
    return with_assets({renderer, KHAOZ_ASSETS_TEXTURE_ARRAY}, refusal, [&](asset_store& assets) {
        assets.read_array_level(array, {.level = level, .layer = layer}, pixels, pixel_bytes);
    });
}

khaoz_status KHAOZ_CALL khaoz_assets_foliage_batch_create(khaoz_renderer_token renderer,
                                                          const khaoz_assets_foliage_batch_desc* desc,
                                                          khaoz_render_resource_token* batch,
                                                          khaoz_render_refusal* refusal) {
    return create(renderer, KHAOZ_ASSETS_FOLIAGE_BATCH, desc, batch, refusal, &asset_store::create_foliage_batch);
}

// The ABI checks the owner and kind of both handles.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_assets_foliage_batch_unpublish(khaoz_renderer_token renderer,
                                                             khaoz_render_resource_token batch,
                                                             khaoz_render_refusal* refusal) {
    return with_assets({renderer, KHAOZ_ASSETS_FOLIAGE_BATCH}, refusal,
                       [&](asset_store& assets) { assets.foliage().unpublish(batch); });
}

khaoz_status KHAOZ_CALL khaoz_assets_staged_begin(khaoz_renderer_token renderer, const khaoz_assets_staged_desc* desc,
                                                  khaoz_render_resource_token* asset, khaoz_render_refusal* refusal) {
    const auto kind = desc != nullptr && desc->size == sizeof(*desc) ? desc->kind : 0u;
    return create(renderer, kind, desc, asset, refusal, &asset_store::begin_staged);
}

// The ABI checks the owner and kind of both handles.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_assets_staged_write(khaoz_renderer_token renderer, khaoz_render_resource_token asset,
                                                  const khaoz_assets_write_desc* range, khaoz_render_refusal* refusal) {
    return with_asset(renderer, asset, refusal,
                      [&](asset_store& assets) { assets.staged().write(asset, require_descriptor(range)); });
}

// The ABI checks the owner and kind of both handles.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_assets_staged_submit(khaoz_renderer_token renderer, khaoz_render_resource_token transfer,
                                                   const khaoz_render_resource_token* textures, uint32_t texture_count,
                                                   khaoz_render_refusal* refusal) {
    return with_assets({renderer, KHAOZ_ASSETS_TRANSFER}, refusal, [&](asset_store& assets) {
        require_field(textures != nullptr || texture_count == 0, KHAOZ_ASSETS_REFERENCE, 1, 0);
        assets.staged().submit(transfer, {textures, texture_count});
    });
}

// The ABI checks the owner and kind of both handles.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_assets_staged_ready(khaoz_renderer_token renderer, khaoz_render_resource_token transfer,
                                                  uint32_t* ready, khaoz_render_refusal* refusal) {
    if (ready == nullptr)
        return output_required(renderer, refusal);
    *ready = 0;
    return with_assets({renderer, KHAOZ_ASSETS_TRANSFER}, refusal,
                       [&](asset_store& assets) { *ready = static_cast<uint32_t>(assets.staged().ready(transfer)); });
}

// The ABI checks the owner and kind of both handles.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_assets_staged_publish(khaoz_renderer_token renderer, khaoz_render_resource_token asset,
                                                    const khaoz_assets_publish_desc* desc,
                                                    khaoz_render_refusal* refusal) {
    return with_asset(renderer, asset, refusal,
                      [&](asset_store& assets) { assets.publish_staged(asset, require_descriptor(desc)); });
}

// The ABI checks the owner and kind of both handles.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_assets_stream_read(khaoz_renderer_token renderer, khaoz_render_resource_token asset,
                                                 uint32_t stream, void* bytes, uint32_t byte_count,
                                                 khaoz_render_refusal* refusal) {
    return with_asset(renderer, asset, refusal,
                      [&](asset_store& assets) { assets.read_stream(asset, stream, bytes, byte_count); });
}

khaoz_status KHAOZ_CALL khaoz_assets_release(khaoz_renderer_token renderer, khaoz_render_resource_token resource,
                                             khaoz_render_refusal* refusal) {
    return with_state({renderer, khaoz::render::asset_kind(resource)}, refusal, [&](renderer_state& state) {
        const auto water = state.assets.water_resource(resource);
        const auto texture = state.assets.texture(resource);
        state.assets.release(resource);
        if (water != 0)
            state.recording.release_sets_naming(water);
        if (texture)
            state.recording.release_sets_naming(texture->image.id());
    });
}
