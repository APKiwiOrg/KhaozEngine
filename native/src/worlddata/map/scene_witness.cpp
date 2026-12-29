#include "scene_witness.hpp"

#include "map_text.hpp"

namespace khaoz::worlddata::map {
namespace {

std::string patch_id(patch_key_view key) {
    return std::string(key.surface_id)
        .append("/")
        .append(std::to_string(key.slot_x))
        .append("/")
        .append(std::to_string(key.slot_z));
}

std::string range_id(const space_empty_range& range) {
    const auto& slots = range.slots;
    return std::string(range.surface_id)
        .append("/")
        .append(std::to_string(slots.min_x))
        .append("/")
        .append(std::to_string(slots.min_z))
        .append("/")
        .append(std::to_string(slots.max_x))
        .append("/")
        .append(std::to_string(slots.max_z));
}

} // namespace

bool scene_identity_less::operator()(const scene_resource_identity& left,
                                     const scene_resource_identity& right) const noexcept {
    const auto kind = ordinal_compare(left.kind, right.kind);
    return kind == 0 ? ordinal_compare(left.id, right.id) < 0 : kind < 0;
}

void scene_witness_inventory::add(keys& set, std::span<const scene_dependency_key> rows) {
    for (const auto row : rows)
        set.insert({std::string(row.kind), std::string(row.id)});
}

void scene_witness_inventory::require(std::span<const scene_dependency_key> rows) { add(required_, rows); }
void scene_witness_inventory::present(std::span<const scene_dependency_key> rows) { add(present_, rows); }
void scene_witness_inventory::empty(std::span<const scene_dependency_key> rows) { add(empty_, rows); }
void scene_witness_inventory::unavailable(std::span<const scene_dependency_key> rows) { add(unavailable_, rows); }

void scene_witness_inventory::observe(const map_effective_view& view) {
    for (const auto& row : view.reads) {
        if (row.status != surface_patch_status::present)
            continue;
        scene_resource_identity key{"Patch", patch_id(row.key)};
        required_.insert(key);
        present_.insert(std::move(key));
    }
    for (const auto& row : view.unavailable) {
        scene_resource_identity key{"Patch", patch_id(row.key)};
        required_.insert(key);
        unavailable_.insert(std::move(key));
    }
    for (const auto& range : view.known_empty)
        empty_.insert({"SurfaceRange", range_id(range)});
}

void scene_witness_inventory::finish(std::string_view scope_digest) {
    for (const auto& key : required_)
        if (!unavailable_.contains(key) && !empty_.contains(key))
            present_.insert(key);
    if (required_.empty() && empty_.empty())
        empty_.insert({"Scene", std::string(scope_digest)});
}

void scene_witness_inventory::publish(scene_witness& result, bool complete, bool whole) {
    const auto take = [](keys& from, auto& into) {
        into.reserve(from.size());
        while (!from.empty())
            into.push_back(std::move(from.extract(from.begin()).value()));
    };
    take(required_, result.required);
    take(present_, result.present);
    if (complete)
        take(empty_, result.known_empty);
    take(unavailable_, result.unavailable);
    result.complete_for_scope = complete;
    result.whole_world_complete = whole;
}

} // namespace khaoz::worlddata::map
