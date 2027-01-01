#pragma once

#include "square_bytes.hpp"

namespace khaoz::worlddata::nav {

/// Writes the records of one body, and nothing when it has none in the square.
void write_descents(byte_sink& sink, const square_facts& facts, std::size_t body);
/// Reads the records of the body whose links were read last.
void read_descents(byte_source& input, square_facts& facts);
/// Refuses records that do not belong to the links of a body, or that say what no bake finds. The section is the one to
/// name.
void check_descents(const square_facts& facts, uint32_t body, uint32_t section);

} // namespace khaoz::worlddata::nav
