#pragma once

#include "prefab_asset.hpp"

namespace khaoz::worlddata::map {

struct prefab_world_bindings {
    const void* context = nullptr;
    std::optional<std::string_view> (*find)(const void*, prefab_child_key) noexcept = nullptr;
};

struct prefab_remap_storage;
struct prefab_remap_draft;

class prefab_child_product {
  public:
    ~prefab_child_product();
    [[nodiscard]] std::span<const prefab_child> children() const noexcept { return children_; }
    [[nodiscard]] std::uint64_t retained_bytes() const noexcept;

  private:
    friend struct prefab_remap_draft;

    prefab_child_product();
    std::unique_ptr<prefab_remap_storage> storage_;
    std::vector<prefab_child> children_;
};

/// What the children own. The patches of a surface child count as patches of the scene.
[[nodiscard]] std::uint64_t retained_children_bytes(const std::vector<prefab_child>& children) noexcept;

using prefab_remap_result = std::variant<std::unique_ptr<const prefab_child_product>, refusal>;

/// Remaps one child payload and retains its local key and World slots.
[[nodiscard]] prefab_remap_result remap_prefab_child(const prefab_child& child, prefab_world_bindings bindings,
                                                     std::optional<record_ref> parent_space = {}) noexcept;

class prefab_asset_product;
using prefab_asset_remap_result = std::variant<std::unique_ptr<const prefab_asset_product>, refusal>;

class prefab_asset_product {
  public:
    ~prefab_asset_product();
    [[nodiscard]] const prefab_asset& data() const noexcept { return asset_; }

  private:
    friend prefab_asset_remap_result remap_prefab_asset(const prefab_asset&, prefab_world_bindings,
                                                        std::optional<record_ref>) noexcept;

    prefab_asset_product();
    std::unique_ptr<prefab_remap_storage> storage_;
    prefab_asset asset_{};
};

/// Remaps a validated asset and its roof and materialization references while retaining the source identity.
[[nodiscard]] prefab_asset_remap_result remap_prefab_asset(const prefab_asset& asset, prefab_world_bindings bindings,
                                                           std::optional<record_ref> parent_space = {}) noexcept;

} // namespace khaoz::worlddata::map
