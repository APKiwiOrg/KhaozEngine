#pragma once

#include "version_facts.hpp"

#include <optional>
#include <span>

namespace khaoz::worlddata::tiles {

struct stray_region_change {
    region_coord coord;
    const region_block* body;
    change_cause cause;
};

struct stray_change {
    bool present;
    change_cause cause;
};

/// Finds the change to the world's stray flag after replacing these region bodies.
[[nodiscard]] std::optional<stray_change> stage_strays(const version& base,
                                                       std::span<const stray_region_change> changes);

} // namespace khaoz::worlddata::tiles
