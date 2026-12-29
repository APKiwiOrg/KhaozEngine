#pragma once

#include "prefab_asset_index.hpp"
#include "prefab_child_name.hpp"
#include "prefab_slots.hpp"
#include "verified_assets.hpp"

#include <cstddef>
#include <cstdint>
#include <map>
#include <set>
#include <span>
#include <tuple>
#include <vector>

namespace khaoz::worlddata::map {

struct prefab_owner_lookup_work {
    std::size_t prefix_bytes = 0;
    std::size_t suppression_probes = 0;
};

class prefab_asset_targets {
  public:
    prefab_asset_targets(const prefab_definition_index& definitions, const verified_assets* assets,
                         std::span<const prefab_local_materialization> suppressed,
                         prefab_owner_lookup_work* work = nullptr);

    prefab_asset_targets(const prefab_asset_targets&) = delete;
    prefab_asset_targets& operator=(const prefab_asset_targets&) = delete;

    void admit_implicit(std::string_view prefab, std::int64_t limit);
    [[nodiscard]] bool has(prefab_child_key key) const noexcept;
    [[nodiscard]] prefab_slot_targets slots() const noexcept;

  private:
    struct key {
        std::string_view kind;
        prefab_child_name id;
        bool operator<(const key& other) const noexcept;
    };

    struct patch_order {
        bool operator()(patch_key_view a, patch_key_view b) const noexcept { return key_compare(a, b) < 0; }
    };

    struct support_symbol {
        std::string_view kind;
        std::string_view id;
        std::optional<patch_key_view> anchor;
    };

    struct support_catalog {
        std::vector<const surface_patch*> patches;
        std::vector<support_symbol> symbols;

        explicit support_catalog(const support_payload& support);
        [[nodiscard]] bool has_patch(patch_key_view wanted) const noexcept;
    };

    struct target {
        const support_catalog* support;
        support_symbol symbol;
    };

    using attachment = std::tuple<std::string_view, std::string_view, std::string_view>;

    struct attachment_before {
        prefab_owner_lookup_work* work;

        [[nodiscard]] bool operator()(const attachment& left, const attachment& right) const noexcept {
            if (work)
                ++work->suppression_probes;
            return left < right;
        }
    };

    const prefab_definition_index& definitions_;
    const verified_assets* assets_;
    std::span<const prefab_local_materialization> materialized_;
    prefab_owner_lookup_work* work_;
    std::set<attachment, attachment_before> suppressed_;
    using placement_index = std::map<std::string_view, const prefab_child*, ordinal_less>;
    using prefix_group = std::vector<const placement_index::value_type*>;

    placement_index placements_;
    std::map<std::size_t, prefix_group> prefixes_;
    std::set<patch_key_view, patch_order> explicit_patches_;
    std::map<const support_payload*, support_catalog> supports_;
    std::map<key, target> implicit_;
    std::optional<key> conflict_;

    [[nodiscard]] const prefab_child* explicit_child(prefab_child_key query) const noexcept;
    [[nodiscard]] const prefab_child*
    find_prefix(std::string_view prefix, std::span<const placement_index::value_type* const> rows) const noexcept;
    [[nodiscard]] const prefab_child* owner(prefab_child_key query) const noexcept;
    [[nodiscard]] bool deferred(prefab_child_key query) const noexcept;
    [[nodiscard]] bool has_patch(patch_key_view patch) const noexcept;
    [[nodiscard]] std::optional<prefab_transform> pose(prefab_child_key query) const noexcept;
    [[nodiscard]] prefab_slot_anchor anchor(std::string_view id, patch_key_view expected) const noexcept;

    void add(key candidate, target entry);
};

} // namespace khaoz::worlddata::map
