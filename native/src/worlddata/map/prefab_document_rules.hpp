#pragma once

#include "map_root.hpp"
#include "prefab_child_rules.hpp"

namespace khaoz::worlddata::map {

class verified_assets;
namespace prefab_document {
struct prefab_base_cache;
}
using prefab_base_result =
    std::variant<std::shared_ptr<const prefab_document::prefab_base_cache>, prefab_child_refusal>;

struct prefab_document_options {
    const verified_assets* assets = nullptr;
    bool partial = false;
};

/// Validates authored prefab sections and resolves instance rules when a verified closure is supplied.
[[nodiscard]] std::optional<prefab_child_refusal>
validate_prefab_document(const map_root& document, prefab_document_options options = {}) noexcept;

/// Validates the document and keeps its immutable, unchanged reconciliations for enumeration.
[[nodiscard]] prefab_base_result prepare_prefab_document(const map_root& document,
                                                         std::shared_ptr<const verified_assets> assets,
                                                         bool partial = false) noexcept;

} // namespace khaoz::worlddata::map
