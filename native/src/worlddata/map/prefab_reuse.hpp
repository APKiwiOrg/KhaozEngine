#pragma once

#include "prefab_asset.hpp"

#include <map>
#include <optional>
#include <set>

namespace khaoz::worlddata::map {

using prefab_fact_key = std::pair<std::string_view, std::string_view>;

struct prefab_child_fact {
    std::string digest;
    std::size_t bytes;
    prefab_wire::collection_usage collections;
    bool identity_pose;
    std::optional<std::string> frame_digest{};
};

using prefab_definition_facts = std::map<prefab_fact_key, prefab_child_fact>;

struct prefab_reuse_work {
    std::size_t digests_written = 0;
    std::size_t forms_written = 0;
    std::size_t verdicts_checked = 0;
};

struct prefab_reuse {
    const prefab_definition_facts& facts;
    std::set<prefab_fact_key> changed;
    prefab_reuse_work* work = nullptr;

    [[nodiscard]] const prefab_child_fact* find(prefab_child_key key) const noexcept;
};

[[nodiscard]] prefab_child_fact capture_prefab_child_fact(const prefab_child& child);
[[nodiscard]] prefab_definition_facts capture_prefab_definition(const prefab_asset& asset);
[[nodiscard]] prefab_reuse reuse_prefab_children(const prefab_asset& asset, std::span<const prefab_override> overrides,
                                                 const prefab_definition_facts& facts);

} // namespace khaoz::worlddata::map
