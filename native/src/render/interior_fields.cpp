#include "interior_fields.hpp"

#include "asset_checks.hpp"
#include "gfx/readback.hpp"

#include <cstring>
#include <utility>

namespace khaoz::render {
namespace {

constexpr uint32_t texel_bytes = 4;

gfx::texture_desc description(uint32_t cells) noexcept {
    return {cells, cells, gfx::pixel_format::rgba8_unorm, gfx::texture_usage::sampled};
}

} // namespace

resource_token interior_field_store::create(const khaoz_assets_interior_field_desc& desc) {
    const auto cells = desc.cells;
    require_field(cells != 0, KHAOZ_ASSETS_WIDTH, 1, cells);
    require_field(cells <= KHAOZ_ASSETS_INTERIOR_FIELD_MAX_SIDE, KHAOZ_ASSETS_WIDTH,
                  KHAOZ_ASSETS_INTERIOR_FIELD_MAX_SIDE, cells);
    require_stream(desc.pixels, desc.pixel_bytes, uint64_t{cells} * cells * texel_bytes, KHAOZ_ASSETS_PIXELS,
                   KHAOZ_ASSETS_PIXEL_BYTES);
    require_field(desc.caller_key != 0, KHAOZ_ASSETS_CALLER_KEY, 1, desc.caller_key);
    const auto token = next_asset_token(KHAOZ_ASSETS_INTERIOR_FIELD);
    const auto [held, inserted] = keys_.try_emplace(desc.caller_key, token);
    if (!inserted)
        throw asset_failure{KHAOZ_ERROR_INVALID_ARGUMENT,
                            KHAOZ_ASSETS_REASON_DUPLICATE_KEY,
                            "The caller key already names a live interior field",
                            {0, desc.caller_key}};
    try {
        auto texels = gpu_.create_texture(description(cells));
        gpu_.upload_texture(texels.borrow(), {cells, cells}, byte_span(desc.pixels, desc.pixel_bytes));
        fields_.emplace(token, entry{std::move(texels), cells, desc.caller_key});
    } catch (...) {
        keys_.erase(held);
        throw;
    }
    return token;
}

void interior_field_store::forget_key(const entry& field, resource_token token) {
    const auto found = keys_.find(field.caller_key);
    if (found != keys_.end() && found->second == token)
        keys_.erase(found);
}

void interior_field_store::unpublish(resource_token token) {
    forget_key(require_entry(fields_, token, KHAOZ_ASSETS_INTERIOR_FIELD)->second, token);
}

void interior_field_store::release(resource_token token) {
    const auto found = require_live_entry(token, fields_);
    found->second.texels.reset();
    forget_key(found->second, token);
    fields_.erase(found);
}

void interior_field_store::read(resource_token token, void* pixels, uint32_t pixel_bytes) const {
    const auto& field = require_entry(fields_, token, KHAOZ_ASSETS_INTERIOR_FIELD)->second;
    require_stream(pixels, pixel_bytes, uint64_t{field.cells} * field.cells * texel_bytes, KHAOZ_ASSETS_PIXELS,
                   KHAOZ_ASSETS_PIXEL_BYTES);
    const auto image = gfx::read_rgba(gpu_, field.texels.borrow(), description(field.cells));
    std::memcpy(pixels, image.data(), image.size());
}

interior_field_lookup interior_field_store::lookup() const noexcept {
    return {this, [](const void* store, uint64_t key) noexcept -> interior_field_facts {
                const auto& self = *static_cast<const interior_field_store*>(store);
                const auto token = self.keys_.find(key);
                if (token == self.keys_.end())
                    return {};
                const auto field = self.fields_.find(token->second);
                return field == self.fields_.end() ? interior_field_facts{}
                                                   : interior_field_facts{field->first, field->second.cells};
            }};
}

gfx::texture_handle interior_field_store::texels(resource_token token) const noexcept {
    const auto field = fields_.find(token);
    return field == fields_.end() ? gfx::texture_handle{} : field->second.texels.borrow();
}

void interior_field_store::abandon() noexcept {
    for (auto& [_, field] : fields_)
        field.texels.abandon();
}

void interior_field_store::clear() noexcept {
    keys_.clear();
    fields_.clear();
}

} // namespace khaoz::render
