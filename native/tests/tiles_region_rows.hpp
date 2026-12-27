#pragma once

#include "worlddata/tiles/region_rows.hpp"

namespace khaoz::worlddata::tiles {

/// Whether both bodies have the same rows, apart from the generation. It throws for a body that has none.
[[nodiscard]] bool same_region_rows(const region_block& lhs, const region_block& rhs);
[[nodiscard]] bool decode_region_rows(std::string_view bytes, region_block& value, std::uint64_t& revision);

} // namespace khaoz::worlddata::tiles
