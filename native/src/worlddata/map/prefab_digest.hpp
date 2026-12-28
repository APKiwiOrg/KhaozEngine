#pragma once

#include "prefab_records.hpp"

namespace khaoz::worlddata::map {

using prefab_digest_result = std::variant<std::string, refusal>;

/// Hashes the canonical child, returning a refusal if the digest cannot be produced.
[[nodiscard]] prefab_digest_result prefab_child_digest(const prefab_child& child) noexcept;

[[nodiscard]] prefab_digest_result effective_world_frame_digest(std::string_view descriptor,
                                                                effective_transform frame) noexcept;
[[nodiscard]] prefab_digest_result effective_roof_digest(const prefab_reference& roof) noexcept;

/// Hashes the captured digest and the two effective poses that determine its frame.
[[nodiscard]] prefab_digest_result prefab_frame_digest(std::string_view source_digest,
                                                       const effective_transform& placement_frame,
                                                       const effective_transform& owner_local_pose) noexcept;

} // namespace khaoz::worlddata::map
