#pragma once

#include "foliage_batch_lookup.hpp"
#include "gfx/device.hpp"
#include "resource_registry.hpp"

#include <cstdint>
#include <map>
#include <vector>

namespace khaoz::render {

// The placed foliage packets name. An unpublished batch keeps its instances until it is released.
class foliage_batch_store {
  public:
    explicit foliage_batch_store(gfx::device gpu) : gpu_(gpu) {}

    resource_token create(const khaoz_assets_foliage_batch_desc& desc);
    void unpublish(resource_token token);
    void release(resource_token token);
    void abandon() noexcept;
    void clear() noexcept;

    [[nodiscard]] foliage_batch_lookup lookup() const noexcept;
    [[nodiscard]] foliage_batch_view published(uint64_t caller_key) const noexcept;
    // A batch until its release, or no token.
    [[nodiscard]] foliage_batch_view batch(resource_token token) const noexcept;
    // Its instance bytes until a record claims them. One record names the upload, the first that sees the batch.
    [[nodiscard]] uint32_t unclaimed_upload(resource_token token) const noexcept;
    void claim_upload(resource_token token) noexcept { set_claimed(token, true); }
    void return_upload(resource_token token) noexcept { set_claimed(token, false); }

  private:
    struct entry {
        gfx::owned_handle<gfx::object_kind::buffer> instances;
        std::vector<khaoz_assets_foliage_patch> patches;
        foliage_rest_pose rest;
        uint64_t caller_key;
        uint32_t instance_bytes;
        bool claimed{};
    };

    void forget_key(const entry& batch, resource_token token);
    void set_claimed(resource_token token, bool claimed) noexcept;

    gfx::device gpu_;
    std::map<resource_token, entry> batches_;
    std::map<uint64_t, resource_token> keys_;
};

} // namespace khaoz::render
