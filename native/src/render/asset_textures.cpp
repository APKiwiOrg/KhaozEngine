#include "asset_store.hpp"

#include "texture_arrays.hpp"

#include <algorithm>
#include <bit>
#include <cstdint>
#include <utility>

namespace khaoz::render {

gfx::texture_desc asset_store::describe_texture(const khaoz_assets_texture_desc& desc, stream_source source) {
    require_field(desc.width != 0, KHAOZ_ASSETS_WIDTH, 1, desc.width);
    require_field(desc.height != 0, KHAOZ_ASSETS_HEIGHT, 1, desc.height);
    require_field(desc.format == KHAOZ_GPU_FORMAT_RGBA8_UNORM, KHAOZ_ASSETS_FORMAT, KHAOZ_GPU_FORMAT_RGBA8_UNORM,
                  desc.format);
    const auto full = static_cast<uint32_t>(std::bit_width(std::max(desc.width, desc.height)));
    require_field(desc.level_count != 0, KHAOZ_ASSETS_LEVEL_COUNT, 1, desc.level_count);
    require_field(desc.level_count <= full, KHAOZ_ASSETS_LEVEL_COUNT, full, desc.level_count);
    require_stream(desc.pixels, desc.pixel_bytes, packed_rgba8(desc.width, desc.height), KHAOZ_ASSETS_PIXELS,
                   KHAOZ_ASSETS_PIXEL_BYTES, source);

    auto usage = gfx::texture_usage::sampled;
    if (desc.level_count > 1)
        usage = usage | gfx::texture_usage::generate_mipmaps;
    return {desc.width, desc.height, gfx::pixel_format::rgba8_unorm, usage, desc.level_count};
}

resource_token asset_store::create_texture(const khaoz_assets_texture_desc& desc) {
    const auto description = describe_texture(desc, stream_source::descriptor);
    require_texture_key(desc.caller_key);
    auto image = gpu_.create_texture(description);
    gpu_.upload_texture(image.borrow(), {desc.width, desc.height}, byte_span(desc.pixels, desc.pixel_bytes));
    if (description.mip_levels > 1)
        generate_levels(gpu_, image.borrow());
    return keep_texture(desc.caller_key, std::move(image), description);
}

resource_token asset_store::begin_texture(const khaoz_assets_texture_desc& desc) {
    const auto description = describe_texture(desc, stream_source::staged);
    require_texture_key(desc.caller_key);
    auto image = gpu_.create_texture(description);
    staged_asset texture;
    texture.image = {.texture = image.borrow(),
                     .width = description.width,
                     .height = description.height,
                     .generates = description.mip_levels > 1};
    texture.streams.push_back({KHAOZ_ASSETS_STREAM_TEXELS, desc.pixel_bytes});
    const auto token = keep_texture(desc.caller_key, std::move(image), description);
    try {
        staged_.add(token, std::move(texture));
    } catch (...) {
        release_texture(token);
        throw;
    }
    return token;
}

void asset_store::require_texture_key(uint32_t key) const {
    require_field(key != 0, KHAOZ_ASSETS_CALLER_KEY, 1, key);
    if (texture_keys_.contains(key))
        throw asset_failure{KHAOZ_ERROR_INVALID_ARGUMENT,
                            KHAOZ_ASSETS_REASON_DUPLICATE_KEY,
                            "The caller key already names a live texture",
                            {0, key}};
}

resource_token asset_store::keep_texture(uint32_t key, image_owner image, const gfx::texture_desc& description) {
    const auto token = next_asset_token(KHAOZ_ASSETS_TEXTURE);
    const auto held = textures_.emplace(token, texture_entry{std::move(image), description, key}).first;
    try {
        texture_keys_.emplace(key, token);
    } catch (...) {
        textures_.erase(held);
        throw;
    }
    return token;
}

void asset_store::forget_texture_key(const texture_entry& entry, resource_token token) {
    const auto named = texture_keys_.find(entry.caller_key);
    if (named != texture_keys_.end() && named->second == token)
        texture_keys_.erase(named);
}

void asset_store::unpublish_texture(resource_token token) {
    const auto entry = require_entry(textures_, token, KHAOZ_ASSETS_TEXTURE);
    forget_texture_key(entry->second, token);
}

gfx::texture_handle asset_store::texture_for_packet(uint32_t caller_key) const noexcept {
    const auto named = texture_keys_.find(caller_key);
    if (named == texture_keys_.end() || !in_packet(named->second) || staged_.pending(named->second))
        return {};
    return textures_.find(named->second)->second.image.borrow();
}

void asset_store::release_texture(resource_token token) {
    const auto found = require_live_entry(token, textures_);
    require_unused(token, found->second.references);
    forget_texture_key(found->second, token);
    found->second.image.reset();
    textures_.erase(found);
}

std::optional<texture_view> asset_store::texture(resource_token token) const {
    const auto found = textures_.find(token);
    if (found == textures_.end())
        return std::nullopt;
    return texture_view{found->second.image.borrow(), found->second.description};
}

} // namespace khaoz::render
