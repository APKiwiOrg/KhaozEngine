#pragma once

#include "membership_space_index.hpp"
#include "prism_coverage_workspace.hpp"

#include <map>
#include <optional>
#include <set>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map::prism_coverage {

class peer_ancestors {
  public:
    peer_ancestors(const map_effective_view& view, const membership_space_index& spaces, workspace& memory)
        : view_(view), spaces_(spaces), memory_(memory), live_(memory) {}

    [[nodiscard]] bool related(std::size_t first, std::size_t second);
    [[nodiscard]] bool compare_candidate(std::size_t first, std::size_t second, std::size_t& steps);

  private:
    struct chain {
        std::vector<const topology_record*> parents;
        std::set<std::string_view> resolved;
        std::size_t next = 0;
    };

    [[nodiscard]] bool contains(std::size_t owner, std::string_view ancestor);
    void build(chain& result, const topology_record& owner);
    [[nodiscard]] std::string_view canonical(const topology_record& node) const;

    const map_effective_view& view_;
    const membership_space_index& spaces_;
    workspace& memory_;
    workspace::charge live_;
    std::optional<std::map<std::size_t, chain>> chains_;
};

} // namespace khaoz::worlddata::map::prism_coverage
