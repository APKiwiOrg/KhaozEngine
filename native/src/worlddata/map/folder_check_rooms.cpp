#include "folder_check_rooms.hpp"

#include "effective_record_index.hpp"
#include "effective_source_geometry.hpp"
#include "effective_source_input.hpp"
#include "filled.hpp"
#include "folder_budget.hpp"
#include "membership_prepared_view.hpp"
#include "prism_coverage.hpp"
#include "stored_records.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <functional>
#include <limits>
#include <map>
#include <memory>
#include <new>
#include <numeric>
#include <optional>
#include <set>
#include <span>
#include <string_view>
#include <utility>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map::check {
namespace {

constexpr std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};

space_query_limits without_limits() {
    constexpr auto many = std::numeric_limits<std::int32_t>::max();
    return {many, many, many, many, many, many, space_refinement_limits{many, many, many, many, many, many}};
}

void cover(membership_rect& all, const membership_rect& box) {
    all.minimum = {std::min(all.minimum.x, box.minimum.x), std::min(all.minimum.z, box.minimum.z)};
    all.maximum = {std::max(all.maximum.x, box.maximum.x), std::max(all.maximum.z, box.maximum.z)};
}

/// Boxes that are found by their place. The index keeps the rank of a box where a record has the slot of its patch.
class ranked_boxes {
  public:
    explicit ranked_boxes(std::span<const membership_rect> boxes) : index_(rows_of(boxes)) {}

    [[nodiscard]] std::vector<std::size_t> touching(const membership_rect& box) const {
        std::vector<std::size_t> ranks;
        for (const auto& row : index_.over(box))
            ranks.push_back(static_cast<std::size_t>(row.anchor.slot_x));
        return ranks;
    }

  private:
    static std::vector<effective_record_extent> rows_of(std::span<const membership_rect> boxes) {
        std::vector<effective_record_extent> rows;
        rows.reserve(boxes.size());
        for (const auto& box : boxes)
            rows.push_back({{{}, {{}, static_cast<std::int64_t>(rows.size()), 0}}, box});
        return rows;
    }

    effective_record_index index_;
};

struct placed_record {
    record_ref reference;
    const topology_record* record;
};

struct placed_records {
    std::vector<placed_record> rows;
    std::vector<membership_rect> boxes;
};

/// The rooms, the outlines on ground and the patches of a whole map, by their places.
class room_map {
  public:
    room_map(const fp::FpScope& scope, const effective_source_input& map)
        : map_(map), records_([this](patch_key_view key) {
              const auto at = rank_of(key);
              return at ? &map_.patches[*at].patch->data() : nullptr;
          }) {
        for (const auto& surface : map.surfaces)
            surfaces_.emplace(surface.ground.id, &surface);
        for (const auto& storey : map.storeys)
            storeys_[storey.id].push_back(&storey);
        const effective_source_geometry::surface_lookup floors = [this](std::string_view id) -> const auto& {
            return *surfaces_.at(id);
        };
        const effective_source_geometry::record_lookup stored = [this](const record_ref& row) {
            return records_.find(row);
        };
        const effective_source_geometry geometry(scope, floors, stored, map.record_poses);
        std::vector<membership_rect> patches;
        patches.reserve(map.patches.size());
        for (const auto& row : map.patches) {
            const auto& patch = row.patch->data();
            patches.push_back(geometry.patch(patch));
            for (const auto& record : patch.records) {
                const bool is_room = std::holds_alternative<prism_domain>(record.value);
                if (!is_room && !std::holds_alternative<space_footprint>(record.value))
                    continue;
                auto& list = is_room ? rooms_ : footprints_;
                if (const auto* footprint = std::get_if<space_footprint>(&record.value))
                    outlines_[footprint->space.id].push_back(list.rows.size());
                list.rows.push_back({{record.id, patch.key}, &record});
                // A room without an outline has no place, and the check refuses it wherever it stands.
                list.boxes.push_back(geometry.record(record).value_or(membership_rect{}));
            }
        }
        patch_index_.emplace(patches);
        footprint_index_.emplace(footprints_.boxes);
    }
    room_map(const room_map&) = delete;
    room_map& operator=(const room_map&) = delete;
    ~room_map() = default;

    [[nodiscard]] const effective_source_input& map() const noexcept { return map_; }
    [[nodiscard]] const placed_records& rooms() const noexcept { return rooms_; }
    [[nodiscard]] const placed_records& footprints() const noexcept { return footprints_; }
    [[nodiscard]] const ranked_boxes& footprint_index() const noexcept { return filled(footprint_index_); }
    [[nodiscard]] const ranked_boxes& patch_index() const noexcept { return filled(patch_index_); }
    [[nodiscard]] const topology_record* find(const record_ref& row) const { return records_.find(row); }
    [[nodiscard]] const effective_surface* surface(std::string_view id) const {
        const auto at = surfaces_.find(id);
        return at != surfaces_.end() ? at->second : nullptr;
    }
    [[nodiscard]] std::span<const space_storey* const> storeys(std::string_view id) const {
        const auto at = storeys_.find(id);
        return at != storeys_.end() ? std::span<const space_storey* const>(at->second)
                                    : std::span<const space_storey* const>();
    }
    /// The outlines on ground that a room has.
    [[nodiscard]] std::span<const std::size_t> outlines(std::string_view room) const {
        const auto at = outlines_.find(room);
        return at != outlines_.end() ? std::span<const std::size_t>(at->second) : std::span<const std::size_t>();
    }
    /// The patches stand in the order of their keys.
    [[nodiscard]] std::optional<std::size_t> rank_of(patch_key_view key) const {
        const auto before = [](patch_key_view a, patch_key_view b) { return key_compare(a, b) < 0; };
        const auto key_of = [](const effective_patch_input& row) { return row.patch->data().key; };
        const auto at = std::ranges::lower_bound(map_.patches, key, before, key_of);
        if (at == map_.patches.end() || key_of(*at) != key)
            return std::nullopt;
        return static_cast<std::size_t>(at - map_.patches.begin());
    }

  private:
    const effective_source_input& map_;
    std::map<std::string_view, const effective_surface*, ordinal_less> surfaces_;
    std::map<std::string_view, std::vector<const space_storey*>, ordinal_less> storeys_;
    std::map<std::string_view, std::vector<std::size_t>, ordinal_less> outlines_;
    mutable stored_records records_;
    placed_records rooms_;
    placed_records footprints_;
    std::optional<ranked_boxes> patch_index_;
    std::optional<ranked_boxes> footprint_index_;
};

/// Puts rooms together that touch or that are outlines of one room, and gives the groups in the order of their first
/// room.
std::vector<std::vector<std::size_t>> groups_of(const placed_records& rooms, std::uint64_t& steps) {
    std::vector<std::size_t> first(rooms.rows.size());
    std::iota(first.begin(), first.end(), std::size_t{0});
    const auto group_of = [&](std::size_t room) {
        while (first[room] != room)
            room = first[room] = first[first[room]];
        return room;
    };
    const auto join = [&](std::size_t a, std::size_t b) {
        const auto low = group_of(a), high = group_of(b);
        first[std::max(low, high)] = std::min(low, high);
    };
    const ranked_boxes index(rooms.boxes);
    std::map<std::string_view, std::size_t, ordinal_less> outlines;
    for (std::size_t room = 0; room < rooms.rows.size(); ++room) {
        join(room,
             outlines.try_emplace(std::get<prism_domain>(rooms.rows[room].record->value).space.id, room).first->second);
        for (const auto other : index.touching(rooms.boxes[room])) {
            join(room, other);
            ++steps;
        }
    }
    std::vector<std::vector<std::size_t>> groups;
    std::vector<std::size_t> place(rooms.rows.size());
    for (std::size_t room = 0; room < rooms.rows.size(); ++room) {
        const auto group = group_of(room);
        if (group == room) {
            place[room] = groups.size();
            groups.emplace_back();
        }
        groups[place[group]].push_back(room);
    }
    return groups;
}

struct reference_less {
    bool operator()(const record_ref& a, const record_ref& b) const noexcept { return compare_record_ref(a, b) < 0; }
};

/// All that the check has to know about one group: its rooms, every room around them, the outlines on ground under
/// them, and the ground that bounds those.
class group_view {
  public:
    group_view(const room_map& map, std::span<const std::size_t> group) : map_(map) {
        const auto& rooms = map.rooms();
        auto box = rooms.boxes[group.front()];
        std::set<std::size_t> outlines;
        for (const auto room : group) {
            cover(box, rooms.boxes[room]);
            const auto& prism = std::get<prism_domain>(rooms.rows[room].record->value);
            take(rooms.rows[room].reference);
            take_room(prism.space);
            take_room(prism.parent);
            if (prism.storey_id)
                storey_names_.insert(*prism.storey_id);
            const auto own = map.outlines(prism.space.id);
            outlines.insert(own.begin(), own.end());
        }
        const auto under = map.footprint_index().touching(box);
        outlines.insert(under.begin(), under.end());
        // The cells of an outline can reach beyond the rooms, and the ground that bounds them comes along.
        auto ground = box;
        for (const auto at : outlines) {
            const auto& footprint = std::get<space_footprint>(map.footprints().rows[at].record->value);
            cells_ += footprint.slot_cells.size();
            take(map.footprints().rows[at].reference);
            take_room(footprint.space);
            floors_.insert(footprint.lattice.surface_id);
            for (const auto* bound : {&footprint.lower, &footprint.upper}) {
                if (bound->surface_id)
                    bounds_.insert(*bound->surface_id);
                if (bound->opening)
                    if (const auto* opening = take(*bound->opening))
                        if (const auto* hole = std::get_if<horizontal_opening>(&opening->value))
                            take_patch(hole->patch);
            }
            cover(ground, map.footprints().boxes[at]);
        }
        for (const auto at : map.patch_index().touching(ground))
            if (bounds_.contains(map.map().patches[at].patch->data().key.surface_id))
                patches_.insert(at);
        publish();
    }
    group_view(const group_view&) = delete;
    group_view& operator=(const group_view&) = delete;
    ~group_view() = default;

    [[nodiscard]] const map_effective_view& view() const noexcept { return view_; }
    [[nodiscard]] std::uint64_t size() const noexcept {
        return cells_ + surfaces_.size() + reads_.size() + records_.size() + storeys_.size();
    }

  private:
    void take_patch(patch_key_view key) {
        if (const auto at = map_.rank_of(key))
            patches_.insert(*at);
    }
    const topology_record* take(const record_ref& row) {
        const auto* record = map_.find(row);
        if (record != nullptr && names_.insert(row).second)
            take_patch(row.anchor);
        return record;
    }
    /// A room with every one around it, and with the one whose other name it is.
    void take_room(const record_ref& room) {
        std::vector<record_ref> open{room};
        while (!open.empty()) {
            const auto next = open.back();
            open.pop_back();
            if (names_.contains(next))
                continue;
            const auto* record = take(next);
            const auto* space = record != nullptr ? std::get_if<space_record>(&record->value) : nullptr;
            if (space == nullptr)
                continue;
            for (const auto& more : {space->parent, space->alias_of})
                if (more)
                    open.push_back(*more);
        }
    }
    void publish() {
        floors_.insert(bounds_.begin(), bounds_.end());
        for (const auto at : patches_) {
            const auto& row = map_.map().patches[at];
            const auto key = row.patch->data().key;
            floors_.insert(key.surface_id);
            // Only the records that the view lists count.
            reads_.push_back({key, surface_patch_status::present, row.patch, row.digest, true});
        }
        for (const auto id : floors_)
            if (const auto* surface = map_.surface(id))
                surfaces_.push_back(*surface);
        for (const auto& name : names_)
            records_.push_back({name, effective_record_transform(map_.map().record_poses, name.id)});
        for (const auto id : storey_names_)
            for (const auto* storey : map_.storeys(id))
                storeys_.push_back(*storey);
        view_.scope.roles = roles;
        view_.scope.limits = without_limits();
        view_.surfaces = surfaces_;
        view_.reads = reads_;
        view_.records = records_;
        view_.building.storeys = storeys_;
        view_.witness.complete = true;
        view_.has_effective_context = true;
        view_.lists_every_surface = true;
    }

    const room_map& map_;
    std::set<record_ref, reference_less> names_;
    std::set<std::size_t> patches_;
    std::set<std::string_view, ordinal_less> floors_;
    std::set<std::string_view, ordinal_less> bounds_;
    std::set<std::string_view, ordinal_less> storey_names_;
    std::uint64_t cells_ = 0;
    std::vector<effective_surface> surfaces_;
    std::vector<space_patch_read> reads_;
    std::vector<space_record_read> records_;
    std::vector<space_storey> storeys_;
    map_effective_view view_{};
};

struct right_rooms {};
struct unchecked_rooms {};
/// The check had too few bytes, and with more of them it could give another answer.
struct too_few_bytes {};
using group_answer = std::variant<right_rooms, unchecked_rooms, too_few_bytes, refusal>;

group_answer answer_of(const membership_prepare_failure& failure, std::string_view room) {
    if (failure.out_of_memory())
        throw std::bad_alloc{};
    if (failure.status() != membership_prepare_status::invalid)
        return unchecked_rooms{};
    if (const auto& reason = failure.reason())
        return reason->detail;
    return refusal(refusal_reason::space_room_occupancy_invalid).record_id(room);
}

group_answer answer_of(const space_refusal& finding) {
    if (finding.detail.reason == refusal_reason::out_of_memory)
        throw std::bad_alloc{};
    const auto unknown = finding.detail.reason == refusal_reason::work_capacity_exceeded ||
                         finding.detail.reason == refusal_reason::geometry_not_representable;
    if (unknown)
        return unchecked_rooms{};
    auto detail = finding.detail;
    // Two rooms in one place are named by the rooms alone.
    if (detail.record_id().view().empty() && finding.space_id)
        detail.record_id(*finding.space_id);
    return detail;
}

struct check_room {
    const fp::FpScope& scope;
    std::size_t bytes;
    std::string_view first_room;
    std::uint64_t& steps;
};

group_answer check_group(const map_effective_view& view, const check_room& work) {
    membership_byte_refusal refused;
    auto measured = membership_preparation::measure(view, {0, work.bytes, &refused}, true,
                                                    membership_preparation::measurement::scene_header);
    if (const auto* failure = std::get_if<membership_prepare_failure>(&measured))
        return refused ? group_answer(too_few_bytes{}) : answer_of(*failure, work.first_room);
    const auto& preparation = std::get<membership_preparation>(measured);
    if (preparation.inventory().query_refusal)
        return unchecked_rooms{};
    const auto left = work.bytes - preparation.storage_bytes();
    if (const auto failure = preparation.preflight_geometry(work.scope, {0, left, &refused}))
        return refused ? group_answer(too_few_bytes{}) : answer_of(*failure, work.first_room);
    roof_preparation_counts counts{};
    counts.header.records = view.records.size();
    membership_face_allowance faces(std::numeric_limits<std::uint64_t>::max());
    try {
        const auto finding = validate_prism_coverage(work.scope, preparation, counts, left, refused, faces);
        work.steps += counts.validation_raw_pieces + counts.validation_fragment_steps;
        if (refused)
            return too_few_bytes{};
        return finding ? answer_of(*finding) : group_answer(right_rooms{});
    } catch (const prism_compilation_error& error) {
        return answer_of(error.detail, work.first_room);
    }
}

} // namespace

room_findings check_rooms(const effective_source_input& map, folder_budget& budget, std::size_t most_bytes) {
    room_findings found;
    const fp::FpScope scope;
    std::uint64_t things = map.surfaces.size() + map.patches.size() + map.storeys.size();
    for (const auto& row : map.patches)
        things += row.patch->data().records.size();
    constexpr std::uint64_t thing_bytes = 512;
    const budget_room lists(budget, thing_bytes * things);
    const room_map rooms(scope, map);
    for (const auto& group : groups_of(rooms.rooms(), found.steps)) {
        const group_view one(rooms, group);
        found.steps += one.size();
        const budget_room room(budget, thing_bytes * one.size());
        const auto bytes = static_cast<std::size_t>(std::min<std::uint64_t>(budget.left(), most_bytes));
        auto answer =
            check_group(one.view(), {scope, bytes, rooms.rooms().rows[group.front()].reference.id, found.steps});
        if (auto* wrong = std::get_if<refusal>(&answer)) {
            found.wrong = std::make_shared<const refusal>(std::move(*wrong));
            return found;
        }
        if (std::holds_alternative<too_few_bytes>(answer) && bytes < most_bytes)
            throw budget_exceeded{};
        (std::holds_alternative<right_rooms>(answer) ? found.right : found.not_checked) += group.size();
    }
    return found;
}

} // namespace khaoz::worlddata::map::check
