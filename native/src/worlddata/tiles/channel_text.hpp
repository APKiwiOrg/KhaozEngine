#pragma once

#include "khaoz/worlddata/tiles_read.hpp"
#include "manifest_text.hpp"
#include "row_tally.hpp"

#include <cstdint>
#include <string_view>

namespace khaoz::worlddata::tiles {

/// Appends the units and names their bytes.
[[nodiscard]] text_range add_units(row_tally<std::uint8_t>& text, std::u16string_view units);

/// The same for a stored text. An absent one appends nothing and is two zeros.
[[nodiscard]] text_range add_text(row_tally<std::uint8_t>& text, const nullable_manifest_text& value);

} // namespace khaoz::worlddata::tiles
