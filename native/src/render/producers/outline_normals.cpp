#include "outline_normals.hpp"

#include "khaoz/khaoz_assets.h"

namespace khaoz::render::producers {

static_assert(sizeof(xyz) == 3 * sizeof(float));

khaoz_status build_outline_normals(std::span<const model_vertex> vertices, std::span<const std::uint32_t> indices,
                                   std::vector<xyz>& into) {
    into.resize(vertices.size());
    if (vertices.empty())
        return KHAOZ_OK;
    khaoz_assets_outline_part part{};
    part.vertices = vertices.data();
    part.vertex_bytes = vertices.size_bytes();
    part.vertex_count = static_cast<std::uint32_t>(vertices.size());
    part.vertex_stride = sizeof(model_vertex);
    part.indices = indices.data();
    part.index_bytes = indices.size_bytes();
    part.index_count = static_cast<std::uint32_t>(indices.size());
    part.normals = &into.data()->x;
    part.normal_bytes = into.size() * sizeof(xyz);
    khaoz_assets_outline_desc desc{};
    desc.size = sizeof(desc);
    desc.version = KHAOZ_ASSETS_DESCRIPTOR_VERSION;
    desc.parts = &part;
    desc.part_count = 1;
    return khaoz_assets_outline_normals(&desc);
}

} // namespace khaoz::render::producers
