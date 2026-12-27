#include "membership_view_cache.hpp"

#include <algorithm>
#include <string>
#include <tuple>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map {
namespace {

using boundary_key = std::pair<std::string_view, std::string_view>;

std::vector<boundary_key> boundary_keys(std::span<const topology_record* const> records) {
    std::vector<boundary_key> keys{{"open-top", "open-top"}, {"open-top", "canonical-ceiling"}};
    const auto ceiling = [&](std::string_view owner) {
        keys.emplace_back(owner, "canonical-ceiling");
        keys.emplace_back(owner, "open-top");
    };
    for (const auto* record : records) {
        if (record == nullptr)
            continue;
        if (const auto* footprint = std::get_if<space_footprint>(&record->value)) {
            keys.emplace_back(canonical_boundary_id(footprint->lower), "canonical-floor");
            ceiling(canonical_boundary_id(footprint->upper));
        } else if (const auto* portal = std::get_if<cave_portal>(&record->value)) {
            keys.emplace_back(portal->band_bottom.id, "canonical-floor");
            if (portal->band_top)
                ceiling(portal->band_top->id);
        } else if (std::holds_alternative<prism_domain>(record->value)) {
            keys.emplace_back(record->id, "prism-lower");
            keys.emplace_back(record->id, "prism-upper");
        }
    }
    std::ranges::sort(keys);
    const auto repeated = std::ranges::unique(keys);
    keys.erase(repeated.begin(), repeated.end());
    return keys;
}

} // namespace

struct membership_view_cache::boundary_slot {
    boundary_key key;
    std::atomic<bool> made{false};
    std::variant<std::string, membership_cold_failure> value;
};

membership_view_cache::membership_view_cache(const map_effective_view& view,
                                             std::span<const topology_record* const> records)
    : view_(view) {
    const auto keys = boundary_keys(records);
    boundaries_ = std::make_unique<boundary_slot[]>(keys.size());
    boundary_count_ = keys.size();
    for (std::size_t i = 0; i < keys.size(); ++i)
        boundaries_[i].key = keys[i];
}

membership_view_cache::~membership_view_cache() = default;

membership_boundary_result membership_view_cache::boundary(std::string_view owner, std::string_view role) const {
    const boundary_key key{owner, role};
    const auto slots = std::span{boundaries_.get(), boundary_count_};
    const auto found = std::ranges::lower_bound(slots, key, {}, &boundary_slot::key);
    if (found == slots.end() || found->key != key)
        return membership_cold_failure{membership_status::invalid, {}};
    if (!found->made.load(std::memory_order_acquire)) {
        const std::scoped_lock lock(guard_);
        if (!found->made.load(std::memory_order_relaxed)) {
            found->value = occupied_boundary(view_, found->key.first, found->key.second);
            found->made.store(true, std::memory_order_release);
        }
    }
    if (const auto* failure = std::get_if<membership_cold_failure>(&found->value))
        return *failure;
    return membership_boundary_identity{found->key.first, found->key.second, std::get<std::string>(found->value)};
}

} // namespace khaoz::worlddata::map
