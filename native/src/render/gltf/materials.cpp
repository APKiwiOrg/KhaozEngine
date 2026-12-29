#include "materials.hpp"

#include "common/fp_scope.hpp"
#include "finite.hpp"
#include "image_sniff.hpp"
#include "khaoz/khaoz_gltf.h"

#include <cstdint>
#include <utility>

namespace khaoz::render::gltf {
namespace {

std::optional<image_index> named_image(const loaded_document& document, const texture_row& texture) noexcept {
    const auto& tables = document.tables;
    const std::array overrides{std::pair{texture.dds, tables.required_dds},
                               std::pair{texture.webp, tables.required_webp},
                               std::pair{texture.ktx2, tables.required_ktx2}};
    for (const auto& [image, required] : overrides) {
        if (!image)
            continue;
        if (!required && texture.source &&
            sniff_image(document.images[image->get()].bytes()) == image_kind::unreadable &&
            holds_image(document.images[texture.source->get()].bytes()))
            return texture.source;
        return image;
    }
    return texture.source;
}

std::optional<image_index> channel_image(const loaded_document& document, std::optional<texture_index> texture,
                                         uint32_t bit, uint32_t& textured) {
    if (!texture)
        return std::nullopt;
    textured |= bit;
    const auto image = named_image(document, document.tables.textures[texture->get()]);
    if (!image || !holds_image(document.images[image->get()].bytes()))
        return std::nullopt;
    return image;
}

std::int32_t header_word(std::span<const std::byte> bytes, std::size_t offset) noexcept {
    std::uint32_t value = 0;
    for (std::size_t index = 0; index < 4; ++index)
        value |= std::to_integer<std::uint32_t>(bytes[offset + index]) << (8 * index);
    return static_cast<std::int32_t>(value);
}

// SharpGLTF reads a header of 48 bytes and its numbers as signed. Zero passes its rule for a positive multiple.
bool valid_ktx2(std::span<const std::byte> bytes) noexcept {
    if (bytes.size() < 48 ||
        !holds_at(bytes, 0, {0xAB, 0x4B, 0x54, 0x58, 0x20, 0x32, 0x30, 0xBB, 0x0D, 0x0A, 0x1A, 0x0A}))
        return false;
    const auto block = [&](std::size_t offset) {
        const std::int32_t value = header_word(bytes, offset);
        return value >= 0 && value % 4 == 0;
    };
    return block(20) && block(24) && header_word(bytes, 28) == 0 && header_word(bytes, 44) < 3;
}

} // namespace

bool holds_image(std::span<const std::byte> bytes) noexcept {
    if (bytes.size() < 12)
        return false;
    if (sniff_image(bytes) != image_kind::unreadable || holds_at(bytes, 0, {'D', 'D', 'S', ' '}))
        return true;
    if (holds_at(bytes, 0, {'R', 'I', 'F', 'F'}) && holds_at(bytes, 8, {'W', 'E', 'B', 'P'}))
        return true;
    return valid_ktx2(bytes);
}

material_record material_record_of(const loaded_document& document, std::optional<material_index> material) {
    material_record record;
    if (!material)
        return record;
    const material_row& row = document.tables.materials[material->get()];
    const fp::FpScope scope;
    const float strength = row.emissive_strength.value_or(1.0F);
    for (std::size_t lane = 0; lane < record.emissive_factor.size(); ++lane)
        record.emissive_factor[lane] = row.emissive_factor[lane] * strength;
    if (!finite(record.emissive_factor))
        refuse(refusal_reason::arithmetic_overflow, {gltf_table::materials, material->get()});
    record.alpha_cutoff = row.alpha == alpha_mode::opaque ? 0.0F : row.alpha_cutoff;
    record.base_color =
        channel_image(document, row.base_color_texture, KHAOZ_GLTF_MATERIAL_BASE_COLOR, record.textured);
    record.normal = channel_image(document, row.normal_texture, KHAOZ_GLTF_MATERIAL_NORMAL, record.textured);
    record.metallic_roughness = channel_image(document, row.metallic_roughness_texture,
                                              KHAOZ_GLTF_MATERIAL_METALLIC_ROUGHNESS, record.textured);
    const auto emissive = channel_image(document, row.emissive_texture, KHAOZ_GLTF_MATERIAL_EMISSIVE, record.textured);
    if (record.emissive_factor != std::array<float, 3>{})
        record.emissive = emissive;
    return record;
}

std::optional<material_index> single_material(const loaded_document& document, work_count& work) {
    const auto& materials = document.tables.materials;
    for (std::uint32_t index = 0; index < materials.size(); ++index) {
        work.visit(1, {gltf_table::materials, index});
        const auto material = material_index::check(index, materials.size(), {gltf_table::materials, index});
        const auto record = material_record_of(document, material);
        if (record.base_color || record.normal || record.metallic_roughness || record.emissive)
            return material;
    }
    for (const auto& mesh : document.tables.meshes) {
        work.visit(mesh.primitives.size(), {gltf_table::meshes, 0});
        for (const auto& primitive : mesh.primitives)
            if (primitive.material)
                return primitive.material;
    }
    return std::nullopt;
}

material_image image_of(const loaded_document& document, image_index image) {
    const image_row& row = document.tables.images[image.get()];
    return {document.images[image.get()].bytes(), row.source.origin, row.uri, row.source.request};
}

} // namespace khaoz::render::gltf
