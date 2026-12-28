#pragma once

#include "authored_identity.hpp"
#include "open_map.hpp"

#include <string_view>

namespace khaoz::worlddata::map {

/// MapAuthoredIdentityV2.Compute without its checks of the whole document. It reads every page, patch and tile of the
/// generation, one after the other, and holds each against the hashes that name it.
[[nodiscard]] pinned_authored_identity_result hash_generation_identity(map_lease lease, std::string_view closure,
                                                                       const authored_options& options) noexcept;

} // namespace khaoz::worlddata::map
