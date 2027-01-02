#pragma once

#include "prefab_records.hpp"
#include "refusal.hpp"
#include "surface_records.hpp"

#include <optional>
#include <span>

namespace khaoz::worlddata::map {

/// A room and its ring are stored in one patch, so a patch tells alone whether it holds both.
[[nodiscard]] std::optional<refusal> parted_room_ring(patch_key_view patch, std::span<const topology_record> records);

/// The same rule for the records of a building file. The answer names the child.
[[nodiscard]] std::optional<refusal> parted_room_ring(std::span<const prefab_child> children);

} // namespace khaoz::worlddata::map
