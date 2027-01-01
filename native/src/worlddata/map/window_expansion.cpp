#include "window_expansion.hpp"

#include "acquisition_window.hpp"
#include "answer_errors.hpp"
#include "effective_source_geometry.hpp"
#include "normal_form.hpp"
#include "refusal_error.hpp"
#include "surface_scope.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <type_traits>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

/// A scene has read only what its counting records name, so its views give no other record.
std::vector<const topology_record*> in_order(const surface_patch& patch, const held_record_ids* held) {
    std::vector<const topology_record*> rows;
    rows.reserve(patch.data().records.size());
    for (const auto& record : patch.data().records)
        if (record_counts(held, record.id))
            rows.push_back(&record);
    std::ranges::sort(rows, ordinal_less{}, &topology_record::id);
    return rows;
}

template <typename Visit> void visit_surfaces(const record_payload& payload, const Visit& visit) {
    std::visit(
        [&]<typename T>(const T& record) {
            if constexpr (std::is_same_v<T, boundary_chain>) {
                if (record.source_patch)
                    visit(record.source_patch->surface_id);
                for (const auto& vertex : record.vertices)
                    visit(vertex.vertex.surface_id);
            } else if constexpr (std::is_same_v<T, surface_seam>) {
                visit(record.first.patch.surface_id);
                visit(record.second.patch.surface_id);
                visit(record.first.from.surface_id);
                visit(record.first.to.surface_id);
                visit(record.second.from.surface_id);
                visit(record.second.to.surface_id);
                for (const auto& pair : record.pairs) {
                    visit(pair.first.surface_id);
                    visit(pair.second.surface_id);
                }
            } else if constexpr (std::is_same_v<T, cave_portal>) {
                for (const auto& vertex : record.interval)
                    visit(vertex.surface_id);
            } else if constexpr (std::is_same_v<T, horizontal_opening>) {
                visit(record.patch.surface_id);
            } else if constexpr (std::is_same_v<T, space_footprint>) {
                visit(record.lattice.surface_id);
            }
        },
        payload);
}

template <typename Visit> void visit_references(const record_payload& payload, const Visit& visit) {
    const auto optional = [&](const std::optional<record_ref>& reference) {
        if (reference)
            visit(*reference);
    };
    std::visit(
        [&]<typename T>(const T& record) {
            if constexpr (std::is_same_v<T, wall_strip>) {
                visit(record.lower_chain);
                visit(record.upper_chain);
            } else if constexpr (std::is_same_v<T, cave_portal>) {
                visit(record.from_space);
                visit(record.to_space);
                visit(record.band_bottom);
                optional(record.band_top);
            } else if constexpr (std::is_same_v<T, vertical_link>) {
                visit(record.upper_space);
                visit(record.lower_space);
                for (const auto list : {record.openings, record.portals, record.geometry_owners})
                    for (const auto reference : list)
                        visit(reference);
            } else if constexpr (std::is_same_v<T, space_record>) {
                optional(record.parent);
                optional(record.alias_of);
            } else if constexpr (std::is_same_v<T, prism_domain>) {
                visit(record.space);
                visit(record.parent);
            } else if constexpr (std::is_same_v<T, space_footprint>) {
                visit(record.space);
                optional(record.lower.opening);
                optional(record.upper.opening);
            }
        },
        payload);
}

/// The records that bring this one with them.
template <typename Visit> void visit_leaders(const record_payload& payload, const Visit& visit) {
    if (const auto* prism = std::get_if<prism_domain>(&payload)) {
        visit(prism->space);
    } else if (const auto* strip = std::get_if<wall_strip>(&payload)) {
        visit(strip->lower_chain);
        visit(strip->upper_chain);
    } else if (const auto* link = std::get_if<vertical_link>(&payload)) {
        for (const auto list : {link->openings, link->portals})
            for (const auto reference : list)
                visit(reference);
    }
}

std::optional<patch_key_view> heights_of(const record_payload& payload) noexcept {
    if (const auto* chain = std::get_if<boundary_chain>(&payload))
        return chain->source_patch;
    if (const auto* opening = std::get_if<horizontal_opening>(&payload))
        return opening->patch;
    return std::nullopt;
}

} // namespace

bool window_expansion::need_order::operator()(const record_need& a, const record_need& b) const noexcept {
    return a.depth != b.depth ? a.depth < b.depth : compare_record_ref(a.reference, b.reference) < 0;
}

bool window_expansion::need_order::operator()(const height_need& a, const height_need& b) const noexcept {
    return a.depth != b.depth ? a.depth < b.depth : key_compare(a.key, b.key) < 0;
}

window_expansion::window_expansion(acquisition_facts& facts, const acquisition_request& request,
                                   const acquisition_window& window, window_reader& reader)
    : facts_(facts), window_(window), reader_(reader), ground_alone_(request.ground_alone) {
    require(scope_rectangle(request.scope, rectangle_));
}

void window_expansion::run() {
    std::optional<std::pair<std::size_t, std::size_t>> bounded;
    while (true) {
        if (!pending_.empty()) {
            next_record();
        } else if (bounded != std::pair(footprints_, facts_.captured_surfaces().size())) {
            const auto bounds = reader_.bounds();
            bounded.emplace(footprints_, facts_.captured_surfaces().size());
            for (const auto key : bounds)
                read_bound(key);
        } else if (!heights_.empty()) {
            next_heights();
        } else {
            return;
        }
    }
}

void window_expansion::next_record() {
    const auto [depth, reference] = *pending_.begin();
    pending_.erase(pending_.begin());
    if (facts_.has_record(reference))
        return;
    const auto* read = facts_.read_at(reference.anchor);
    const bool fresh = !read;
    if (fresh) {
        reader_.check_depth(depth);
        reader_.read(reference.anchor, true);
        read = facts_.read_at(reference.anchor);
    }
    if (read->patch && (fresh || read->aside)) {
        if (reader_.meets(*read->patch))
            whole(reference.anchor, depth);
        else if (fresh)
            beside(reference.anchor, depth);
    }
    if (facts_.has_record(reference))
        return;
    if (const auto* record = facts_.stored(reference)) {
        give(reference, *record, depth);
        return;
    }
    auto status = read->status;
    if (status == surface_patch_status::present || status == surface_patch_status::known_empty)
        status = surface_patch_status::missing;
    facts_.unavailable(reference.id, reference.anchor, status);
}

void window_expansion::read_bound(patch_key_view key) {
    reader_.read(key, false);
    const auto* read = facts_.read_at(key);
    if (read->patch && reader_.meets(*read->patch))
        whole(key, 0);
    else
        beside(key, 0);
}

void window_expansion::next_heights() {
    const auto [depth, key] = *heights_.begin();
    heights_.erase(heights_.begin());
    if (facts_.read_at(key))
        return;
    reader_.read(key, false);
    beside(key, depth);
}

void window_expansion::whole(patch_key_view key, std::int64_t depth) {
    key = facts_.key(key);
    const auto* read = facts_.read_at(key);
    if (!read)
        return;
    facts_.set_aside(key, false);
    if (ground_alone_)
        return;
    // A scene reads what its windows find before it opens them. Any other patch lacks what its records name, down to
    // the floors.
    if (read->status == surface_patch_status::present && !window_.holds_whole(key)) {
        facts_.unavailable("patch", key, surface_patch_status::unloaded);
        return;
    }
    if (read->patch)
        for (const auto* record : in_order(*read->patch, window_.held(key)))
            give({record->id, key}, *record, depth);
    // Nothing touches an empty slot, and what touches a patch that is not here is not known.
    if (read->status != surface_patch_status::present)
        return;
    for (const auto& record : reader_.incidents(key))
        schedule({record.id, record.anchor.view()}, depth + 1);
}

// No list names the ring of a room, or the strips and links of a placed building. So each patch beside the window is
// asked for the rings that meet it and for what belongs to a record of the window.
void window_expansion::beside(patch_key_view key, std::int64_t depth) {
    key = facts_.key(key);
    const auto* read = facts_.read_at(key);
    if (!read->patch)
        return;
    facts_.set_aside(key, true);
    for (const auto* record : in_order(*read->patch, window_.held(key))) {
        const record_ref reference{record->id, key};
        if (std::holds_alternative<prism_domain>(record->value) && room_meets(*record)) {
            give(reference, *record, depth);
            continue;
        }
        visit_leaders(record->value, [&](record_ref named) {
            if (facts_.has_record(named))
                schedule(reference, depth + 1);
            else
                wait_for(named, reference);
        });
    }
}

bool window_expansion::room_meets(const topology_record& room) const {
    const fp::FpScope scope;
    const auto bounds = ring_extent(scope, room, window_.record_pose(room.id));
    return bounds && rectangle_.touches(*bounds);
}

void window_expansion::give(record_ref reference, const topology_record& record, std::int64_t depth) {
    if (!facts_.give(reference))
        return;
    if (std::holds_alternative<space_footprint>(record.value))
        ++footprints_;
    visit_surfaces(record.value, [&](std::string_view id) { reader_.surface(id); });
    visit_references(record.value, [&](record_ref named) { schedule(named, depth + 1); });
    if (const auto heights = heights_of(record.value); heights && !facts_.read_at(*heights)) {
        reader_.reserve(64);
        heights_.insert({depth, facts_.key(*heights)});
    }
    if (const auto followers = waiting_.extract(reference))
        for (const auto follower : followers.mapped())
            schedule(follower, depth + 1);
}

void window_expansion::wait_for(record_ref named, record_ref follower) {
    reader_.reserve(96);
    waiting_[facts_.reference(named)].push_back(follower);
}

void window_expansion::schedule(record_ref reference, std::int64_t depth) {
    if (blank(reference.id))
        reject(refusal(refusal_reason::schema_value_required)
                   .record_id(reference.id)
                   .patch(reference.anchor)
                   .field_path("Id"));
    if (blank(reference.anchor.surface_id))
        reject(refusal(refusal_reason::schema_value_required)
                   .patch(reference.anchor)
                   .surface_id(reference.anchor.surface_id)
                   .field_path("SurfaceId"));
    if (scheduled_.contains(reference))
        return;
    reader_.reserve(96);
    const auto owned = facts_.reference(reference);
    scheduled_.insert(owned);
    pending_.insert({depth, owned});
}

} // namespace khaoz::worlddata::map
