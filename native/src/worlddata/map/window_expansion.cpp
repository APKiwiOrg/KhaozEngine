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

bool window_expansion::need_order::operator()(const patch_need& a, const patch_need& b) const noexcept {
    return a.depth != b.depth ? a.depth < b.depth : key_compare(a.key, b.key) < 0;
}

window_expansion::window_expansion(acquisition_facts& facts, const acquisition_request& request,
                                   const acquisition_window& window, window_reader& reader)
    : facts_(facts), window_(window), reader_(reader), ground_alone_(request.ground_alone),
      places_{[this](std::string_view id) -> const effective_surface& { return look(id); },
              [this](const record_ref& reference) { return facts_.stored(reference); },
              [this](std::string_view id) { return window_.record_pose(id); },
              [this](patch_key_view key) { return facts_.read_at(key) != nullptr; }} {
    require(scope_rectangle(request.scope, rectangle_));
}

void window_expansion::run() {
    if (ground_alone_)
        return finish();
    // What follows asks the source again, so the names are kept first.
    std::vector<record_ref> over;
    for (const auto& record : reader_.over(rectangle_))
        if (const record_ref named{record.id, record.anchor.view()}; !facts_.has_record(named))
            over.push_back(facts_.reference(named));
    for (const auto& named : over)
        take_over(named);
    finish();
    // All ground under the window is found by now. So a floor that only the records below name has none there, and
    // nobody asks for it.
    facts_.stop_searching_floors();
    for (const auto& named : reader_.stored_over(rectangle_))
        take_over(named);
    finish();
}

void window_expansion::finish() {
    while (true) {
        if (!pending_.empty()) {
            next_record();
        } else if (bounded_ != std::pair(footprints_, facts_.captured_surfaces().size())) {
            const auto bounds = reader_.bounds(read_for_carriers_);
            bounded_.emplace(footprints_, facts_.captured_surfaces().size());
            for (const auto key : bounds)
                read_bound(key);
        } else if (!heights_.empty()) {
            next_heights();
        } else if (!carriers_.empty()) {
            next_carriers();
        } else {
            return;
        }
    }
}

void window_expansion::found(patch_key_view key) {
    const auto* surface = facts_.surface(key.surface_id);
    const auto* read = facts_.read_at(key);
    if (surface && surface->ground.role == static_cast<std::uint8_t>(surface_role::paint_override) && read &&
        read->patch && !reader_.meets(*read->patch)) {
        facts_.set_aside(key, true);
        return;
    }
    whole(key, 0);
}

void window_expansion::take_over(record_ref named) {
    if (facts_.has_record(named) || scheduled_.contains(named))
        return;
    const auto reference = facts_.reference(named);
    // A window wider than its scene can lie over a record that the scene knows nothing of.
    if (!window_.holds(reference)) {
        facts_.unavailable(reference.id, reference.anchor, surface_patch_status::unloaded);
        return;
    }
    if (!facts_.read_at(reference.anchor))
        read_bound(reference.anchor);
    // The patch of a ring has told whether it lies over the window.
    const auto* record = facts_.stored(reference);
    if (!facts_.has_record(reference) && !(record && std::holds_alternative<prism_domain>(record->value)))
        schedule(reference, 1);
}

void window_expansion::next_record() {
    const auto [depth, reference] = *pending_.begin();
    pending_.erase(pending_.begin());
    ask(reference.anchor, depth);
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
            whole(reference.anchor, 0);
        else if (fresh)
            beside(reference.anchor, depth);
    }
    if (facts_.has_record(reference) || withheld(reference.anchor))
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
    if (facts_.read_at(key)) {
        ask(key, 0);
        return;
    }
    reader_.read(key, false);
    arrive(key, 0);
}

void window_expansion::arrive(patch_key_view key, std::int64_t depth) {
    const auto* read = facts_.read_at(key);
    if (read->patch && reader_.meets(*read->patch))
        whole(key, depth);
    else
        beside(key, depth);
}

void window_expansion::next_heights() {
    const auto [depth, key] = *heights_.begin();
    heights_.erase(heights_.begin());
    if (facts_.read_at(key)) {
        ask(key, depth);
        return;
    }
    reader_.read(key, false);
    beside(key, depth);
}

void window_expansion::next_carriers() {
    const auto [depth, key] = *carriers_.begin();
    carriers_.erase(carriers_.begin());
    if (facts_.read_at(key))
        return;
    reader_.read(key, false);
    read_for_carriers_.insert(key);
    arrive(key, depth);
}

void window_expansion::ask(patch_key_view key, std::int64_t depth) {
    if (read_for_carriers_.erase(key) == 0)
        return;
    const auto* read = facts_.read_at(key);
    if (!read->aside)
        return;
    key = facts_.key(key);
    for (const auto* record : in_order(*read->patch, window_.held(key))) {
        const record_ref reference{record->id, key};
        if ((std::holds_alternative<wall_strip>(record->value) ||
             std::holds_alternative<vertical_link>(record->value)) &&
            !facts_.has_record(reference))
            follow({depth + 1, reference}, *record);
    }
}

bool window_expansion::withheld(patch_key_view key) const {
    const auto* read = facts_.read_at(key);
    return read && read->status == surface_patch_status::present && !read->aside && !window_.holds_whole(key);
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
    if (withheld(key)) {
        facts_.unavailable("patch", key, surface_patch_status::unloaded);
        return;
    }
    if (read->patch)
        for (const auto* record : in_order(*read->patch, window_.held(key)))
            give({record->id, key}, *record, depth);
    settle(key);
    // Nothing touches an empty slot, and what touches a patch that is not here is not known.
    if (read->status != surface_patch_status::present)
        return;
    for (const auto& record : reader_.incidents(key))
        schedule({record.id, record.anchor.view()}, depth + 1);
}

void window_expansion::beside(patch_key_view key, std::int64_t depth) {
    key = facts_.key(key);
    const auto* read = facts_.read_at(key);
    if (!read->patch)
        return;
    facts_.set_aside(key, true);
    if (ground_alone_)
        return;
    for (const auto* record : in_order(*read->patch, window_.held(key))) {
        if (covers_cells_of(key, *record))
            continue;
        const record_ref reference{record->id, key};
        const auto listed = window_.lies_over(reference);
        if (listed.has_value() ? *listed : lies_over(*record))
            give(reference, *record, depth);
        else if (!listed.has_value() || std::holds_alternative<prism_domain>(record->value))
            follow({depth + 1, reference}, *record);
    }
    settle(key);
}

void window_expansion::follow(const record_need& need, const topology_record& record) {
    if (const auto* ring = std::get_if<prism_domain>(&record.value)) {
        if (facts_.has_record(ring->space)) {
            schedule(need.reference, need.depth);
            return;
        }
        reader_.reserve(96);
        rings_[facts_.reference(ring->space)].push_back(need.reference);
        return;
    }
    if (lies_over(record)) {
        schedule(need.reference, need.depth);
        return;
    }
    visit_elsewhere(record, places_, [&](patch_key_view anchor) {
        const auto key = facts_.key(anchor);
        if (!read_for_carriers_.contains(need.reference.anchor) || is_near(key))
            carriers_.insert({need.depth, key});
        auto& standing = standing_[key];
        if (!standing.empty() && compare_record_ref(standing.back().reference, need.reference) == 0)
            return;
        reader_.reserve(96);
        standing.push_back(need);
    });
}

void window_expansion::settle(patch_key_view key) {
    if (const auto standing = standing_.extract(key))
        for (const auto& need : standing.mapped())
            if (const auto* record = facts_.stored(need.reference))
                follow(need, *record);
}

const effective_surface& window_expansion::look(std::string_view id) {
    if (const auto* held = facts_.surface(id))
        return *held;
    if (!looked_ || looked_->ground.id != id)
        looked_ = reader_.look(id);
    return *looked_;
}

bool window_expansion::is_near(patch_key_view key) const {
    const fp::FpScope scope;
    return rectangle_.touches(slots_around(scope, key, places_));
}

bool window_expansion::lies_over(const topology_record& record) const {
    const fp::FpScope scope;
    return record_lies_over(scope, record, places_, [&](const auto& extent) { return rectangle_.touches(extent); });
}

void window_expansion::give(record_ref reference, const topology_record& record, std::int64_t depth) {
    if (!facts_.give(reference))
        return;
    if (std::holds_alternative<space_footprint>(record.value))
        ++footprints_;
    visit_surfaces(record.value, [&](std::string_view id) { reader_.surface(id); });
    visit_references(record.value, [&](record_ref named) { schedule(named, depth + 1); });
    if (const auto heights = heights_of(record.value);
        heights && (!facts_.read_at(*heights) || read_for_carriers_.contains(*heights))) {
        reader_.reserve(64);
        heights_.insert({depth, facts_.key(*heights)});
    }
    if (const auto rings = rings_.extract(reference))
        for (const auto ring : rings.mapped())
            schedule(ring, depth + 1);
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
