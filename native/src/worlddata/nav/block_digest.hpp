#pragma once

#include "block_facts.hpp"

namespace khaoz::worlddata::nav {

/// The digest of the facts of a block that another square can rely on: its columns, where a body stands and rests, and
/// the notes, steps and links that lead into another square. Zero for a block without anything.
[[nodiscard]] digest256 block_digest(const block_facts& facts, block_place place);

} // namespace khaoz::worlddata::nav
