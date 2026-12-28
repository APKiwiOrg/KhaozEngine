#include "membership_view_cache.hpp"

#include "space_geometry.hpp"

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

std::vector<std::string_view> prism_ids(std::span<const topology_record* const> records) {
    std::vector<std::string_view> ids;
    for (const auto* record : records)
        if (record != nullptr && std::holds_alternative<prism_domain>(record->value))
            ids.push_back(record->id);
    std::ranges::sort(ids);
    const auto repeated = std::ranges::unique(ids);
    ids.erase(repeated.begin(), repeated.end());
    return ids;
}

} // namespace

struct membership_view_cache::boundary_slot {
    boundary_key key;
    std::atomic<bool> made{false};
    std::variant<std::string, membership_cold_failure> value;
};

struct membership_view_cache::prism_slot {
    std::string_view id;
    std::optional<resource_pose> pose;
    bool read = false;
    std::atomic<bool> made{false};
    prism_polygon_result rings;
};

membership_view_cache::membership_view_cache(const map_effective_view& view,
                                             std::span<const topology_record* const> records)
    : view_(view) {
    const auto keys = boundary_keys(records);
    boundaries_ = std::make_unique<boundary_slot[]>(keys.size());
    boundary_count_ = keys.size();
    for (std::size_t i = 0; i < keys.size(); ++i)
        boundaries_[i].key = keys[i];
    const auto ids = prism_ids(records);
    prisms_ = std::make_unique<prism_slot[]>(ids.size());
    prism_count_ = ids.size();
    for (std::size_t i = 0; i < ids.size(); ++i)
        prisms_[i].id = ids[i];
    auto remaining = ids.size();
    if (remaining == 0)
        return;
    for (const auto& row : view.records) {
        auto* slot = find_prism(row.reference.id);
        if (slot != nullptr && !slot->read) {
            slot->read = true;
            slot->pose = pose_for(row.pose);
            if (--remaining == 0)
                break;
        }
    }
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
            auto value = occupied_boundary(view_, found->key.first, found->key.second);
            if (const auto* failure = std::get_if<membership_cold_failure>(&value);
                failure && allocation_failed(failure->reason))
                return membership_allocation_failure();
            found->value = std::move(value);
            found->made.store(true, std::memory_order_release);
        }
    }
    if (const auto* failure = std::get_if<membership_cold_failure>(&found->value))
        return *failure;
    return membership_boundary_identity{found->key.first, found->key.second, std::get<std::string>(found->value)};
}

membership_view_cache::prism_slot* membership_view_cache::find_prism(std::string_view id) const noexcept {
    const auto slots = std::span{prisms_.get(), prism_count_};
    const auto found = std::ranges::lower_bound(slots, id, {}, &prism_slot::id);
    return found == slots.end() || found->id != id ? nullptr : &*found;
}

const resource_pose* membership_view_cache::prism_pose(std::string_view id) const noexcept {
    const auto* slot = find_prism(id);
    return slot == nullptr ? nullptr : pose_ptr(slot->pose);
}

const prism_polygon_result& membership_view_cache::prism_rings(const fp::FpScope& scope,
                                                               const topology_record& record) const {
    // Every prism of the view has a slot.
    auto& slot = *find_prism(record.id);
    if (!slot.made.load(std::memory_order_acquire)) {
        const std::scoped_lock lock(guard_);
        if (!slot.made.load(std::memory_order_relaxed)) {
            auto rings = prepare_prism_rings(scope, std::get<prism_domain>(record.value).footprint,
                                             std::size_t{64} * 1024 * 1024, true, pose_ptr(slot.pose));
            if (const auto* failure = std::get_if<membership_prepare_failure>(&rings);
                failure && allocation_failed(failure->reason))
                throw membership_allocation_failure();
            slot.rings = std::move(rings);
            slot.made.store(true, std::memory_order_release);
        }
    }
    return slot.rings;
}

} // namespace khaoz::worlddata::map
