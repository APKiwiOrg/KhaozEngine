#pragma once

#include "gfx/device.hpp"
#include "khaoz/khaoz_assets.h"
#include "resource_registry.hpp"

#include <cstddef>
#include <cstdint>
#include <map>

namespace khaoz::render {

// Fills the levels below the first from the one above each and waits for the GPU.
void generate_levels(const gfx::device& gpu, gfx::texture_handle image);

struct array_level {
    uint32_t level;
    uint32_t layer;
};

// The RGBA8 texture arrays that the materials of ground name.
class texture_array_store {
  public:
    explicit texture_array_store(gfx::device gpu) : gpu_(gpu) {}

    resource_token create(const khaoz_assets_texture_array_desc& desc);
    // An array whose layers come later, each with every level.
    resource_token begin(const khaoz_assets_texture_array_desc& desc);
    void read(resource_token token, void* pixels, uint32_t pixel_bytes) const;
    void read_level(resource_token token, array_level source, void* pixels, uint32_t pixel_bytes) const;
    void release(resource_token token);
    void abandon() noexcept;
    void clear() noexcept { arrays_.clear(); }

    // Both need a live token. A retained array refuses its release.
    [[nodiscard]] gfx::texture_handle image(resource_token token) const { return arrays_.at(token).image.borrow(); }
    [[nodiscard]] uint32_t layer_count(resource_token token) const;
    // Of every level of every layer.
    [[nodiscard]] uint64_t texel_bytes(resource_token token) const;
    void retain(resource_token token) { ++arrays_.at(token).references; }
    void drop(resource_token token) { --arrays_.at(token).references; }

  private:
    struct entry {
        gfx::owned_handle<gfx::object_kind::texture> image;
        gfx::texture_desc description;
        size_t references{};
    };

    gfx::device gpu_;
    std::map<resource_token, entry> arrays_;
};

} // namespace khaoz::render
