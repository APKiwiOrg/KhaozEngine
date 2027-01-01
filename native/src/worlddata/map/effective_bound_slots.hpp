#pragma once

#include "native_bound_slots.hpp"
#include "surface_page_lookup.hpp"

namespace khaoz::worlddata::map {

/// One window collects its bounds more than once, and its checks count on.
[[nodiscard]] std::vector<patch_key_view> collect_effective_bound_slots(const space_scope& scope,
                                                                        const acquisition_facts& facts,
                                                                        const acquisition_keys& reserved,
                                                                        const bound_surface_lookup& surface,
                                                                        surface_page_budget& checks);

} // namespace khaoz::worlddata::map
