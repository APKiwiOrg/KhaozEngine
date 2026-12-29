#include "gltf_surfaces.hpp"

#include "gltf_abi.hpp"
#include "materials.hpp"

#include <algorithm>
#include <cstddef>
#include <vector>

namespace khaoz::render::gltf::ffi {
namespace {

uint32_t index_of(auto index) noexcept { return index ? index->get() : KHAOZ_GLTF_NONE; }

const uint8_t* encoded_bytes(const void* bytes) noexcept { return static_cast<const uint8_t*>(bytes); }

khaoz_gltf_image surface_image(const document_tables& tables, const image_row& image, byte_view bytes,
                               uint64_t binary_offset) {
    khaoz_gltf_image result{};
    result.origin = static_cast<uint32_t>(image.source.origin);
    result.file = KHAOZ_GLTF_NONE;
    result.length = bytes.size();
    const auto* source = &image.source;
    if (source->origin == byte_origin::view && image.view) {
        const auto& view = tables.views[image.view->get()];
        source = &tables.buffers[view.buffer.get()].source;
        result.offset = view.offset;
    }
    switch (source->origin) {
    case byte_origin::binary_chunk:
        result.source = KHAOZ_GLTF_IMAGE_SOURCE_MODEL;
        result.offset += binary_offset;
        break;
    case byte_origin::external:
        result.source = KHAOZ_GLTF_IMAGE_SOURCE_EXTERNAL;
        result.file = static_cast<uint32_t>(source->request);
        if (image.source.origin == byte_origin::external) {
            result.uri = encoded_bytes(image.uri.data());
            result.uri_length = static_cast<uint32_t>(image.uri.size());
        }
        break;
    case byte_origin::data_uri:
        result.source = KHAOZ_GLTF_IMAGE_SOURCE_OWNED;
        result.owned = encoded_bytes(source->data.data());
        break;
    case byte_origin::none:
    case byte_origin::view:
        break;
    }
    return result;
}

khaoz_gltf_material surface_material(const loaded_document& document, uint32_t index) {
    const auto& materials = document.tables.materials;
    const auto& row = materials[index];
    const auto record = material_record_of(document, material_index::check(index, materials.size(), {}));
    khaoz_gltf_material result{index_of(record.base_color),
                               index_of(record.normal),
                               index_of(record.metallic_roughness),
                               index_of(record.emissive),
                               record.alpha_cutoff,
                               {},
                               {},
                               row.metallic_roughness ? 1U : 0U,
                               record.textured};
    std::ranges::copy(record.emissive_factor, result.emissive_factor);
    std::ranges::copy(row.base_color_factor, result.base_color_factor);
    return result;
}

} // namespace

void read_surfaces(const loaded_document& document, uint64_t binary_offset, std::span<khaoz_gltf_image> images,
                   std::span<khaoz_gltf_material> materials, khaoz_gltf_surface_counts& counts) {
    work_count work;
    counts = {static_cast<uint32_t>(document.images.size()), static_cast<uint32_t>(document.tables.materials.size()),
              index_of(single_material(document, work))};
    check_capacity(static_cast<uint32_t>(images.size()), counts.images);
    check_capacity(static_cast<uint32_t>(materials.size()), counts.materials);
    std::vector<khaoz_gltf_material> checked_materials;
    checked_materials.reserve(counts.materials);
    for (uint32_t index = 0; index < counts.materials; ++index)
        checked_materials.push_back(surface_material(document, index));
    for (uint32_t index = 0; index < counts.images; ++index)
        images[index] =
            surface_image(document.tables, document.tables.images[index], document.images[index], binary_offset);
    std::ranges::copy(checked_materials, materials.begin());
}

} // namespace khaoz::render::gltf::ffi
