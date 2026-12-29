#pragma once

#include "refusal.hpp"
#include "surface_storage.hpp"

#include <optional>
#include <string>
#include <string_view>

namespace khaoz::worlddata::map {

inline std::string water_patch_name(patch_key_view key) {
    return "MapPatchKey { SurfaceId = " + std::string(key.surface_id) + ", SlotX = " + std::to_string(key.slot_x) +
           ", SlotZ = " + std::to_string(key.slot_z) + " }";
}

inline std::string_view water_patch_status(surface_patch_status status) {
    switch (status) {
    case surface_patch_status::present:
        return "Present";
    case surface_patch_status::known_empty:
        return "KnownEmpty";
    case surface_patch_status::unloaded:
        return "Unloaded";
    case surface_patch_status::missing:
        return "Missing";
    case surface_patch_status::corrupt:
        return "Corrupt";
    }
    return "Unloaded";
}

inline std::optional<std::string> water_prism_refusal_text(const refusal& failure) {
    using enum refusal_reason;
    if ((failure.reason == space_prism_separation_invalid || failure.reason == value_nonfinite) &&
        failure.resolution_status() == invalid_resolution)
        return "invalid prism payload or separation";
    if (failure.subject_kind().view() == "storey") {
        if (failure.reason == reference_missing)
            return "missing geometry: declared prism storey";
        if (failure.reason == schema_payload_version_unsupported || failure.reason == authored_ownership_mismatch)
            return "invalid prism/storey instance ownership";
    }
    if (failure.reason == space_prism_parent_mismatch ||
        (failure.reason == reference_kind_mismatch && failure.field_path().view() == "Kind"))
        return "missing geometry: prism parent mismatch";
    if ((failure.reason == patch_unavailable || failure.reason == reference_kind_mismatch) &&
        failure.expected_record_type().view() == "MapSpaceDoc" && failure.has(refusal_field::patch_status)) {
        const auto& patch = failure.patch();
        return "missing geometry: record '" + std::string(failure.record_id().view()) + "' " +
               water_patch_name({patch.surface_id.view(), patch.slot_x, patch.slot_z}) + " (" +
               std::string(water_patch_status(static_cast<surface_patch_status>(failure.patch_status()))) + ")";
    }
    if (failure.reason == reference_missing && failure.has(refusal_field::space_id) &&
        !failure.has(refusal_field::record_id))
        return "missing geometry: occupied space";
    return std::nullopt;
}

} // namespace khaoz::worlddata::map
