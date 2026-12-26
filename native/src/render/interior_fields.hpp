#pragma once

#include "gfx/device.hpp"
#include "interior_field_lookup.hpp"
#include "khaoz/khaoz_assets.h"
#include "resource_registry.hpp"

#include <cstdint>
#include <map>

namespace khaoz::render {

// The interior fields packets name. An unpublished one keeps its texels until it is released.
class interior_field_store {
  public:
    explicit interior_field_store(gfx::device gpu) : gpu_(gpu) {}

    resource_token create(const khaoz_assets_interior_field_desc& desc);
    void unpublish(resource_token token);
    void read(resource_token token, void* pixels, uint32_t pixel_bytes) const;
    void release(resource_token token);
    void abandon() noexcept;
    void clear() noexcept;

    [[nodiscard]] interior_field_lookup lookup() const noexcept;
    // The texels of a field until its release, or no texture.
    [[nodiscard]] gfx::texture_handle texels(resource_token token) const noexcept;

  private:
    struct entry {
        gfx::owned_handle<gfx::object_kind::texture> texels;
        uint32_t cells;
        uint64_t caller_key;
    };

    void forget_key(const entry& field, resource_token token);

    gfx::device gpu_;
    std::map<resource_token, entry> fields_;
    std::map<uint64_t, resource_token> keys_;
};

} // namespace khaoz::render
