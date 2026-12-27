#include "read_context.hpp"
#include "uri.hpp"

#include <array>

namespace khaoz::render::gltf {
namespace {

constexpr std::array<std::string_view, 7> image_media{"application/gltf-buffer",
                                                      "application/octet-stream",
                                                      "image/jpeg",
                                                      "image/png",
                                                      "image/vnd-ms.dds",
                                                      "image/webp",
                                                      "image/ktx2"};

bool same_ignoring_case(std::string_view text, std::string_view upper) noexcept {
    if (text.size() != upper.size())
        return false;
    for (std::size_t index = 0; index < text.size(); ++index) {
        const char here = text[index];
        const char raised = here >= 'a' && here <= 'z' ? static_cast<char>(here - 'a' + 'A') : here;
        if (raised != upper[index])
            return false;
    }
    return true;
}

image_row read_image(json_node entry, read_context& context, subject at) {
    image_row row;
    row.name = label_of(entry, "name", at);
    row.mime_type = label_of(entry, "mimeType", at);
    row.view = optional_index<view_index>(entry, "bufferView", context.sizes.views, at);
    // The bytes of a uri win over those of a view, which is still checked, as the loader of today does.
    if (const std::optional<std::string_view> uri = uri_of(entry, at)) {
        if (is_data_uri(*uri)) {
            row.source.origin = byte_origin::data_uri;
            row.source.data = decode_data_uri(*uri, image_media, at);
        } else {
            row.source = external_source(*uri, context, at);
            row.uri = *uri;
        }
    } else if (row.view) {
        row.source.origin = byte_origin::view;
    }
    return row;
}

std::optional<image_index> override_source(json_node extensions, std::string_view name, const read_context& context,
                                           subject at) {
    const auto body = member(extensions, name);
    if (!body)
        return std::nullopt;
    require_object(*body, at);
    return optional_index<image_index>(*body, "source", context.sizes.images, at);
}

texture_row read_texture(json_node entry, const read_context& context, subject at) {
    texture_row row;
    row.source = optional_index<image_index>(entry, "source", context.sizes.images, at);
    row.sampler = optional_index<sampler_index>(entry, "sampler", context.sizes.samplers, at);
    if (const auto extensions = member(entry, "extensions")) {
        require_object(*extensions, at);
        row.dds = override_source(*extensions, "MSFT_texture_dds", context, at);
        row.webp = override_source(*extensions, "EXT_texture_webp", context, at);
        row.ktx2 = override_source(*extensions, "KHR_texture_basisu", context, at);
    }
    return row;
}

texture_sampler_row read_sampler(json_node entry, subject at) {
    texture_sampler_row row;
    if (const auto mag = member(entry, "magFilter"))
        row.mag_filter = to_u32(*mag, at);
    if (const auto min = member(entry, "minFilter"))
        row.min_filter = to_u32(*min, at);
    row.wrap_s = u32_or(entry, "wrapS", row.wrap_s, at);
    row.wrap_t = u32_or(entry, "wrapT", row.wrap_t, at);
    return row;
}

// The texture an object of a material names, and nothing without the object.
std::optional<texture_index> texture_of(json_node material, std::string_view name, const read_context& context,
                                        subject at) {
    const auto info = member(material, name);
    if (!info)
        return std::nullopt;
    require_object(*info, at);
    return index_or_first<texture_index>(*info, "index", context.sizes.textures, at);
}

// The ranges the loader of today holds the factors of the tables to, both ends included.
void require_range(bool inside, material_value which, subject at) {
    if (!inside)
        refuse(refusal_reason::material_value_out_of_range, at, static_cast<std::uint64_t>(which));
}

float narrowed_or(json_node object, std::string_view name, float fallback, const read_context& context, subject at) {
    const auto value = member(object, name);
    return value ? context.numbers.to_narrowed(*value, at) : fallback;
}

void read_metallic_roughness(json_node pbr, material_row& row, const read_context& context, subject at) {
    require_object(pbr, at);
    row.metallic_roughness = true;
    if (const auto factor = member(pbr, "baseColorFactor")) {
        context.numbers.to_floats(*factor, row.base_color_factor, at);
        for (std::size_t index = 0; index < row.base_color_factor.size(); ++index) {
            const float value = row.base_color_factor[index];
            require_range(value >= 0 && value <= 1, static_cast<material_value>(index), at);
        }
    }
    if (const auto factor = member(pbr, "metallicFactor")) {
        // The double of the text is held to the range, not the float it narrows to.
        const double value = context.numbers.to_double(*factor, at);
        require_range(value >= 0 && value <= 1, material_value::metallic, at);
        row.metallic_factor = number_reader::narrow(value, at);
    }
    row.roughness_factor = narrowed_or(pbr, "roughnessFactor", 1, context, at);
    row.base_color_texture = texture_of(pbr, "baseColorTexture", context, at);
    row.metallic_roughness_texture = texture_of(pbr, "metallicRoughnessTexture", context, at);
}

alpha_mode alpha_of(json_node value, subject at) {
    const std::string_view text = to_text(value, at);
    if (same_ignoring_case(text, "OPAQUE"))
        return alpha_mode::opaque;
    if (same_ignoring_case(text, "MASK"))
        return alpha_mode::mask;
    if (same_ignoring_case(text, "BLEND"))
        return alpha_mode::blend;
    refuse(refusal_reason::json_unknown_value, at);
}

material_row read_material(json_node entry, const read_context& context, subject at) {
    material_row row;
    row.name = label_of(entry, "name", at);
    if (const auto pbr = member(entry, "pbrMetallicRoughness"))
        read_metallic_roughness(*pbr, row, context, at);
    row.normal_texture = texture_of(entry, "normalTexture", context, at);
    if (const auto normal = member(entry, "normalTexture"))
        row.normal_scale = narrowed_or(*normal, "scale", 1, context, at);
    row.occlusion_texture = texture_of(entry, "occlusionTexture", context, at);
    if (const auto occlusion = member(entry, "occlusionTexture"))
        row.occlusion_strength = narrowed_or(*occlusion, "strength", 1, context, at);
    row.emissive_texture = texture_of(entry, "emissiveTexture", context, at);
    if (const auto factor = member(entry, "emissiveFactor"))
        context.numbers.to_floats(*factor, row.emissive_factor, at);
    if (const auto mode = member(entry, "alphaMode"))
        row.alpha = alpha_of(*mode, at);
    row.alpha_cutoff = narrowed_or(entry, "alphaCutoff", 0.5F, context, at);
    if (const auto two_sided = member(entry, "doubleSided"))
        row.double_sided = to_bool(*two_sided, at);
    if (const auto extensions = member(entry, "extensions")) {
        require_object(*extensions, at);
        row.extended = extensions->size() != 0;
        if (const auto strength = member(*extensions, "KHR_materials_emissive_strength")) {
            require_object(*strength, at);
            row.emissive_strength = 1.0F;
            if (const auto factor = member(*strength, "emissiveStrength")) {
                const double value = context.numbers.to_double(*factor, at);
                require_range(value >= 0, material_value::emissive_strength, at);
                row.emissive_strength = number_reader::narrow(value, at);
            }
        }
    }
    return row;
}

} // namespace

void read_surfaces(json_node root, read_context& context) {
    document_tables& tables = context.document.tables;
    for_each_row(root, "images", gltf_table::images,
                 [&](json_node entry, subject at) { tables.images.push_back(read_image(entry, context, at)); });
    for_each_row(root, "samplers", gltf_table::samplers,
                 [&](json_node entry, subject at) { tables.samplers.push_back(read_sampler(entry, at)); });
    for_each_row(root, "textures", gltf_table::textures,
                 [&](json_node entry, subject at) { tables.textures.push_back(read_texture(entry, context, at)); });
    for_each_row(root, "materials", gltf_table::materials,
                 [&](json_node entry, subject at) { tables.materials.push_back(read_material(entry, context, at)); });
}

} // namespace khaoz::render::gltf
