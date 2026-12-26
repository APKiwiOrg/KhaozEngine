#include "staged_assets.hpp"

#include "asset_checks.hpp"
#include "gfx/recorder.hpp"
#include "water_domain_layout.hpp"

#include <algorithm>
#include <array>
#include <utility>

namespace khaoz::render {
namespace {

constexpr uint32_t texel_bytes = 4;
constexpr uint32_t copy_unit = 4;

constexpr gfx::buffer_usage usage_of(khaoz_assets_stream name) noexcept {
    switch (name) {
    case KHAOZ_ASSETS_STREAM_INDICES:
        return gfx::buffer_usage::index;
    case KHAOZ_ASSETS_STREAM_WATER_DOMAIN:
        return gfx::buffer_usage::structured_read;
    case KHAOZ_ASSETS_STREAM_PARAMS:
        return gfx::buffer_usage::uniform;
    default:
        return gfx::buffer_usage::vertex;
    }
}

void require_glow(std::span<const std::byte> bytes, uint64_t offset, const khaoz_assets_material_desc& desc) {
    const auto& factor = desc.emissive_factor;
    constexpr auto field = KHAOZ_ASSETS_EMISSIVE_FACTOR;
    require_lanes(bytes, offset, std::array{factor[0], factor[1], factor[2], 0.0F},
                  std::array{field, field, field, field});
}

uint64_t level_bytes(const staged_image& image, uint32_t level) noexcept {
    return packed_rgba8(std::max(image.width >> level, 1U), std::max(image.height >> level, 1U));
}

asset_failure incomplete(const staged_stream& stream) noexcept {
    return {KHAOZ_ERROR_INVALID_ARGUMENT,
            KHAOZ_ASSETS_REASON_INCOMPLETE,
            "A staged renderer asset is not finished",
            {stream.size, stream.written, static_cast<uint32_t>(stream.name)}};
}

} // namespace

staged_stream* staged_asset::find(uint32_t name) noexcept {
    const auto found = std::ranges::find_if(
        streams, [name](const staged_stream& stream) { return static_cast<uint32_t>(stream.name) == name; });
    return found == streams.end() ? nullptr : &*found;
}

stream_buffer staged_asset::take(khaoz_assets_stream name) {
    auto* const stream = find(name);
    return stream == nullptr ? stream_buffer{} : std::move(stream->buffer);
}

stream_buffer staged_asset_store::create(const staged_stream& stream) const {
    return gpu_.create_buffer(static_cast<uint32_t>(stream.size), usage_of(stream.name));
}

void staged_asset_store::write(resource_token token, const khaoz_assets_write_desc& range) {
    auto& asset = require_live_entry(token, assets_, asset_kind(token))->second;
    auto* const stream = asset.find(range.stream);
    require_field(stream != nullptr, KHAOZ_ASSETS_STREAM, 0, range.stream);
    require_field(range.bytes != nullptr, KHAOZ_ASSETS_BYTES, 1, 0);
    require_field(range.offset == stream->written, KHAOZ_ASSETS_OFFSET, stream->written, range.offset);
    const auto left = stream->size - stream->written;
    const bool whole = range.byte_count == left || range.byte_count % copy_unit == 0;
    require_field(range.byte_count != 0 && range.byte_count <= left && whole, KHAOZ_ASSETS_BYTE_COUNT, left,
                  range.byte_count);

    const auto bytes = byte_span(range.bytes, range.byte_count);
    if (stream->name == KHAOZ_ASSETS_STREAM_WATER_DOMAIN)
        require_water_domain_header(
            water_domain_triangles(static_cast<uint32_t>(stream->size), KHAOZ_ASSETS_WATER_DOMAIN_BYTES), bytes,
            range.offset);
    if (stream->name == KHAOZ_ASSETS_STREAM_PARAMS && asset_kind(token) == KHAOZ_ASSETS_MATERIAL)
        require_glow(bytes, range.offset, asset.material);
    if (stream->name == KHAOZ_ASSETS_STREAM_INSTANCES)
        asset.plants.add(range.offset, bytes);
    if (stream->name == KHAOZ_ASSETS_STREAM_TEXELS)
        write_texels(asset.image, range.offset, bytes);
    else
        gpu_.upload_buffer(stream->buffer.borrow(), static_cast<uint32_t>(range.offset), bytes);
    if (stream->name == KHAOZ_ASSETS_STREAM_VERTICES)
        asset.vertices.add(bytes);
    stream->written += bytes.size();
    if (stream->name == KHAOZ_ASSETS_STREAM_TEXELS && stream->written == stream->size && !asset.image.generates)
        assets_.erase(token);
}

void staged_asset_store::write_texels(const staged_image& image, uint64_t offset,
                                      std::span<const std::byte> bytes) const {
    uint64_t layer_bytes = 0;
    for (uint32_t level = 0; level < image.written_levels; ++level)
        layer_bytes += level_bytes(image, level);
    while (!bytes.empty()) {
        gfx::texture_region region{.width = 0, .height = 1, .array_layer = static_cast<uint32_t>(offset / layer_bytes)};
        auto place = offset % layer_bytes;
        for (; place >= level_bytes(image, region.mip_level); ++region.mip_level)
            place -= level_bytes(image, region.mip_level);
        const auto row_bytes = packed_rgba8(std::max(image.width >> region.mip_level, 1U), 1);
        const auto start = place % row_bytes;
        const auto count = std::min<uint64_t>(bytes.size(), row_bytes - start);
        region.width = static_cast<uint32_t>(count / texel_bytes);
        region.x = static_cast<uint32_t>(start / texel_bytes);
        region.y = static_cast<uint32_t>(place / row_bytes);
        gpu_.upload_texture(image.texture, region, bytes.first(static_cast<std::size_t>(count)));
        offset += count;
        bytes = bytes.subspan(static_cast<std::size_t>(count));
    }
}

staged_asset& staged_asset_store::complete(resource_token token, khaoz_assets_kind kind) {
    auto& asset = require_entry(assets_, token, kind)->second;
    for (const auto& stream : asset.streams)
        if (stream.written != stream.size)
            throw incomplete(stream);
    return asset;
}

void staged_asset_store::require_finished(resource_token texture) const {
    if (const auto found = assets_.find(texture); found != assets_.end())
        throw incomplete(found->second.streams.front());
}

bool staged_asset_store::release(resource_token token) {
    const auto found = assets_.find(token);
    if (found == assets_.end())
        return false;
    for (auto& stream : found->second.streams)
        stream.buffer.reset();
    assets_.erase(found);
    return true;
}

resource_token staged_asset_store::begin_transfer() {
    const auto token = next_asset_token(KHAOZ_ASSETS_TRANSFER);
    auto fence = gpu_.create_fence();
    auto commands = gpu_.create_commands();
    transfers_.emplace(token, transfer_entry{std::move(fence), std::move(commands)});
    return token;
}

void staged_asset_store::submit(resource_token token, std::span<const resource_token> textures) {
    auto& transfer = require_entry(transfers_, token, KHAOZ_ASSETS_TRANSFER)->second;
    if (transfer.submitted)
        throw asset_failure{KHAOZ_ERROR_INVALID_ARGUMENT,
                            KHAOZ_ASSETS_REASON_SUBMITTED,
                            "The transfer was submitted before",
                            {0, token}};
    std::vector<gfx::texture_handle> images;
    images.reserve(textures.size());
    for (const auto texture : textures)
        images.push_back(complete(texture, KHAOZ_ASSETS_TEXTURE).image.texture);

    const gfx::recorder record{gpu_.borrow(), transfer.commands.borrow()};
    record.begin();
    for (const auto image : images)
        record.generate_mipmaps(image);
    record.end();
    gpu_.submit(transfer.commands.borrow(), transfer.fence.borrow());
    transfer.submitted = true;
    for (const auto texture : textures)
        assets_.erase(texture);
}

bool staged_asset_store::ready(resource_token token) const {
    const auto& transfer = require_entry(transfers_, token, KHAOZ_ASSETS_TRANSFER)->second;
    return transfer.submitted && gpu_.fence_signaled(transfer.fence.borrow());
}

void staged_asset_store::release_transfer(resource_token token) {
    const auto found = require_live_entry(token, transfers_);
    found->second.commands.reset();
    found->second.fence.reset();
    transfers_.erase(found);
}

void staged_asset_store::abandon() noexcept {
    for (auto& [_, asset] : assets_) {
        for (auto& stream : asset.streams)
            stream.buffer.abandon();
        asset.plants.abandon();
    }
    for (auto& [_, transfer] : transfers_) {
        transfer.commands.abandon();
        transfer.fence.abandon();
    }
}

void staged_asset_store::clear() noexcept {
    transfers_.clear();
    assets_.clear();
}

} // namespace khaoz::render
