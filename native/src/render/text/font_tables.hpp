#pragma once

#include <cstdint>
#include <span>

namespace khaoz::render::text {

// Refuses a TrueType file whose tables do not lie inside it or are shorter than the counts in them say.
void check_tables(std::span<const uint8_t> file);

} // namespace khaoz::render::text
