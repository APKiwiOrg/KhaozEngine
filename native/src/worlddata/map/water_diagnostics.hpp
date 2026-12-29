#pragma once

#include "surface_storage.hpp"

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

} // namespace khaoz::worlddata::map
