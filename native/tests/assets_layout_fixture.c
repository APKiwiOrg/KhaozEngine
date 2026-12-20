#include "khaoz/khaoz_assets.h"

#include <stddef.h>

KHAOZ_API uint32_t KHAOZ_CALL khaoz_test_assets_abi_layout(uint32_t member) {
    static const uint32_t layout[] = {
        sizeof(khaoz_assets_texture_desc),
        offsetof(khaoz_assets_texture_desc, size),
        offsetof(khaoz_assets_texture_desc, version),
        offsetof(khaoz_assets_texture_desc, width),
        offsetof(khaoz_assets_texture_desc, height),
        offsetof(khaoz_assets_texture_desc, format),
        offsetof(khaoz_assets_texture_desc, mip_policy),
        offsetof(khaoz_assets_texture_desc, pixels),
        offsetof(khaoz_assets_texture_desc, pixel_bytes),
        sizeof(khaoz_assets_material_desc),
        offsetof(khaoz_assets_material_desc, size),
        offsetof(khaoz_assets_material_desc, version),
        offsetof(khaoz_assets_material_desc, albedo),
        offsetof(khaoz_assets_material_desc, alpha_cutoff),
        offsetof(khaoz_assets_material_desc, emissive_factor),
        offsetof(khaoz_assets_material_desc, normal),
        offsetof(khaoz_assets_material_desc, roughness),
        offsetof(khaoz_assets_material_desc, emissive),
        sizeof(khaoz_assets_mesh_desc),
        offsetof(khaoz_assets_mesh_desc, size),
        offsetof(khaoz_assets_mesh_desc, version),
        offsetof(khaoz_assets_mesh_desc, material),
        offsetof(khaoz_assets_mesh_desc, caller_key),
        offsetof(khaoz_assets_mesh_desc, vertex_count),
        offsetof(khaoz_assets_mesh_desc, vertex_stride),
        offsetof(khaoz_assets_mesh_desc, vertices),
        offsetof(khaoz_assets_mesh_desc, vertex_bytes),
        offsetof(khaoz_assets_mesh_desc, outline_stride),
        offsetof(khaoz_assets_mesh_desc, outline_normals),
        offsetof(khaoz_assets_mesh_desc, outline_bytes),
        offsetof(khaoz_assets_mesh_desc, index_count),
        offsetof(khaoz_assets_mesh_desc, indices),
        offsetof(khaoz_assets_mesh_desc, index_bytes),
        offsetof(khaoz_assets_mesh_desc, index_format),
        sizeof(khaoz_assets_grade_look_desc),
        offsetof(khaoz_assets_grade_look_desc, size),
        offsetof(khaoz_assets_grade_look_desc, version),
        offsetof(khaoz_assets_grade_look_desc, caller_key),
        offsetof(khaoz_assets_grade_look_desc, pixels),
        offsetof(khaoz_assets_grade_look_desc, pixel_bytes),
    };
    return member < sizeof(layout) / sizeof(layout[0]) ? layout[member] : UINT32_MAX;
}
