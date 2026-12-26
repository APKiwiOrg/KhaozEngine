#pragma once

#include "asset_checks.hpp"
#include "foliage_anchor.hpp"
#include "foliage_batch_lookup.hpp"
#include "gfx/device.hpp"
#include "resource_registry.hpp"

#include <cstddef>
#include <cstdint>
#include <map>
#include <memory>
#include <span>
#include <vector>

namespace khaoz::render {

// A batch without its instances, which come at once or in pieces.
struct foliage_plants {
    std::vector<khaoz_assets_foliage_patch> patches;
    foliage_rest_pose rest;
    std::unique_ptr<foliage_anchor> anchor;

    // Refuses a value that is not finite, and keeps where the plants that cast were planted.
    void add(uint64_t offset, std::span<const std::byte> instances);
    void abandon() noexcept;
};

// The placed foliage packets name. An unpublished batch keeps its instances until it is released.
class foliage_batch_store {
  public:
    using buffer_owner = gfx::owned_handle<gfx::object_kind::buffer>;

    struct publication {
        uint64_t caller_key;
        uint32_t instance_bytes;
        bool counted; // Whether the host counted the bytes itself, as they were written.
    };

    explicit foliage_batch_store(gfx::device gpu) : gpu_(gpu) {}

    resource_token create(const khaoz_assets_foliage_batch_desc& desc);
    // Makes all of a staged batch but its instances.
    [[nodiscard]] foliage_plants begin(const khaoz_assets_foliage_batch_desc& desc);
    // Makes the batch of a token. Both parts stay with the caller when it is refused.
    void publish(resource_token token, const publication& batch, buffer_owner& instances, foliage_plants& plants);
    void unpublish(resource_token token);
    void release(resource_token token);
    void abandon() noexcept;
    void clear() noexcept;

    [[nodiscard]] foliage_batch_lookup lookup() const noexcept;
    [[nodiscard]] foliage_batch_view published(uint64_t caller_key) const noexcept;
    // A batch until its release, or no token.
    [[nodiscard]] foliage_batch_view batch(resource_token token) const noexcept;
    // Refuses a token that names no batch.
    [[nodiscard]] uint32_t instance_bytes(resource_token token) const;
    // Its instance bytes until a record claims them. One record names the upload, the first that sees the batch.
    [[nodiscard]] uint32_t unclaimed_upload(resource_token token) const noexcept;
    void claim_upload(resource_token token) noexcept { set_claimed(token, true); }
    void return_upload(resource_token token) noexcept { set_claimed(token, false); }

  private:
    struct entry {
        buffer_owner instances;
        foliage_plants plants;
        uint64_t caller_key{};
        uint32_t instance_bytes{};
        bool claimed{};
    };

    struct key_name {
        resource_token token;
        uint64_t given;
    };

    // Refuses a key that names a live batch.
    void require_free(uint64_t caller_key) const;
    // None for a batch without an anchor.
    [[nodiscard]] std::unique_ptr<foliage_anchor> make_anchor(const khaoz_assets_foliage_batch_desc& desc);
    void forget_key(const entry& batch, resource_token token);
    void set_claimed(resource_token token, bool claimed) noexcept;

    gfx::device gpu_;
    gfx::owned_handle<gfx::object_kind::resource_layout> anchor_layout_;
    std::map<resource_token, entry> batches_;
    std::map<uint64_t, key_name> keys_;
};

} // namespace khaoz::render
