#pragma once

#include "map_root.hpp"
#include "prefab_records.hpp"

#include <memory>
#include <optional>
#include <span>
#include <string_view>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

class verified_assets;
struct support_payload;
struct effective_enumeration_storage;
namespace prefab_document {
struct prefab_base_cache;
}

struct effective_authored_geometry {
    std::span<const root_surface> surfaces;
    std::span<const surface_patch* const> patches;
};

struct effective_authored_rows {
    std::optional<std::span<const prefab_placement>> placements;
    std::optional<std::span<const prefab_instance>> instances;
    std::optional<std::span<const prefab_attachment_transfer>> attachments;
    std::optional<std::span<const standalone_transform>> transforms;
    std::optional<std::span<const prefab_reference>> roofs;
    std::shared_ptr<const void> backing;
    std::optional<effective_authored_geometry> geometry;
};

struct effective_source_identity {
    std::string_view root_sha256;
    std::string_view snapshot_id;
};

struct effective_enumeration_options {
    bool metadata_only = false;
    std::string_view root_digest{};
    std::optional<effective_source_identity> native_source{};
    effective_authored_rows authored{};
    std::shared_ptr<const prefab_document::prefab_base_cache> checked_bases{};
};

struct effective_child {
    prefab_child_key key;
    std::optional<std::string_view> instance;
    std::optional<std::string_view> placement_owner;
    effective_transform pose;
    const prefab_child* definition = nullptr;
    const support_payload* support = nullptr;
    const prefab_surface* support_surface = nullptr;
    const topology_record* support_record = nullptr;
    const prefab_light* light = nullptr;
    std::optional<patch_key_view> anchor;
    std::optional<std::string_view> asset_id;
    std::optional<std::int64_t> numeric_id;
    bool missing_height = false;
    const prefab_child* payload = nullptr;
    std::span<const prefab_reference> dependencies;
};

struct effective_owner {
    prefab_child_key key;
    std::string_view placement;
};

struct effective_storey_owner {
    std::string_view storey;
    std::string_view instance;
};

struct effective_light_frame {
    std::string_view light;
    std::string_view placement;
    prefab_transform local;
};

struct effective_enumeration {
    std::shared_ptr<const effective_enumeration_storage> backing;
    std::shared_ptr<const map_root> root;
    std::shared_ptr<const verified_assets> assets;
    std::optional<effective_authored_geometry> authored_geometry;
    std::vector<effective_child> children;
    std::vector<standalone_transform> transforms;
    std::vector<effective_owner> owners;
    std::vector<prefab_reference> roofs;
    std::vector<effective_storey_owner> storey_owners;
    std::vector<std::string_view> standalone_ids;
    std::vector<prefab_attachment_transfer> attachments;
    std::vector<std::string_view> digest_parts;
    std::vector<effective_light_frame> light_frames;
    bool metadata_only = false;
};

using effective_enumeration_result = std::variant<std::shared_ptr<const effective_enumeration>, refusal>;

/// Enumerates admitted rows owned by the root or the caller's immutable backing.
[[nodiscard]] effective_enumeration_result
enumerate_effective_children(std::shared_ptr<const map_root> root, std::shared_ptr<const verified_assets> assets,
                             const effective_enumeration_options& options = {}) noexcept;

} // namespace khaoz::worlddata::map
