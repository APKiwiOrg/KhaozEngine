#pragma once

#include "prefab_records.hpp"
#include "typed_payload.hpp"

namespace khaoz::worlddata::map {

struct support_payload {
    std::int32_t payload_version;
    std::vector<prefab_surface> surfaces;
    std::vector<surface_patch> patches;
    std::optional<record_ref> space;
    std::vector<prefab_reference_slot> references;
};

/// Reads the support envelope and validates its ground and scoped references.
[[nodiscard]] payload_result<support_payload> read_support_payload(payload_source source,
                                                                   payload_claim claim = payload_claim::require,
                                                                   const prefab_wire::limits& limits = {},
                                                                   payload_form form = payload_form::retain) noexcept;

} // namespace khaoz::worlddata::map
