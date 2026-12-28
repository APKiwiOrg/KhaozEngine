#pragma once

#include "map_root.hpp"
#include "prefab_child_rules.hpp"

namespace khaoz::worlddata::map {

class verified_assets;

struct prefab_document_options {
    const verified_assets* assets = nullptr;
    bool partial = false;
};

/// Validates authored prefab sections and resolves instance rules when a verified closure is supplied.
[[nodiscard]] std::optional<prefab_child_refusal>
validate_prefab_document(const map_root& document, prefab_document_options options = {}) noexcept;

} // namespace khaoz::worlddata::map
