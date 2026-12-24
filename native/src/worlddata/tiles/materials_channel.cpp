#include "materials_channel.hpp"

#include "row_codec.hpp"
#include "row_tally.hpp"

#include <cstdint>
#include <memory>
#include <optional>
#include <vector>

namespace khaoz::worlddata::tiles {
namespace {

struct material_rows {
    std::vector<material_row> rows;
    std::vector<std::uint8_t> text;
    materials_channel channel{};

    material_rows() = default;
    material_rows(const material_rows&) = delete;
    material_rows& operator=(const material_rows&) = delete;
};

using text_tally = row_tally<std::uint8_t>;

text_range add_text(text_tally& text, const nullable_manifest_text& value) {
    if (!value)
        return {};
    const auto units = required_row(ordinal_key(*value));
    const text_range range{row_codec::narrow(text.size()), row_codec::narrow(units.size() * 2), true};
    add_utf16le(text, units);
    return range;
}

optional_scalar scalar_of(std::optional<float> value) { return {value.value_or(0.0F), value.has_value()}; }

material_row row_of(text_tally& text, const catalog_material& material) {
    material_row row{};
    row.key = material.key;
    row.id = material.id;
    row.kind = material.kind;
    row.name = add_text(text, material.name);
    row.color = add_text(text, material.color);
    row.texture = add_text(text, material.texture);
    row.normal_texture = add_text(text, material.normal_texture);
    row.roughness_texture = add_text(text, material.roughness_texture);
    row.height_texture = add_text(text, material.height_texture);
    row.source_name = add_text(text, material.source_name);
    row.is_file = material.is_file;
    row.texture_repeats_per_metre = scalar_of(material.tiles_per_metre);
    row.height_blend_sharpness = scalar_of(material.height_blend_sharpness);
    row.tiling = material.tiling;
    if (const auto& feather = material.feather) {
        row.has_feather = true;
        row.feather_width_metres = scalar_of(feather->width_metres);
        row.feather_breakup = scalar_of(feather->breakup);
    }
    if (const auto& steep = material.steep) {
        row.has_steep = true;
        row.steep_material_key = steep->material;
        row.steep_from_degrees = scalar_of(steep->from_degrees);
        row.steep_to_degrees = scalar_of(steep->to_degrees);
    }
    return row;
}

} // namespace

std::shared_ptr<const materials_channel> build_materials_channel(const product_view& view, std::uint64_t generation) {
    const auto& catalog = *view.catalog;
    const auto built = std::make_shared<material_rows>();
    built->rows.reserve(catalog.materials.size());
    text_tally text(built->text);
    for (const auto& [key, place] : catalog.material_index)
        built->rows.push_back(row_of(text, catalog.materials.at(place)));
    built->text.shrink_to_fit();
    built->channel = {generation, built->rows, built->text};
    return {built, &built->channel};
}

} // namespace khaoz::worlddata::tiles
