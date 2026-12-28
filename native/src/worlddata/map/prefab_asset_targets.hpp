#pragma once

#include "prefab_asset_index.hpp"
#include "prefab_slots.hpp"
#include "verified_assets.hpp"

#include <map>
#include <set>

namespace khaoz::worlddata::map {

class prefab_asset_targets {
  public:
    prefab_asset_targets(const prefab_definition_index& definitions, const verified_assets* assets,
                         std::span<const prefab_local_materialization> suppressed);

    void admit_implicit();
    [[nodiscard]] bool has(prefab_child_key key) const noexcept;
    [[nodiscard]] prefab_slot_targets slots() const noexcept;

  private:
    struct name {
        std::array<std::string_view, 5> pieces{};
        [[nodiscard]] int compare(const name& other) const noexcept;
        [[nodiscard]] refusal_text diagnostic() const noexcept;
    };

    struct key {
        std::string_view kind;
        name id;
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

    const prefab_definition_index& definitions_;
    const verified_assets* assets_;
    std::set<std::tuple<std::string_view, std::string_view, std::string_view>> suppressed_;
    std::map<std::string_view, const prefab_child*, ordinal_less> placements_;
    std::set<patch_key_view, patch_order> explicit_patches_;
    std::map<const support_payload*, support_catalog> supports_;
    std::map<key, target> implicit_;
    std::optional<key> conflict_;

    [[nodiscard]] const prefab_child* explicit_child(prefab_child_key query) const noexcept;
    [[nodiscard]] const prefab_child* owner(prefab_child_key query) const noexcept;
    [[nodiscard]] bool deferred(prefab_child_key query) const noexcept;
    [[nodiscard]] bool has_patch(patch_key_view patch) const noexcept;
    [[nodiscard]] std::optional<prefab_transform> pose(prefab_child_key query) const noexcept;
    [[nodiscard]] prefab_slot_anchor anchor(std::string_view id, patch_key_view expected) const noexcept;

    void add(key candidate, target entry);
};

} // namespace khaoz::worlddata::map
