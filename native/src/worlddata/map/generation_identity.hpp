#pragma once

#include "authored_identity.hpp"
#include "generation_files.hpp"

#include <map>
#include <string_view>

namespace khaoz::worlddata::map {

struct pinned_entry {
    const surface_index_entry* entry;
    const patch_content_cell* cell;
};
using pinned_entries = std::map<patch_key_view, pinned_entry, surface_detail::key_less>;

[[nodiscard]] std::optional<map_tile_failure> read_generation_entries(const generation_files& files,
                                                                      pinned_entries& entries);
[[nodiscard]] map_tile_failure unavailable_generation_file(surface_patch_status status, surface_file_kind kind,
                                                           std::string_view sha256, const surface_page_key* patch,
                                                           std::optional<refusal> detail = {});

/// MapAuthoredIdentityV2.Compute without its checks of the whole document. It reads every page, patch and tile of the
/// generation, one after the other, and holds each against the hashes that name it.
[[nodiscard]] pinned_authored_identity_result hash_generation_identity(map_lease lease, std::string_view closure,
                                                                       const authored_options& options) noexcept;

} // namespace khaoz::worlddata::map
