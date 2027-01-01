#include "acquisition_facts.hpp"

#include "acquisition_window.hpp"

#include "answer_errors.hpp"
#include "membership_byte_sizes.hpp"
#include "normal_form.hpp"
#include "refusal_error.hpp"
#include "root_surfaces.hpp"
#include "surface_ranges.hpp"

#include <algorithm>
#include <limits>
#include <tuple>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

void validate_read(const patch_answer& answer, bool digest_vouched) {
    const auto key = answer.key.view();
    const auto status = static_cast<std::uint8_t>(answer.status);
    if (blank(key.surface_id))
        reject(refusal(reason::schema_value_required).patch(key).surface_id(key.surface_id).field_path("SurfaceId"));
    if (status > static_cast<std::uint8_t>(surface_patch_status::corrupt))
        reject(refusal(reason::schema_enum_unsupported)
                   .patch(key)
                   .patch_status(status)
                   .field_path("Status")
                   .enum_type("MapPatchStatus")
                   .actual_integer(status));
    if (answer.status == surface_patch_status::present) {
        if (!answer.patch)
            reject(refusal(reason::schema_value_required).patch(key).patch_status(status).field_path("Patch"));
        const auto actual = answer.patch->data().key;
        if (actual != key)
            reject(refusal(reason::authored_value_mismatch)
                       .patch(actual)
                       .expected_patch(key)
                       .patch_status(status)
                       .field_path("Patch.Key"));
        if (!digest_vouched) {
            const auto digest = surface_patch_digest(*answer.patch);
            if (const auto* error = std::get_if<refusal>(&digest))
                reject(*error);
            const auto hex = hex_text(std::get<digest256>(digest));
            if (hex != answer.semantic_sha256)
                reject(refusal(reason::digest_mismatch)
                           .patch(key)
                           .patch_status(status)
                           .field_path("SemanticSha256")
                           .expected_hash(std::string_view(answer.semantic_sha256))
                           .actual_hash(std::string_view(hex)));
        }
    } else if (answer.patch) {
        reject(refusal(reason::acquisition_contract_mismatch).patch(key).patch_status(status).field_path("Patch"));
    }
}

struct empty_event {
    std::int64_t z;
    std::int64_t min_x;
    std::int64_t max_x;
    bool entering;
};

class range_counts {
  public:
    explicit range_counts(std::size_t size) : counts_(size + 1) {}

    void add(std::size_t first, std::size_t last, int delta) noexcept {
        add({first + 1, delta});
        add({last + 1, -delta});
    }

    [[nodiscard]] bool contains(std::size_t index) const noexcept {
        std::int64_t count = 0;
        for (auto i = index + 1; i != 0; i &= i - 1)
            count += counts_[i];
        return count > 0;
    }

  private:
    struct difference {
        std::size_t index;
        int change;
    };

    void add(difference value) noexcept {
        for (auto i = value.index; i < counts_.size(); i += i & (0U - i))
            counts_[i] += value.change;
    }
    std::vector<std::int64_t> counts_;
};

void cover_keys(std::span<const patch_key_view> keys, std::vector<empty_event>& events, acquisition_keys& result) {
    std::vector<std::int64_t> xs;
    xs.reserve(keys.size());
    for (const auto key : keys)
        xs.push_back(key.slot_x);
    std::ranges::sort(xs);
    const auto unique = std::ranges::unique(xs);
    xs.erase(unique.begin(), unique.end());
    const auto column = [&](std::int64_t x) {
        return static_cast<std::size_t>(std::ranges::lower_bound(xs, x) - xs.begin());
    };
    range_counts active(xs.size());
    std::ranges::sort(events, {}, &empty_event::z);
    auto next = events.begin();
    for (const auto key : keys) {
        while (next != events.end() && next->z <= key.slot_z) {
            active.add(column(next->min_x), column(next->max_x), next->entering ? 1 : -1);
            ++next;
        }
        if (active.contains(column(key.slot_x)))
            result.insert(key);
    }
}

} // namespace

std::string_view acquisition_facts::text(std::string_view value) {
    const auto known = strings_.find(value);
    return known != strings_.end() ? *known : *strings_.emplace(value).first;
}

std::uint64_t acquisition_facts::retained_bytes() const noexcept {
    namespace charge = membership_byte_sizes;
    constexpr std::uint64_t surface_row = 240, read_row = 72, record_row = 128, empty_row = 64, unavailable_row = 64;
    static_assert(sizeof(space_empty_range) <= empty_row && sizeof(space_unavailable) <= unavailable_row);
    static_assert(sizeof(effective_surface) <= surface_row && sizeof(space_patch_read) <= read_row &&
                  sizeof(space_record_read) <= record_row);
    static_assert(sizeof(std::shared_ptr<const surface_patch>) <= charge::id);
    return charge::rank * strings_.size() + charge::id * tag_rows_.size() + surface_row * surface_rows_.size() +
           (read_row + charge::id) * read_rows_.size() + record_row * record_rows_.size() +
           empty_row * empty_rows_.size() + unavailable_row * unavailable_rows_.size();
}

std::uint64_t acquisition_facts::excluded_bytes() const noexcept {
    namespace charge = membership_byte_sizes;
    constexpr std::uint64_t base = 896, text_node = 64;
    static_assert(!charge::release_container_layout || sizeof(acquisition_facts) <= base);
    static_assert(!charge::release_container_layout || sizeof(std::string) + charge::tree_links <= text_node);
    auto bytes = base;
    for (const auto& value : strings_)
        bytes += text_node - charge::rank + value.size() + 16;
    return bytes;
}

std::shared_ptr<const surface_patch> acquisition_facts::patch_owner(patch_key_view key) const noexcept {
    const auto found = std::ranges::lower_bound(read_rows_, key, surface_detail::key_less{}, &space_patch_read::key);
    if (found == read_rows_.end() || found->key != key)
        return {};
    return patch_owners_[static_cast<std::size_t>(found - read_rows_.begin())];
}

patch_key_view acquisition_facts::key(patch_key_view value) {
    value.surface_id = text(value.surface_id);
    return value;
}

record_ref acquisition_facts::reference(record_ref value) { return {text(value.id), key(value.anchor)}; }

const effective_surface* acquisition_facts::surface(std::string_view id) const noexcept {
    const auto at = surfaces_.find(id);
    return at == surfaces_.end() ? nullptr : &at->second.row;
}

void acquisition_facts::add_surface(const effective_surface& value, bool borrowed_tags) {
    const auto id = text(value.ground.id);
    const auto [at, added] = surfaces_.try_emplace(id);
    if (!added)
        return;
    auto& [owned, tags] = at->second;
    owned = value;
    owned.ground.id = id;
    owned.semantic_digest = text(value.semantic_digest);
    if (value.paint_target)
        owned.paint_target = text(*value.paint_target);
    if (owned.indoor) {
        auto& span = *owned.indoor;
        span.id = text(span.id);
        span.parent_space = reference(span.parent_space);
        if (!borrowed_tags) {
            tags.reserve(span.domain_tags.size());
            for (auto tag : span.domain_tags)
                tags.push_back(text(tag));
            span.domain_tags = tags;
        }
    }
}

void acquisition_facts::read(patch_answer answer, bool digest_vouched) {
    const auto anchor = key(answer.key.view());
    if (reads_.contains(anchor))
        reject(refusal(reason::identity_duplicate)
                   .patch(anchor)
                   .field_path("Key")
                   .patch_status(static_cast<std::uint8_t>(answer.status)));
    validate_read(answer, digest_vouched);
    if (answer.patch) {
        for (const auto& record : answer.patch->data().records) {
            if (!record_ids_.try_emplace(record.id, record_row{anchor, &record, false}).second)
                reject(refusal(reason::identity_duplicate).patch(anchor).record_id(record.id).field_path("Id"));
        }
    }
    if (answer.status == surface_patch_status::known_empty) {
        surface_slot_rect rect{};
        require(slot_range(anchor, rect));
        empty(anchor.surface_id, rect);
    } else if (answer.status != surface_patch_status::present) {
        unavailable("patch", anchor, answer.status);
    }
    reads_.emplace(anchor, acquired_patch{std::move(answer)});
}

bool acquisition_facts::give(record_ref value) {
    const auto at = record_ids_.find(value.id);
    if (at == record_ids_.end() || at->second.anchor != value.anchor || at->second.held)
        return false;
    at->second.held = true;
    if (const auto* footprint = std::get_if<space_footprint>(&at->second.record->value))
        footprints_.emplace(at->first, footprint);
    return true;
}

void acquisition_facts::give_all(patch_key_view anchor) {
    if (const auto* read = read_at(anchor); read && read->patch)
        for (const auto& record : read->patch->data().records)
            give({record.id, anchor});
}

void acquisition_facts::set_aside(patch_key_view anchor, bool aside) {
    if (const auto at = reads_.find(anchor); at != reads_.end())
        at->second.aside = aside;
}

void acquisition_facts::empty(std::string_view id, surface_slot_rect slots) {
    if (!slots.valid())
        reject(refusal(reason::bounds_invalid).field_path("$.covers"));
    empty_.insert({text(id), slots});
}

void acquisition_facts::unavailable(std::string_view what, patch_key_view anchor, surface_patch_status status) {
    unavailable_.insert({text(what), key(anchor), status});
}

const acquired_patch* acquisition_facts::read_at(patch_key_view anchor) const noexcept {
    const auto at = reads_.find(anchor);
    return at == reads_.end() ? nullptr : &at->second;
}

const acquisition_facts::record_row* acquisition_facts::row_of(record_ref value) const noexcept {
    const auto at = record_ids_.find(value.id);
    return at != record_ids_.end() && at->second.anchor == value.anchor ? &at->second : nullptr;
}

bool acquisition_facts::has_record(record_ref value) const noexcept {
    const auto* row = row_of(value);
    return row && row->held;
}

const topology_record* acquisition_facts::stored(record_ref value) const noexcept {
    const auto* row = row_of(value);
    return row ? row->record : nullptr;
}

bool acquisition_facts::empty_order::operator()(const space_empty_range& a, const space_empty_range& b) const noexcept {
    const auto order = ordinal_compare(a.surface_id, b.surface_id);
    return order != 0 ? order < 0
                      : std::tie(a.slots.min_z, a.slots.min_x, a.slots.max_z, a.slots.max_x) <
                            std::tie(b.slots.min_z, b.slots.min_x, b.slots.max_z, b.slots.max_x);
}

bool acquisition_facts::unavailable_order::operator()(const space_unavailable& a,
                                                      const space_unavailable& b) const noexcept {
    const auto order = key_compare(a.key, b.key);
    if (order != 0)
        return order < 0;
    const auto what = ordinal_compare(a.what, b.what);
    return what != 0 ? what < 0 : a.status < b.status;
}

acquisition_keys acquisition_facts::empty_reservations(const acquisition_keys& reservations) const {
    std::map<std::string_view, std::vector<patch_key_view>, ordinal_less> queries;
    for (const auto anchor : reservations)
        if (!read_at(anchor))
            queries[anchor.surface_id].push_back(anchor);
    acquisition_keys result;
    constexpr auto low = std::numeric_limits<std::int64_t>::min();
    for (const auto& [id, keys] : queries) {
        std::vector<empty_event> events;
        for (auto range = empty_.lower_bound({id, {low, low, low, low}});
             range != empty_.end() && range->surface_id == id; ++range) {
            const auto rect = range->slots;
            events.push_back({rect.min_z, rect.min_x, rect.max_x, true});
            events.push_back({rect.max_z, rect.min_x, rect.max_x, false});
        }
        if (!events.empty())
            cover_keys(keys, events, result);
    }
    return result;
}

void acquisition_facts::publish(map_effective_view& view, const acquisition_window& window) {
    std::size_t tags = 0;
    for (const auto& [id, surface] : surfaces_)
        tags += surface.tags.size();
    tag_rows_.reserve(tags);
    surface_rows_.reserve(surfaces_.size());
    for (const auto& [id, surface] : surfaces_) {
        auto& row = surface_rows_.emplace_back(surface.row);
        if (row.indoor && !surface.tags.empty()) {
            const auto first = tag_rows_.size();
            tag_rows_.insert(tag_rows_.end(), surface.tags.begin(), surface.tags.end());
            row.indoor->domain_tags = std::span(tag_rows_).subspan(first, surface.tags.size());
        }
    }
    read_rows_.reserve(reads_.size());
    patch_owners_.reserve(reads_.size());
    for (auto& [anchor, answer] : reads_) {
        read_rows_.push_back({anchor, answer.status, answer.patch.get(), text(answer.semantic_sha256), answer.aside});
        patch_owners_.push_back(std::move(answer.patch));
    }
    empty_rows_.assign(empty_.begin(), empty_.end());
    unavailable_rows_.assign(unavailable_.begin(), unavailable_.end());
    record_rows_.reserve(static_cast<std::size_t>(
        std::ranges::count_if(record_ids_, [](const auto& entry) { return entry.second.held; })));
    for (const auto& [id, row] : record_ids_)
        if (row.held)
            record_rows_.push_back({{id, row.anchor}, window.record_pose(id)});
    std::ranges::sort(record_rows_, acquisition_record_order{}, &space_record_read::reference);
    surfaces_.clear();
    reads_.clear();
    record_ids_.clear();
    footprints_.clear();
    empty_.clear();
    unavailable_.clear();
    view.surfaces = surface_rows_;
    view.reads = read_rows_;
    view.known_empty = empty_rows_;
    view.unavailable = unavailable_rows_;
    view.records = record_rows_;
}

} // namespace khaoz::worlddata::map
