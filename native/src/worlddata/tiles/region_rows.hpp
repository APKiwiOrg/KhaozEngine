#pragma once

#include "region.hpp"

namespace khaoz::worlddata::tiles {

[[nodiscard]] bool canonical_writable(const region_block& value);
[[nodiscard]] std::string encode_region_rows(const region_block& value);
/// Whether both bodies have the same rows, apart from the generation. It throws for a body that has none.
[[nodiscard]] bool same_region_rows(const region_block& lhs, const region_block& rhs);
[[nodiscard]] bool decode_region_rows(std::string_view bytes, region_block& value, std::uint64_t& revision);
/// Reads rows without the fields 6 to 11, whose planes have to match the given ones. The body shares their layers.
[[nodiscard]] bool decode_shared_region_rows(std::string_view bytes, std::span<const region_plane> planes,
                                             region_block& value, std::uint64_t& revision);

} // namespace khaoz::worlddata::tiles
