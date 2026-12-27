#pragma once

#include "foliage_batches.hpp"
#include "gfx/device.hpp"
#include "khaoz/khaoz_assets.h"
#include "resource_registry.hpp"
#include "vertex_scan.hpp"

#include <cstdint>
#include <map>
#include <span>
#include <vector>

namespace khaoz::render {

using stream_buffer = gfx::owned_handle<gfx::object_kind::buffer>;

struct staged_stream {
    khaoz_assets_stream name;
    uint64_t size;
    // Empty for the texels, which go into the image of the asset.
    stream_buffer buffer{};
    uint64_t written{};
};

// Where the texels of a staged asset go, layer after layer and each from its base level down.
struct staged_image {
    gfx::texture_handle texture{};
    uint32_t width{};
    uint32_t height{};
    uint32_t written_levels{1};
    bool generates{}; // Its smaller levels come with a transfer.
};

// What an asset is made of while its bytes arrive. The descriptors keep what its begin call said, without streams.
struct staged_asset {
    std::vector<staged_stream> streams{};
    khaoz_assets_mesh_desc mesh{};
    khaoz_assets_material_desc material{};
    khaoz_assets_ground_material_desc ground{};
    staged_image image{};
    vertex_scan vertices{};
    foliage_plants plants{};

    [[nodiscard]] staged_stream* find(uint32_t name) noexcept;
    // The buffer of a stream, or an empty owner where the asset has no such stream.
    [[nodiscard]] stream_buffer take(khaoz_assets_stream name);
};

// The assets whose bytes arrive over many frames, and the lists and fences that prove them on the GPU. A stream is
// written from its first byte to its last, so what is missing is always its end.
class staged_asset_store {
  public:
    explicit staged_asset_store(gfx::device gpu) : gpu_(gpu) {}

    [[nodiscard]] stream_buffer create(const staged_stream& stream) const;
    void add(resource_token token, staged_asset&& asset) { assets_.emplace(token, std::move(asset)); }
    void write(resource_token token, const khaoz_assets_write_desc& range);
    // The asset once every byte of it has been written.
    [[nodiscard]] staged_asset& complete(resource_token token, khaoz_assets_kind kind);
    // Refuses a texture or an array that still waits for texels or for its smaller levels.
    void require_finished(resource_token texture) const;
    [[nodiscard]] bool pending(resource_token token) const noexcept { return assets_.contains(token); }
    void forget(resource_token token) noexcept { assets_.erase(token); }
    // False for a token that names no staged asset.
    bool release(resource_token token);

    resource_token begin_transfer();
    // Generates the smaller levels of these written textures. Each is an ordinary texture from then on.
    void submit(resource_token transfer, std::span<const resource_token> textures);
    [[nodiscard]] bool ready(resource_token transfer) const;
    void release_transfer(resource_token transfer);

    void abandon() noexcept;
    void clear() noexcept;

  private:
    struct transfer_entry {
        gfx::owned_handle<gfx::object_kind::fence> fence;
        gfx::owned_handle<gfx::object_kind::commands> commands;
        bool submitted{};
    };

    void write_texels(const staged_image& image, uint64_t offset, std::span<const std::byte> bytes) const;

    gfx::device gpu_;
    std::map<resource_token, staged_asset> assets_;
    std::map<resource_token, transfer_entry> transfers_;
};

} // namespace khaoz::render
