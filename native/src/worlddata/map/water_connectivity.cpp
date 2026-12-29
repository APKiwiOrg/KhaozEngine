#include "water_connectivity.hpp"

#include "space_links.hpp"
#include "surface_records.hpp"
#include "water_diagnostics.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <set>
#include <tuple>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

water_relation_failure missing_endpoint(record_ref reference, space_lookup_record row) {
    auto finding = record_refusal(reference, row, "MapSpaceDoc");
    std::string message =
        "missing geometry: record '" + std::string(reference.id) + "' " + water_patch_name(reference.anchor);
    message += " (" + std::string(water_patch_status(row.status)) + ")";
    return {std::move(finding), std::move(message)};
}

void unique_reads(water_connectivity_result& result) {
    std::ranges::sort(result.patches, [](patch_key_view a, patch_key_view b) { return key_compare(a, b) < 0; });
    const auto patches = std::ranges::unique(result.patches);
    result.patches.erase(patches.begin(), patches.end());
    const auto less = record_reference_less{};
    std::ranges::sort(result.relations, less);
    const auto relations =
        std::ranges::unique(result.relations, [&](const auto& a, const auto& b) { return !less(a, b) && !less(b, a); });
    result.relations.erase(relations.begin(), relations.end());
}

} // namespace

water_connectivity::water_connectivity(const map_effective_view& view) {
    std::vector<record_ref> records;
    records.reserve(view.records.size());
    for (const auto& read : view.records)
        records.push_back(read.reference);
    std::ranges::sort(records, [](record_ref a, record_ref b) {
        const auto ids = ordinal_compare(a.id, b.id);
        return ids == 0 ? key_compare(a.anchor, b.anchor) < 0 : ids < 0;
    });
    for (const auto reference : records) {
        const auto found = view.record(reference);
        if (found.record == nullptr)
            continue;
        if (const auto* portal = std::get_if<cave_portal>(&found.record->value)) {
            add(view, reference, portal->from_space, portal->to_space, std::nullopt);
        } else if (const auto* link = std::get_if<vertical_link>(&found.record->value)) {
            for (const auto& opening : link->openings)
                add(view, opening, link->upper_space, link->lower_space, reference);
        }
    }
}

const water_connectivity::endpoint& water_connectivity::resolve(const map_effective_view& view, record_ref reference) {
    if (const auto found = endpoints_.find(reference); found != endpoints_.end())
        return found->second;
    const auto key = reference;
    std::set<std::string_view, ordinal_less> seen;
    for (;;) {
        const auto read = view.record(reference);
        const auto* space = read.record == nullptr ? nullptr : std::get_if<space_record>(&read.record->value);
        if (space == nullptr)
            return endpoints_.emplace(key, missing_endpoint(reference, read)).first->second;
        const auto& alias = space->alias_of;
        if (!alias)
            return endpoints_.emplace(key, reference).first->second;
        if (!seen.insert(read.record->id).second) {
            space_refusal finding{refusal_reason::space_alias_cycle};
            finding.detail.space_id(read.record->id).record_id(read.record->id).patch(reference.anchor);
            return endpoints_.emplace(key, water_relation_failure{std::move(finding), "invalid space alias cycle"})
                .first->second;
        }
        reference = *alias;
    }
}

void water_connectivity::add(const map_effective_view& view, record_ref aperture, record_ref from, record_ref to,
                             std::optional<record_ref> link) {
    const auto& a = resolve(view, from);
    const auto& b = resolve(view, to);
    const auto* first = std::get_if<record_ref>(&a);
    const auto* second = std::get_if<record_ref>(&b);
    if (first != nullptr && second != nullptr && first->id == second->id)
        return;
    const auto index = edges_.size();
    edges_.push_back({aperture, link, from, to, &a, &b, {}});
    if (first == nullptr && second == nullptr)
        unresolved_.push_back(index);
    for (const auto* owner : std::array{first, second})
        if (owner != nullptr)
            by_owner_[owner->id].push_back(index);
}

water_connectivity_result water_connectivity::join(std::string_view body, exact_value level,
                                                   std::span<const std::string_view> covered,
                                                   const water_aperture_reader& aperture) {
    water_connectivity_result result;
    if (covered.empty()) {
        result.connected = true;
        return result;
    }
    std::map<std::string_view, std::vector<std::string_view>, ordinal_less> adjacency;
    std::set<std::size_t> candidates(unresolved_.begin(), unresolved_.end());
    for (const auto id : covered) {
        adjacency.try_emplace(id);
        if (const auto found = by_owner_.find(id); found != by_owner_.end())
            candidates.insert(found->second.begin(), found->second.end());
    }

    const std::string label = "water body '" + std::string(body) + "'";
    const auto unknown = [&](std::string message, const space_refusal& finding) {
        if (!result.unknown)
            result.unknown.emplace(water_relation_failure{finding, std::move(message)});
    };
    const auto fail = [&](std::string_view what, const water_relation_failure& error) {
        if (error.finding.detail.reason == refusal_reason::out_of_memory)
            throw std::bad_alloc{};
        if (geometry_invalid(error.finding)) {
            auto finding = error.finding;
            if (!finding.detail.has(refusal_field::owner_id))
                finding.detail.owner_id(body);
            result.invalid.push_back(
                {std::move(finding), label + ": " + std::string(what) + " is invalid (" + error.detail + ")"});
        } else {
            unknown(std::string(what) + " (" + error.detail + ")", error.finding);
        }
    };

    for (const auto index : candidates) {
        auto& row = edges_[index];
        const auto* a = std::get_if<record_ref>(row.a);
        const auto* b = std::get_if<record_ref>(row.b);
        if ((a != nullptr && !adjacency.contains(a->id)) || (b != nullptr && !adjacency.contains(b->id)))
            continue;
        result.patches.push_back(row.record.anchor);
        if (const auto& link = row.link; link)
            result.patches.push_back(link->anchor);

        const auto relation =
            row.link ? "link '" + std::string(row.link->id) + "' opening '" + std::string(row.record.id) + "'"
                     : "portal '" + std::string(row.record.id) + "'";
        if (a == nullptr && b == nullptr) {
            const auto& error = std::get<water_relation_failure>(*row.a);
            unknown(relation + " (space '" + std::string(row.from.id) + "' " + error.detail + ")", error.finding);
            continue;
        }
        if (a == nullptr || b == nullptr) {
            const auto& error = std::get<water_relation_failure>(a == nullptr ? *row.a : *row.b);
            fail("space '" + std::string(a == nullptr ? row.from.id : row.to.id) + "'", error);
            continue;
        }

        if (!row.facts)
            row.facts.emplace(aperture({row.record, *a, *b, row.link}));
        if (const auto& facts = row.facts; facts) {
            if (const auto* error = std::get_if<water_relation_failure>(&*facts)) {
                if (error->narrow_aperture)
                    unknown(relation + " is not representable", error->finding);
                else
                    fail(relation, *error);
                continue;
            }
            const auto& bottom = std::get<water_aperture_bottom>(*facts);
            for (const auto& source : bottom.provenance) {
                result.relations.push_back(source);
                result.patches.push_back(source.anchor);
            }
            if (bottom.height < level) {
                adjacency.at(a->id).push_back(b->id);
                adjacency.at(b->id).push_back(a->id);
            }
        }
    }

    std::set<std::string_view, ordinal_less> seen{covered.front()};
    std::vector<std::string_view> pending{covered.front()};
    for (std::size_t i = 0; i < pending.size(); ++i)
        for (const auto next : adjacency.at(pending[i]))
            if (seen.insert(next).second)
                pending.push_back(next);
    result.connected = seen.size() == adjacency.size();
    unique_reads(result);
    return result;
}

} // namespace khaoz::worlddata::map
