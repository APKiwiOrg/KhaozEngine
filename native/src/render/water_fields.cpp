#include "water_fields.hpp"

#include "asset_checks.hpp"
#include "gfx/readback.hpp"

#include <bit>
#include <cstring>

namespace khaoz::render {
namespace {

constexpr uint32_t smallest_side = 2;
// The amplitude of a wave number and the conjugate of its opposite's.
constexpr uint32_t wave_bytes = 4 * sizeof(float);

void require_side(uint32_t side, khaoz_assets_field field) {
    require_field(side >= smallest_side, field, smallest_side, side);
    require_field(side <= KHAOZ_ASSETS_WATER_FIELD_MAX_SIDE, field, KHAOZ_ASSETS_WATER_FIELD_MAX_SIDE, side);
}

uint32_t packed_bytes(const gfx::texture_desc& image) noexcept {
    return image.width * image.height * (image.format == gfx::pixel_format::r32_float ? 4U : 8U);
}

} // namespace

khaoz_assets_kind water_field_store::kind_of(resource_token token) noexcept {
    switch (asset_kind(token)) {
    case KHAOZ_ASSETS_WATER_BATHYMETRY:
        return KHAOZ_ASSETS_WATER_BATHYMETRY;
    case KHAOZ_ASSETS_WATER_SPECTRUM:
        return KHAOZ_ASSETS_WATER_SPECTRUM;
    default:
        return KHAOZ_ASSETS_WATER_OPTICS;
    }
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

resource_token water_field_store::create(const khaoz_assets_water_spectrum_desc& desc) {
    const uint32_t side = desc.resolution;
    require_field(side >= KHAOZ_ASSETS_WATER_SPECTRUM_MIN_SIDE && side <= KHAOZ_ASSETS_WATER_SPECTRUM_MAX_SIDE &&
                      std::has_single_bit(side),
                  KHAOZ_ASSETS_WIDTH, KHAOZ_ASSETS_WATER_SPECTRUM_MAX_SIDE, side);
    require_field(desc.cascade_count >= 1 && desc.cascade_count <= KHAOZ_ASSETS_WATER_SPECTRUM_MAX_CASCADES,
                  KHAOZ_ASSETS_CASCADE_COUNT, KHAOZ_ASSETS_WATER_SPECTRUM_MAX_CASCADES, desc.cascade_count);
    require_stream(desc.pixels, desc.pixel_bytes, uint64_t{side} * side * desc.cascade_count * wave_bytes,
                   KHAOZ_ASSETS_PIXELS, KHAOZ_ASSETS_PIXEL_BYTES);
    const named_key name{KHAOZ_ASSETS_WATER_SPECTRUM, desc.caller_key};
    return publish(name, [&](resource_token token) {
        auto amplitudes = gpu_.create_buffer(desc.pixel_bytes, gfx::buffer_usage::structured_write);
        gpu_.upload_buffer(amplitudes.borrow(), 0, byte_span(desc.pixels, desc.pixel_bytes));
        spectra_.emplace(token, spectrum_entry{std::move(amplitudes),
                                               {side, desc.cascade_count, std::to_array(desc.tile_metres),
                                                std::to_array(desc.slope_variance),
                                                std::to_array(desc.mean_wave_number), desc.significant_height},
                                               name});
    });
}

resource_token water_field_store::add(const texel_source& source) {
    const auto& image = source.description;
    require_stream(source.pixels, source.pixel_bytes, packed_bytes(image), KHAOZ_ASSETS_PIXELS,
                   KHAOZ_ASSETS_PIXEL_BYTES);
    return publish(source.name, [&](resource_token token) {
        auto texels = gpu_.create_texture(image);
        gpu_.upload_texture(texels.borrow(), {image.width, image.height}, byte_span(source.pixels, source.pixel_bytes));
        fields_.emplace(token, entry{std::move(texels), image, source.name, source.mode});
    });
}

resource_token water_field_store::publish(const named_key& name, const auto& load) {
    const auto& [kind, caller_key] = name;
    require_field(caller_key != 0, KHAOZ_ASSETS_CALLER_KEY, 1, caller_key);
    const auto token = next_asset_token(kind);
    const auto [held, inserted] = names_.try_emplace(name, token);
    if (!inserted)
        throw asset_failure{KHAOZ_ERROR_INVALID_ARGUMENT,
                            KHAOZ_ASSETS_REASON_DUPLICATE_KEY,
                            "The caller key already names a live water field",
                            {0, caller_key}};
    try {
        load(token);
    } catch (...) {
        names_.erase(held);
        throw;
    }
    return token;
}

void water_field_store::forget_name(const named_key& name, resource_token token) {
    const auto found = names_.find(name);
    if (found != names_.end() && found->second == token)
        names_.erase(found);
}

void water_field_store::unpublish(resource_token token) {
    const auto kind = kind_of(token);
    if (kind == KHAOZ_ASSETS_WATER_SPECTRUM)
        forget_name(require_entry(spectra_, token, kind)->second.name, token);
    else
        forget_name(require_entry(fields_, token, kind)->second.name, token);
}

void water_field_store::release(resource_token token) {
    const auto drop = [&](auto& entries, auto owner) {
        const auto found = require_live_entry(token, entries);
        (found->second.*owner).reset();
        forget_name(found->second.name, token);
        entries.erase(found);
    };
    if (kind_of(token) == KHAOZ_ASSETS_WATER_SPECTRUM)
        drop(spectra_, &spectrum_entry::amplitudes);
    else
        drop(fields_, &entry::texels);
}

void water_field_store::read(resource_token token, void* pixels, uint32_t pixel_bytes) const {
    const auto kind = kind_of(token);
    const auto copy = [&](uint32_t held_bytes, const auto& read_back) {
        require_stream(pixels, pixel_bytes, held_bytes, KHAOZ_ASSETS_PIXELS, KHAOZ_ASSETS_PIXEL_BYTES);
        const auto image = read_back();
        std::memcpy(pixels, image.data(), image.size());
    };
    if (kind == KHAOZ_ASSETS_WATER_SPECTRUM) {
        const auto& [amplitudes, facts, _] = require_entry(spectra_, token, kind)->second;
        const auto bytes = facts.resolution * facts.resolution * facts.cascades * wave_bytes;
        return copy(bytes, [&] { return gfx::read_buffer(gpu_, amplitudes.borrow(), bytes); });
    }
    const auto& field = require_entry(fields_, token, kind)->second;
    copy(packed_bytes(field.description), [&] {
        const auto read_back =
            field.description.format == gfx::pixel_format::r32_float ? gfx::read_r32 : gfx::read_rgba;
        return read_back(gpu_, field.texels.borrow(), field.description);
    });
}

std::optional<resource_token> water_field_store::named(khaoz_assets_kind kind, uint64_t caller_key) const noexcept {
    const auto name = names_.find({kind, caller_key});
    return name == names_.end() ? std::nullopt : std::optional{name->second};
}

gfx::texture_handle water_field_store::texels(resource_token token) const noexcept {
    const auto field = fields_.find(token);
    return field == fields_.end() ? gfx::texture_handle{} : field->second.texels.borrow();
}

std::optional<water_field> water_field_store::find(khaoz_assets_kind kind, uint64_t caller_key) const noexcept {
    const auto field = fields_.find(named(kind, caller_key).value_or(0));
    if (field == fields_.end())
        return std::nullopt;
    const auto& [texels, description, _, mode] = field->second;
    return water_field{field->first, texels.borrow(), {description.width, description.height, mode}};
}

std::optional<water_spectrum> water_field_store::find_spectrum(uint64_t caller_key) const noexcept {
    const auto spectrum = spectra_.find(named(KHAOZ_ASSETS_WATER_SPECTRUM, caller_key).value_or(0));
    if (spectrum == spectra_.end())
        return std::nullopt;
    return water_spectrum{spectrum->first, spectrum->second.amplitudes.borrow(), spectrum->second.facts};
}

water_field_lookup water_field_store::lookup() const noexcept {
    return {this,
            [](const void* store, khaoz_assets_kind kind, uint64_t key) noexcept -> std::optional<water_field_facts> {
                const auto field = static_cast<const water_field_store*>(store)->find(kind, key);
                return field ? std::optional{field->facts} : std::nullopt;
            },
            [](const void* store, uint64_t key) noexcept -> std::optional<water_spectrum_facts> {
                const auto spectrum = static_cast<const water_field_store*>(store)->find_spectrum(key);
                return spectrum ? std::optional{spectrum->facts} : std::nullopt;
            }};
}

void water_field_store::abandon() noexcept {
    for (auto& [_, field] : fields_)
        field.texels.abandon();
    for (auto& [_, spectrum] : spectra_)
        spectrum.amplitudes.abandon();
}

void water_field_store::clear() noexcept {
    names_.clear();
    fields_.clear();
    spectra_.clear();
}

} // namespace khaoz::render
