#include "texture_arrays.hpp"

#include "asset_checks.hpp"
#include "gfx/readback.hpp"
#include "gfx/recorder.hpp"

#include <algorithm>
#include <bit>
#include <cstring>
#include <span>
#include <utility>

namespace khaoz::render {
namespace {

gfx::texture_region level_region(const khaoz_assets_texture_array_desc& desc, uint32_t level) noexcept {
    return {
        .width = std::max(desc.width >> level, 1U), .height = std::max(desc.height >> level, 1U), .mip_level = level};
}

// The layers of this size and chain whose bytes a 64-bit count holds.
uint64_t most_layers(const khaoz_assets_texture_array_desc& desc) noexcept {
    uint64_t layer = 0;
    for (uint32_t level = 0; level < desc.level_count; ++level) {
        const auto region = level_region(desc, level);
        const auto bytes = packed_rgba8(region.width, region.height);
        if (bytes > UINT64_MAX - layer || bytes == UINT64_MAX)
            return 0;
        layer += bytes;
    }
    return UINT64_MAX / layer;
}

void require_array(const khaoz_assets_texture_array_desc& desc, stream_source source) {
    require_field(desc.width != 0, KHAOZ_ASSETS_WIDTH, 1, desc.width);
    require_field(desc.height != 0, KHAOZ_ASSETS_HEIGHT, 1, desc.height);
    require_field(desc.format == KHAOZ_GPU_FORMAT_RGBA8_UNORM, KHAOZ_ASSETS_FORMAT, KHAOZ_GPU_FORMAT_RGBA8_UNORM,
                  desc.format);
    require_field(desc.layer_count != 0, KHAOZ_ASSETS_LAYER_COUNT, 1, desc.layer_count);
    const auto chain = static_cast<uint32_t>(std::bit_width(std::max(desc.width, desc.height)));
    require_field(desc.level_count != 0 && desc.level_count <= chain, KHAOZ_ASSETS_LEVEL_COUNT, chain,
                  desc.level_count);
    require_field(desc.supplied_levels == 1 || desc.supplied_levels == desc.level_count, KHAOZ_ASSETS_SUPPLIED_LEVELS,
                  desc.level_count, desc.supplied_levels);
    require_stream(desc.images, desc.image_count, uint64_t{desc.layer_count} * desc.supplied_levels,
                   KHAOZ_ASSETS_PIXELS, KHAOZ_ASSETS_IMAGE_COUNT, source);
    const auto most = most_layers(desc);
    require_field(desc.layer_count <= most, KHAOZ_ASSETS_LAYER_COUNT, most, desc.layer_count);
}

gfx::texture_desc describe(const khaoz_assets_texture_array_desc& desc) noexcept {
    auto usage = gfx::texture_usage::sampled;
    if (desc.supplied_levels < desc.level_count)
        usage = usage | gfx::texture_usage::generate_mipmaps;
    return {.width = desc.width,
            .height = desc.height,
            .format = gfx::pixel_format::rgba8_unorm,
            .usage = usage,
            .mip_levels = desc.level_count,
            .array_layers = desc.layer_count,
            .is_array = true};
}

uint64_t packed_bytes(const gfx::texture_desc& array) noexcept {
    uint64_t bytes = 0;
    for (uint32_t level = 0; level < array.mip_levels; ++level)
        bytes += packed_rgba8(std::max(array.width >> level, 1U), std::max(array.height >> level, 1U));
    return bytes * array.array_layers;
}

} // namespace

void generate_levels(const gfx::device& gpu, gfx::texture_handle image) {
    const auto commands = gpu.create_commands();
    const gfx::recorder record{gpu.borrow(), commands.borrow()};
    record.begin();
    record.generate_mipmaps(image);
    record.end();
    gpu.submit(commands.borrow());
    if (!gpu.drain())
        throw asset_failure{KHAOZ_ERROR_FAULTED, KHAOZ_ASSETS_REASON_GPU_FAILURE, "The mip upload did not drain"};
}

resource_token texture_array_store::create(const khaoz_assets_texture_array_desc& desc) {
    require_array(desc, stream_source::descriptor);
    const std::span images{desc.images, desc.image_count};
    const auto each_image = [&](const auto& visit) {
        for (uint32_t index = 0; index < desc.image_count; ++index) {
            auto region = level_region(desc, index % desc.supplied_levels);
            region.array_layer = index / desc.supplied_levels;
            visit(images[index], region);
        }
    };
    each_image([](const khaoz_assets_image& image, const gfx::texture_region& region) {
        require_stream(image.pixels, image.pixel_bytes, packed_rgba8(region.width, region.height), KHAOZ_ASSETS_PIXELS,
                       KHAOZ_ASSETS_PIXEL_BYTES);
        require_field(image.reserved == 0, KHAOZ_ASSETS_RESERVED, 0, image.reserved);
    });

    const auto description = describe(desc);
    const auto token = next_asset_token(KHAOZ_ASSETS_TEXTURE_ARRAY);
    auto array = gpu_.create_texture(description);
    each_image([&](const khaoz_assets_image& image, const gfx::texture_region& region) {
        gpu_.upload_texture(array.borrow(), region, byte_span(image.pixels, image.pixel_bytes));
    });
    if (desc.supplied_levels < desc.level_count)
        generate_levels(gpu_, array.borrow());
    arrays_.emplace(token, entry{std::move(array), description});
    return token;
}

resource_token texture_array_store::begin(const khaoz_assets_texture_array_desc& desc) {
    require_array(desc, stream_source::staged);
    require_field(desc.supplied_levels == desc.level_count, KHAOZ_ASSETS_SUPPLIED_LEVELS, desc.level_count,
                  desc.supplied_levels);
    const auto description = describe(desc);
    const auto token = next_asset_token(KHAOZ_ASSETS_TEXTURE_ARRAY);
    arrays_.emplace(token, entry{gpu_.create_texture(description), description});
    return token;
}

uint32_t texture_array_store::layer_count(resource_token token) const {
    return require_entry(arrays_, token, KHAOZ_ASSETS_TEXTURE_ARRAY)->second.description.array_layers;
}

uint64_t texture_array_store::texel_bytes(resource_token token) const {
    return packed_bytes(require_entry(arrays_, token, KHAOZ_ASSETS_TEXTURE_ARRAY)->second.description);
}

void texture_array_store::read(resource_token token, void* pixels, uint32_t pixel_bytes) const {
    const auto& array = require_entry(arrays_, token, KHAOZ_ASSETS_TEXTURE_ARRAY)->second;
    require_stream(pixels, pixel_bytes, packed_bytes(array.description), KHAOZ_ASSETS_PIXELS, KHAOZ_ASSETS_PIXEL_BYTES);
    const auto image = gfx::read_rgba(gpu_, array.image.borrow(), array.description);
    std::memcpy(pixels, image.data(), image.size());
}

void texture_array_store::read_level(resource_token token, array_level source, void* pixels,
                                     uint32_t pixel_bytes) const {
    const auto& array = require_entry(arrays_, token, KHAOZ_ASSETS_TEXTURE_ARRAY)->second;
    const auto& held = array.description;
    require_field(source.level < held.mip_levels, KHAOZ_ASSETS_LEVEL_COUNT, held.mip_levels, source.level);
    require_field(source.layer < held.array_layers, KHAOZ_ASSETS_LAYER_COUNT, held.array_layers, source.layer);
    const gfx::texture_desc image{.width = std::max(held.width >> source.level, 1U),
                                  .height = std::max(held.height >> source.level, 1U),
                                  .format = held.format,
                                  .usage = gfx::texture_usage::staging};
    require_stream(pixels, pixel_bytes, packed_rgba8(image.width, image.height), KHAOZ_ASSETS_PIXELS,
                   KHAOZ_ASSETS_PIXEL_BYTES);
    const auto staging = gpu_.create_texture(image);
    const auto commands = gpu_.create_commands();
    const gfx::recorder record{gpu_.borrow(), commands.borrow()};
    const gfx::texture_copy region{
        .width = image.width, .height = image.height, .source_mip = source.level, .source_layer = source.layer};
    record.begin();
    record.copy_texture(array.image.borrow(), staging.borrow(), &region);
    record.end();
    gpu_.submit(commands.borrow());
    const auto texels = gfx::read_staged_rgba8(gpu_, staging.borrow(), image);
    std::memcpy(pixels, texels.data(), texels.size());
}

void texture_array_store::release(resource_token token) {
    const auto found = require_live_entry(token, arrays_);
    require_unused(token, found->second.references);
    found->second.image.reset();
    arrays_.erase(found);
}

void texture_array_store::abandon() noexcept {
    for (auto& [_, array] : arrays_)
        array.image.abandon();
}

} // namespace khaoz::render
