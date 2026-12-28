#pragma once

#include "acquisition_facts.hpp"

#include <functional>

namespace khaoz::worlddata::map {

using bound_surface_lookup = std::function<const effective_surface&(std::string_view)>;

/// Charge every fresh slot before returning any of the keys to the payload reader.
[[nodiscard]] std::vector<patch_key_view> collect_native_bound_slots(const space_scope& scope,
                                                                     const acquisition_facts& facts,
                                                                     const acquisition_keys& reserved,
                                                                     const bound_surface_lookup& surface);

} // namespace khaoz::worlddata::map
