#include "water_fields.hpp"

#include "asset_checks.hpp"
#include "gfx/readback.hpp"

#include <cstring>

namespace khaoz::render {
namespace {

constexpr uint32_t smallest_side = 2;

void require_side(uint32_t side, khaoz_assets_field field) {
    require_field(side >= smallest_side, field, smallest_side, side);
    require_field(side <= KHAOZ_ASSETS_WATER_FIELD_MAX_SIDE, field, KHAOZ_ASSETS_WATER_FIELD_MAX_SIDE, side);
}

uint32_t packed_bytes(const gfx::texture_desc& image) noexcept {
    return image.width * image.height * (image.format == gfx::pixel_format::r32_float ? 4U : 8U);
}

} // namespace

khaoz_assets_kind water_field_store::kind_of(resource_token token) noexcept {
    return asset_kind(token) == KHAOZ_ASSETS_WATER_BATHYMETRY ? KHAOZ_ASSETS_WATER_BATHYMETRY
                                                              : KHAOZ_ASSETS_WATER_OPTICS;
}

resource_token water_field_store::create(const khaoz_assets_water_optics_desc& desc) {
    require_side(desc.width, KHAOZ_ASSETS_WIDTH);
    require_side(desc.height, KHAOZ_ASSETS_HEIGHT);
    require_field(desc.mode == KHAOZ_ASSETS_WATER_OPTICS_BILINEAR || desc.mode == KHAOZ_ASSETS_WATER_OPTICS_TRIANGLES,
                  KHAOZ_ASSETS_MODE, KHAOZ_ASSETS_WATER_OPTICS_TRIANGLES, desc.mode);
    return add({{KHAOZ_ASSETS_WATER_OPTICS, desc.caller_key},
                {desc.width, desc.height, gfx::pixel_format::r32_float, gfx::texture_usage::sampled},
                desc.mode,
                desc.pixels,
                desc.pixel_bytes});
}

resource_token water_field_store::create(const khaoz_assets_water_bathymetry_desc& desc) {
    require_side(desc.resolution, KHAOZ_ASSETS_WIDTH);
    return add({{KHAOZ_ASSETS_WATER_BATHYMETRY, desc.caller_key},
                {desc.resolution, desc.resolution, gfx::pixel_format::rgba16_float, gfx::texture_usage::sampled},
                0,
                desc.pixels,
                desc.pixel_bytes});
}

resource_token water_field_store::add(const texel_source& source) {
    const auto& [kind, caller_key] = source.name;
    const auto& image = source.description;
    require_field(caller_key != 0, KHAOZ_ASSETS_CALLER_KEY, 1, caller_key);
    require_stream(source.pixels, source.pixel_bytes, packed_bytes(image), KHAOZ_ASSETS_PIXELS,
                   KHAOZ_ASSETS_PIXEL_BYTES);
    const auto token = next_asset_token(kind);
    const auto [name, inserted] = names_.try_emplace(source.name, token);
    if (!inserted)
        throw asset_failure{KHAOZ_ERROR_INVALID_ARGUMENT,
                            KHAOZ_ASSETS_REASON_DUPLICATE_KEY,
                            "The caller key already names a live water field",
                            {0, caller_key}};
    try {
        auto texels = gpu_.create_texture(image);
        gpu_.upload_texture(texels.borrow(), {image.width, image.height}, byte_span(source.pixels, source.pixel_bytes));
        fields_.emplace(token, entry{std::move(texels), image, source.name, source.mode});
    } catch (...) {
        names_.erase(name);
        throw;
    }
    return token;
}

void water_field_store::forget_name(const entry& field, resource_token token) {
    const auto found = names_.find(field.name);
    if (found != names_.end() && found->second == token)
        names_.erase(found);
}

void water_field_store::unpublish(resource_token token) {
    forget_name(require_entry(fields_, token, kind_of(token))->second, token);
}

void water_field_store::release(resource_token token) {
    const auto found = require_live_entry(token, fields_);
    found->second.texels.reset();
    forget_name(found->second, token);
    fields_.erase(found);
}

void water_field_store::read(resource_token token, void* pixels, uint32_t pixel_bytes) const {
    const auto& field = require_entry(fields_, token, kind_of(token))->second;
    require_stream(pixels, pixel_bytes, packed_bytes(field.description), KHAOZ_ASSETS_PIXELS, KHAOZ_ASSETS_PIXEL_BYTES);
    const auto read_back = field.description.format == gfx::pixel_format::r32_float ? gfx::read_r32 : gfx::read_rgba;
    const auto image = read_back(gpu_, field.texels.borrow(), field.description);
    std::memcpy(pixels, image.data(), image.size());
}

std::optional<water_field> water_field_store::find(khaoz_assets_kind kind, uint64_t caller_key) const noexcept {
    const auto name = names_.find({kind, caller_key});
    if (name == names_.end())
        return std::nullopt;
    const auto field = fields_.find(name->second);
    if (field == fields_.end())
        return std::nullopt;
    const auto& [texels, description, _, mode] = field->second;
    return water_field{field->first, texels.borrow(), {description.width, description.height, mode}};
}

water_field_lookup water_field_store::lookup() const noexcept {
    return {this,
            [](const void* store, khaoz_assets_kind kind, uint64_t key) noexcept -> std::optional<water_field_facts> {
                const auto field = static_cast<const water_field_store*>(store)->find(kind, key);
                return field ? std::optional{field->facts} : std::nullopt;
            }};
}

void water_field_store::abandon() noexcept {
    for (auto& [_, field] : fields_)
        field.texels.abandon();
}

void water_field_store::clear() noexcept {
    names_.clear();
    fields_.clear();
}

} // namespace khaoz::render
