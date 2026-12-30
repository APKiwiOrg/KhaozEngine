#pragma once

#include "prefab_asset.hpp"
#include "refusal_error.hpp"

#include <map>

namespace khaoz::worlddata::map {

using prefab_key_index = std::pair<std::string_view, std::string_view>;
using prefab_definition_index = std::map<prefab_key_index, const prefab_child*>;

inline prefab_key_index definition_key(prefab_child_key key) noexcept { return {key.kind, key.key}; }

inline refusal& describe_child(refusal& error, prefab_child_key key) noexcept {
    error.child_key_kind(key.kind).child_kind(key.kind);
    if (key.key.data())
        error.child_key(key.key).entity_id(key.key);
    return error;
}

inline prefab_definition_index index_prefab_definitions(std::span<const prefab_child> children) {
    prefab_definition_index result;
    for (const auto& child : children) {
        if (!result.try_emplace(definition_key(child.key), &child).second) {
            auto error = refusal(refusal_reason::identity_duplicate);
            describe_child(error, child.key)
                .subject_kind("prefab child")
                .index(static_cast<std::int32_t>(&child - children.data()));
            reject(error);
        }
    }
    return result;
}

} // namespace khaoz::worlddata::map
