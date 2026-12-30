#pragma once

#include "scene_dependencies.hpp"
#include "space_effective_view.hpp"

#include <set>
#include <string>
#include <vector>

namespace khaoz::worlddata::map {

struct scene_resource_identity {
    std::string kind;
    std::string id;
};

struct scene_witness {
    std::string closure_hash;
    std::string generation;
    std::string scope_digest;
    std::vector<scene_resource_identity> required;
    std::vector<scene_resource_identity> present;
    std::vector<scene_resource_identity> known_empty;
    std::vector<scene_resource_identity> unavailable;
    bool complete_for_scope = false;
    bool whole_world_complete = false;
};

struct scene_identity_less {
    bool operator()(const scene_resource_identity& left, const scene_resource_identity& right) const noexcept;
};

/// Accumulates facts in the order they become known and publishes each category in ordinal order.
class scene_witness_inventory {
  public:
    void require(std::span<const scene_dependency_key> rows);
    void present(std::span<const scene_dependency_key> rows);
    void empty(std::span<const scene_dependency_key> rows);
    void unavailable(std::span<const scene_dependency_key> rows);
    void observe(const map_effective_view& view);
    void finish(std::string_view scope_digest);
    [[nodiscard]] std::size_t required_count() const noexcept { return required_.size(); }
    [[nodiscard]] std::uint64_t publication_inventory() const noexcept {
        return 64U * (required_.size() + present_.size() + empty_.size() + unavailable_.size());
    }
    void publish(scene_witness& result, bool complete, bool whole);

  private:
    using keys = std::set<scene_resource_identity, scene_identity_less>;
    static void add(keys& set, std::span<const scene_dependency_key> rows);

    keys required_;
    keys present_;
    keys empty_;
    keys unavailable_;
};

} // namespace khaoz::worlddata::map
