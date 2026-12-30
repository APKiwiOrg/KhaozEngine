#include "prism_peer_ancestors.hpp"

#include "membership_bound_context.hpp"
#include "prism_peer_work.hpp"
#include "refusal_error.hpp"
#include "space_links.hpp"

#include <utility>

namespace khaoz::worlddata::map::prism_coverage {
namespace {

constexpr std::size_t node_bytes = 64;
constexpr std::size_t table_bytes = 128;
constexpr std::size_t chain_bytes = 160;

const topology_record* find_link(const map_effective_view& view, const std::optional<record_ref>& link) {
    if (!link)
        return nullptr;
    const auto found = view.record(*link);
    if (found.record == nullptr || !std::holds_alternative<space_record>(found.record->value))
        throw membership_cold_failure{membership_status::invalid, record_refusal(*link, found, "MapSpaceDoc")};
    return found.record;
}

[[noreturn]] void reject_cycle(refusal_reason reason, std::string_view id) {
    space_refusal failure{reason};
    failure.space_id = id;
    failure.detail.space_id(id);
    throw membership_cold_failure{membership_status::invalid, std::move(failure)};
}

bool first_visit(std::set<std::string_view>& visited, std::string_view id, workspace::charge& temporary) {
    if (visited.contains(id))
        return false;
    temporary.reserve(node_bytes);
    visited.insert(id);
    return true;
}

} // namespace

bool peer_ancestors::related(std::size_t first, std::size_t second) {
    return first == second || contains(second, spaces_[first].record->id) ||
           contains(first, spaces_[second].record->id);
}

bool peer_ancestors::compare_candidate(std::size_t first, std::size_t second, std::size_t& steps) {
    charge_work(steps, 1, {peer_budget, peer_limit});
    return !related(first, second);
}

bool peer_ancestors::contains(std::size_t owner, std::string_view ancestor) {
    if (!chains_) {
        live_.reserve(table_bytes);
        chains_.emplace();
    }
    auto entry = chains_->lower_bound(owner);
    if (entry == chains_->end() || entry->first != owner) {
        live_.reserve(chain_bytes);
        entry = chains_->try_emplace(entry, owner);
        build(entry->second, *spaces_[owner].record);
    }
    auto& path = entry->second;
    if (path.resolved.contains(ancestor))
        return true;
    while (path.next < path.parents.size()) {
        const auto id = canonical(*path.parents[path.next]);
        if (!path.resolved.contains(id)) {
            live_.reserve(node_bytes);
            path.resolved.insert(id);
        }
        ++path.next;
        if (id == ancestor)
            return true;
    }
    return false;
}

void peer_ancestors::build(chain& result, const topology_record& owner) {
    workspace::charge visited_bytes(memory_);
    visited_bytes.reserve(table_bytes);
    std::set<std::string_view> visited;
    auto next = &owner;
    std::size_t reserved = 0;
    while (next != nullptr) {
        if (!first_visit(visited, next->id, visited_bytes))
            reject_cycle(refusal_reason::space_parent_cycle, next->id);
        if (next != &owner) {
            if (result.parents.size() == reserved) {
                const auto slots = reserved == 0 ? 1 : 2 * reserved;
                live_.reserve(slots, sizeof(const topology_record*));
                result.parents.reserve(slots);
                live_.release(reserved * sizeof(const topology_record*));
                reserved = slots;
            }
            result.parents.push_back(next);
        }
        next = find_link(view_, std::get<space_record>(next->value).parent);
    }
}

std::string_view peer_ancestors::canonical(const topology_record& node) const {
    const auto rank = spaces_.find(node.id);
    if (rank != no_space && spaces_[rank].owner != no_space)
        return spaces_[spaces_[rank].owner].record->id;

    workspace::charge visited_bytes(memory_);
    visited_bytes.reserve(table_bytes);
    std::set<std::string_view> visited;
    auto next = &node;
    while (true) {
        if (!first_visit(visited, next->id, visited_bytes))
            reject_cycle(refusal_reason::space_alias_cycle, next->id);
        const auto* alias = find_link(view_, std::get<space_record>(next->value).alias_of);
        if (alias == nullptr)
            return next->id;
        next = alias;
    }
}

} // namespace khaoz::worlddata::map::prism_coverage
