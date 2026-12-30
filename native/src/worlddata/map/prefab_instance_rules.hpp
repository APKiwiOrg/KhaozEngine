#pragma once

#include "building_intent.hpp"
#include "prefab_child_set.hpp"
#include "prefab_implicit_children.hpp"
#include "prefab_reconcile.hpp"
#include "prefab_reuse.hpp"

namespace khaoz::worlddata::map::prefab_document {

class instance_rules {
  public:
    instance_rules(const verified_assets& assets, std::int64_t maximum_placed_implicit_children)
        : assets_(assets), placed_sum_(maximum_placed_implicit_children) {}

    void check(const prefab_instance& instance);
    void retain_bases(prefab_base_cache& cache) const;
    void check_marker_names(const building_intent_records* intent) const;

  private:
    struct checked_base {
        std::shared_ptr<const reconciled_prefab> reconciled;
        prefab_child_set targets;
        bool needs_parent;
    };

    struct base_rules {
        explicit base_rules(prefab_asset source) : original(std::move(source)) {}

        prefab_asset original;
        std::optional<checked_base> checked;
        std::shared_ptr<const prefab_definition_facts> facts;
        std::vector<const prefab_child*> markers;
        bool finished = false;
    };

    struct marker_batch {
        const prefab_instance* instance;
        std::span<const prefab_child* const> shared;
        std::vector<prefab_child> own;
    };

    base_rules& base(const prefab_instance& instance);
    void check_base(base_rules& source, const prefab_instance& instance);
    void check_modified(base_rules& source, const prefab_instance& instance);

    const verified_assets& assets_;
    prefab_placed_child_sum placed_sum_;
    std::map<const prefab_asset*, base_rules> bases_;
    std::vector<marker_batch> markers_;
};

} // namespace khaoz::worlddata::map::prefab_document
