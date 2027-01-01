#include "room_rings.hpp"

#include "map_text.hpp"

#include <algorithm>
#include <vector>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

const prism_domain* ring_of(const topology_record& record) noexcept { return std::get_if<prism_domain>(&record.value); }

bool needs_ring(const topology_record& record) noexcept {
    const auto* space = std::get_if<space_record>(&record.value);
    return space && space->kind == space_kind::room && !space->alias_of;
}

struct parted_record {
    const topology_record* record;
    refusal detail;
};

std::optional<parted_record> first_parted(patch_key_view patch, std::span<const topology_record* const> chosen) {
    std::vector<std::string_view> ringed;
    for (const auto* record : chosen)
        if (const auto* ring = ring_of(*record)) {
            ringed.push_back(ring->space.id);
            if (ring->space.anchor != patch)
                return parted_record{record, refusal(reason::space_prism_patch_mismatch)
                                                 .record_id(record->id)
                                                 .space_id(ring->space.id)
                                                 .patch(patch)
                                                 .expected_patch(ring->space.anchor)
                                                 .field_path("Space.Anchor")};
        }
    std::ranges::sort(ringed, ordinal_less{});
    for (const auto* record : chosen)
        if (!ring_of(*record) && !std::ranges::binary_search(ringed, record->id, ordinal_less{}))
            return parted_record{record, refusal(reason::space_prism_patch_mismatch)
                                             .space_id(record->id)
                                             .patch(patch)
                                             .actual_count(0)
                                             .expected_count(1)};
    return {};
}

} // namespace

std::optional<refusal> parted_room_ring(patch_key_view patch, std::span<const topology_record> records) {
    std::vector<const topology_record*> chosen;
    for (const auto& record : records)
        if (ring_of(record) || needs_ring(record))
            chosen.push_back(&record);
    auto parted = first_parted(patch, chosen);
    return parted ? std::optional(std::move(parted->detail)) : std::nullopt;
}

std::optional<refusal> parted_room_ring(std::span<const prefab_child> children) {
    struct row {
        patch_key_view anchor;
        const topology_record* record;
        const prefab_child* child;
    };
    std::vector<row> rows;
    for (const auto& child : children)
        if (const auto* value = std::get_if<prefab_record_child>(&child.value)) {
            const auto& record = value->envelope.data().records.front();
            if (ring_of(record) || needs_ring(record))
                rows.push_back({value->anchor, &record, &child});
        }
    // A stable sort hides a failed allocation on Linux, so the place among the children decides within a patch.
    std::ranges::sort(rows, [](const row& a, const row& b) {
        const auto order = key_compare(a.anchor, b.anchor);
        return order == 0 ? a.child < b.child : order < 0;
    });
    std::vector<const topology_record*> chosen;
    for (std::size_t first = 0, last = 0; first < rows.size(); first = last) {
        chosen.clear();
        for (; last < rows.size() && rows[last].anchor == rows[first].anchor; ++last)
            chosen.push_back(rows[last].record);
        if (auto parted = first_parted(rows[first].anchor, chosen)) {
            const auto& key = std::ranges::find(std::span(rows), parted->record, &row::record)->child->key;
            return std::move(parted->detail.child_key_kind(key.kind).child_key(key.key));
        }
    }
    return {};
}

} // namespace khaoz::worlddata::map
