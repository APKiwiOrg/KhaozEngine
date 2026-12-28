#pragma once

#include "prefab_asset.hpp"
#include "prefab_inventory_count.hpp"

#include <array>
#include <map>
#include <set>
#include <vector>

namespace khaoz::worlddata::map::inventory {

enum class leaf_kind : std::uint8_t { support, light };
using attachment_key = std::pair<leaf_kind, std::string_view>;
using attachment_edges = std::set<attachment_key>;

struct attachment_edge {
    std::string_view placement;
    std::string_view kind;
    std::string_view resource_id;
};

class suppressions {
  public:
    void add(const attachment_edge& edge);
    [[nodiscard]] const attachment_edges* find(std::string_view placement) const noexcept;

  private:
    std::map<std::string_view, attachment_edges> rows_;
};

struct inventoried_prefab {
    std::unique_ptr<const payload_file<prefab_asset>> file;
    suppressions suppressed;
    std::optional<prefab_expansion_work> measured;
};

class inventory_assets {
  public:
    inventory_assets(const asset_graph& graph, counter& count) : graph_(graph), count_(count) {}

    [[nodiscard]] inventoried_prefab* retained(const prefab_instance& instance);
    void placement(const prefab_inventory_placement& row, const suppressions& excluded, bool allow_opaque);

  private:
    using interval = std::pair<std::size_t, std::size_t>;

    struct leaf_inventory {
        std::multimap<attachment_key, std::size_t> ordinals;
        std::map<const attachment_edges*, std::vector<std::size_t>> omissions;

        [[nodiscard]] std::span<const std::size_t> excluded(const asset_descriptor& leaf, const attachment_edges* rows);
        std::array<std::map<interval, std::optional<prefab_expansion_work>>, 2> totals;
    };

    void range(const asset_descriptor& leaf, leaf_inventory& indexes, interval bounds,
               std::span<const std::size_t> omitted, bool allow_opaque);
    void support(std::string_view id, bool allow_opaque);
    void light(std::string_view id, bool allow_opaque);

    const asset_graph& graph_;
    counter& count_;
    std::map<std::string_view, inventoried_prefab> prefabs_;
    std::map<const asset_descriptor*, leaf_inventory> leaves_;
    std::map<std::string_view, std::optional<prefab_expansion_work>> supports_;
    std::map<std::string_view, bool> lights_;
    std::set<std::string_view> opaque_supports_;
    std::set<std::string_view> opaque_lights_;
};

} // namespace khaoz::worlddata::map::inventory
