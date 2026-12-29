#pragma once

#include "prefab_records.hpp"
#include "typed_payload.hpp"

namespace khaoz::worlddata::map {

struct prefab_local_materialized_child {
    prefab_reference child;
    effective_transform owner_local_pose;
    std::string_view source_digest;
};

struct prefab_local_materialization {
    prefab_reference placement;
    std::string_view resource_id;
    std::string_view resource_sha256;
    std::string_view kind;
    effective_transform placement_frame;
    std::vector<prefab_local_materialized_child> children;
};

struct prefab_asset {
    std::int32_t payload_version;
    std::string_view id;
    std::vector<prefab_child> children;
    std::vector<prefab_reference> roofs;
    std::vector<prefab_local_materialization> materialized_attachments;
    std::string versioned_id;
};

/// Reads an asset envelope without resolving its child slots or captured leaves.
[[nodiscard]] payload_result<prefab_asset> read_prefab_asset(payload_source source,
                                                             const prefab_wire::limits& limits = {}) noexcept;

/// Decodes the envelope for semantic admission before generating its canonical form.
[[nodiscard]] payload_result<prefab_asset> read_prefab_asset_for_validation(payload_source source) noexcept;

/// Checks the canonical collection budgets after semantic admission.
struct prefab_reuse;
void require_prefab_asset_form(const prefab_asset& asset, const prefab_reuse* reuse = nullptr,
                               const prefab_wire::limits& limits = {});

} // namespace khaoz::worlddata::map
