#pragma once

#include "../common/sha256.hpp"
#include "effective_authored.hpp"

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
struct effective_geometry_payloads;
struct effective_roof_capture;
/// The names and lists that a finished product still views.
[[nodiscard]] std::uint64_t retained_geometry_bytes(const effective_geometry_payloads& payloads) noexcept;
/// Everything that the enumeration holds until the product is built, the kept names and lists with it.
[[nodiscard]] std::uint64_t construction_bytes(const effective_enumeration_storage& storage) noexcept;
[[nodiscard]] std::size_t captured_roof_count(const effective_roof_capture& capture) noexcept;
[[nodiscard]] std::uint64_t roof_capture_workspace(const effective_roof_capture& capture) noexcept;
[[nodiscard]] std::vector<prefab_reference> materialize_effective_roofs(const effective_roof_capture& capture);
struct effective_layout_cache;
namespace prefab_document {
struct prefab_base_cache;
}

struct effective_source_identity {
    std::string_view root_sha256;
    std::string_view snapshot_id;
};

struct effective_child;

/// Reads a remapped child during metadata enumeration, before its scratch storage is reused.
struct effective_metadata_observer {
    void* context;
    std::optional<refusal> (*visit)(void*, const effective_child&, const prefab_child&);
};

struct effective_enumeration_options {
    bool metadata_only = false;
    std::string_view root_digest{};
    std::optional<effective_source_identity> native_source{};
    effective_authored_rows authored{};
    std::shared_ptr<const prefab_document::prefab_base_cache> checked_bases{};
    std::optional<effective_metadata_observer> metadata_observer{};
    std::shared_ptr<effective_layout_cache> shared_layouts{};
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
    /// Goes with the enumeration. Its reference list is left out, remapped_prefab_slots makes it from the value.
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
    std::shared_ptr<const effective_geometry_payloads> payloads;
    std::shared_ptr<const map_root> root;
    std::shared_ptr<const verified_assets> assets;
    effective_authored_rows authored;
    std::vector<effective_child> children;
    std::vector<standalone_transform> transforms;
    std::vector<effective_owner> owners;
    std::shared_ptr<const effective_roof_capture> roofs;
    std::vector<effective_storey_owner> storey_owners;
    std::vector<std::string_view> standalone_ids;
    std::vector<prefab_attachment_transfer> attachments;
    sha256_stream digest_prefix;
    std::vector<effective_light_frame> light_frames;
    bool metadata_only = false;
};

using effective_enumeration_result = std::variant<std::shared_ptr<const effective_enumeration>, refusal>;

/// Owns reusable layouts during single-threaded generation capture.
[[nodiscard]] std::variant<std::shared_ptr<effective_layout_cache>, refusal>
make_effective_layout_cache(std::shared_ptr<const verified_assets> assets) noexcept;

/// Enumerates admitted rows owned by the root or the caller's immutable backing.
[[nodiscard]] effective_enumeration_result
enumerate_effective_children(std::shared_ptr<const map_root> root, std::shared_ptr<const verified_assets> assets,
                             const effective_enumeration_options& options = {}) noexcept;

} // namespace khaoz::worlddata::map
