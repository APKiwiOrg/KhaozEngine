#pragma once

#include "native_bound_slots.hpp"

namespace khaoz::worlddata::map {

[[nodiscard]] std::vector<patch_key_view> collect_effective_bound_slots(const space_scope& scope,
                                                                        const acquisition_facts& facts,
                                                                        const acquisition_keys& reserved,
                                                                        const bound_surface_lookup& surface);

} // namespace khaoz::worlddata::map
