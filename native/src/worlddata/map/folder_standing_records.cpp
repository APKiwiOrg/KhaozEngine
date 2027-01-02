#include "folder_standing_records.hpp"

#include "canonical_text.hpp"
#include "effective_bound_slots.hpp"
#include "effective_source_geometry.hpp"
#include "membership_prism.hpp"
#include "refusal_error.hpp"
#include "room_outline.hpp"
#include "stored_records.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <functional>
#include <span>
#include <string>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

std::optional<space_pose> pose_in(const standalone_transform* row) {
    if (row == nullptr)
        return std::nullopt;
    const auto& pose = row->pose;
    return space_pose{pose.x, pose.y, pose.z, pose.yaw_radians, pose.scale};
}

/// The cells that a room or an opening covers, with the slot that they lie in.
struct covered_cells {
    patch_key_view lattice;
    std::span<const std::int32_t> cells;
};

std::optional<covered_cells> cells_of(const topology_record& record) noexcept {
    if (const auto* footprint = std::get_if<space_footprint>(&record.value))
        return covered_cells{footprint->lattice, footprint->slot_cells};
    if (const auto* opening = std::get_if<horizontal_opening>(&record.value))
        return covered_cells{opening->patch, opening->slot_cells};
    return std::nullopt;
}

/// Whether a record gives another one its place: a line does that for a wall, and everything but stairs for stairs. So
/// no damaged map leads back to a record.
bool carries(const topology_record& carrier, const topology_record& record) noexcept {
    return std::holds_alternative<wall_strip>(record.value) ? std::holds_alternative<boundary_chain>(carrier.value)
                                                            : !std::holds_alternative<vertical_link>(carrier.value);
}

} // namespace

/// Finds the place of records whose names all lead to something that is loaded.
class folder_standing_records::places {
  public:
    places(folder_scene_rows& rows, growing_room& room)
        : rows_(rows), room_(room), stored_([this](patch_key_view key) { return loaded(key); },
                                            [this](std::uint64_t bytes) { room_.charge(bytes); }),
          find_{[this](std::string_view id) -> const effective_surface& { return floor(id); },
                [this](const record_ref& reference) { return stored_.find(reference); },
                [this](std::string_view) { return pose_; }, [](patch_key_view) { return true; }} {}
    places(const places&) = delete;
    places& operator=(const places&) = delete;
    ~places() = default;

    /// Adds what has to be read before the place of a record is known.
    void wait_for(const topology_record& record, not_loaded& missing) {
        visit_shape_floors(record, [&](std::string_view id) {
            if (id == known_floor_)
                return;
            if (const auto answer = rows_.surface(id); const auto* more = std::get_if<not_loaded>(&answer))
                add(*more, missing);
            else
                known_floor_ = id;
        });
        visit_carriers(record, [&](const record_ref& reference) {
            if (const auto answer = rows_.patch(reference.anchor); const auto* more = std::get_if<not_loaded>(&answer))
                add(*more, missing);
            else if (const auto* carrier = stored_.find(reference); carrier != nullptr && carries(*carrier, record))
                wait_for(*carrier, missing);
        });
    }

    [[nodiscard]] std::optional<membership_rect> box(const fp::FpScope& scope, const standing_record& row) {
        std::optional<membership_rect> all;
        const auto add = [&](const membership_rect& part) {
            if (!all)
                all = part;
            all->minimum = {std::min(all->minimum.x, part.minimum.x), std::min(all->minimum.z, part.minimum.z)};
            all->maximum = {std::max(all->maximum.x, part.maximum.x), std::max(all->maximum.z, part.maximum.z)};
            return false;
        };
        if (const auto covered = cells_of(*row.record); covered && !floor(covered->lattice.surface_id).pose) {
            if (!covered->cells.empty())
                add(extent(scope, {covered->lattice, corner_cells(covered->cells)}));
            return all;
        }
        pose_ = own_pose(row);
        static_cast<void>(record_lies_over(scope, *row.record, find_, add));
        return all;
    }

    /// Whether a record whose box touches the window touches it itself.
    [[nodiscard]] bool touches(const fp::FpScope& scope, const standing_record& row, const membership_rect& window) {
        if (const auto covered = cells_of(*row.record))
            return std::ranges::any_of(covered->cells, [&](const std::int32_t& cell) {
                return window.touches(extent(scope, {covered->lattice, {&cell, 1}}));
            });
        if (const auto* ring = std::get_if<prism_domain>(&row.record->value)) {
            room_.charge(256 * prism_vertex_count(ring->footprint));
            const auto pose = own_pose(row);
            const auto stands = pose ? std::optional(pose_of(*pose)) : std::nullopt;
            return outline_meets(scope, ring->footprint, stands ? &*stands : nullptr, window);
        }
        return !std::holds_alternative<vertical_link>(row.record->value) ||
               record_lies_over(scope, *row.record, find_, [&](const auto& part) { return window.touches(part); });
    }

  private:
    void add(const not_loaded& more, not_loaded& missing) {
        std::uint64_t bytes = 3 * sizeof(square_place) * more.places();
        for (const auto& name : more.names)
            bytes += 3 * sizeof(std::string) + name.size();
        room_.charge(bytes);
        for (const auto& name : more.names)
            if (std::ranges::find(missing.names, name) == missing.names.end())
                missing.names.push_back(name);
        missing.add({.squares = more.squares, .reach = more.reach});
    }

    [[nodiscard]] const surface_patch_view* loaded(patch_key_view key) {
        const auto answer = rows_.patch(key);
        const auto* found = std::get_if<const folder_patch*>(&answer);
        return found != nullptr && *found != nullptr ? &(*found)->patch.data() : nullptr;
    }

    [[nodiscard]] const effective_surface& floor(std::string_view id) {
        if (stands_ && stands_->ground.id == id)
            return *stands_;
        const auto answer = rows_.surface(id);
        const auto* found = std::get_if<const map_surface*>(&answer);
        if (found == nullptr || *found == nullptr)
            reject(refusal(refusal_reason::reference_missing).surface_id(id).field_path("Surface"));
        const auto pose = rows_.pose({"Surface", id});
        const auto* row = std::get_if<const standalone_transform*>(&pose);
        return stands_.emplace(effective_surface{(*found)->ground, {}, pose_in(row != nullptr ? *row : nullptr)});
    }

    /// Only a ring has a pose of its own.
    [[nodiscard]] std::optional<space_pose> own_pose(const standing_record& row) {
        if (!std::holds_alternative<prism_domain>(row.record->value))
            return std::nullopt;
        const auto* here = rows_.ground(row.holder->home);
        return pose_in(here != nullptr ? transform_in(*here, {"Record", row.record->id}) : nullptr);
    }

    [[nodiscard]] membership_rect extent(const fp::FpScope& scope, const covered_cells& covered) {
        const auto& under = floor(covered.lattice.surface_id);
        const auto pose = under.pose ? std::optional(pose_of(*under.pose)) : std::nullopt;
        return effective_cells_extent(scope, under.ground.frame, pose ? &*pose : nullptr, covered.lattice,
                                      covered.cells);
    }

    folder_scene_rows& rows_;
    growing_room& room_;
    stored_records stored_;
    std::optional<effective_surface> stands_;
    std::optional<space_pose> pose_;
    std::string_view known_floor_;
    record_places find_;
};

const folder_standing_records::known_box* folder_standing_records::known(const topology_record* record) const noexcept {
    const auto at = std::ranges::lower_bound(boxes_, record, std::less<>{}, &known_box::record);
    return at != boxes_.end() && at->record == record ? &*at : nullptr;
}

row_answer<std::vector<folder_standing_records::standing_record>> folder_standing_records::near(const scene_box& box,
                                                                                                growing_room& lists) {
    const auto under = rows_.present(squares_touched(box), patch_parts | square_part::reach);
    if (const auto* unread = std::get_if<not_loaded>(&under))
        return *unread;
    struct named_record {
        square_place owner;
        std::string id;
    };
    const auto place_less = [](square_place a, square_place b) { return place_order(a, b) < 0; };
    const auto before = [&](const named_record& a, const named_record& b) {
        const auto order = place_order(a.owner, b.owner);
        return order == 0 ? a.id < b.id : order < 0;
    };
    auto squares = std::get<std::vector<square_place>>(under);
    std::ranges::sort(squares, place_less);
    not_loaded missing;
    std::vector<named_record> named;
    for (const auto square : squares) {
        const auto rows = reading_.reaching(square);
        if (!reading_.reach_read(square)) {
            lists.charge(3 * sizeof(square_place));
            missing.reach.push_back(square);
            continue;
        }
        for (const auto& row : rows) {
            if (row.kind != thing_kind::record || row.patch || !reaches(row, box) ||
                std::ranges::binary_search(squares, row.owner, place_less))
                continue;
            lists.charge(3 * sizeof(named_record) + 3 * sizeof(square_place) + row.id.size());
            if (reading_.state(row.owner) == square_state::not_loaded)
                missing.squares.push_back(row.owner);
            else
                named.push_back({row.owner, canonical_decoded(row.id)});
        }
    }
    if (missing.any())
        return missing;
    std::ranges::sort(named, before);
    std::vector<standing_record> found;
    const auto add = [&](square_place square, const auto& counts) {
        const auto* here = rows_.ground(square);
        if (here == nullptr)
            return;
        for (const auto& patch : here->patches)
            for (const auto& record : patch->patch.data().records)
                if (!std::holds_alternative<space_record>(record.value) && counts(record)) {
                    lists.charge(3 * sizeof(standing_record));
                    found.push_back({&record, patch.get()});
                }
    };
    for (const auto square : squares)
        add(square, [](const topology_record&) { return true; });
    for (auto at = named.begin(); at != named.end();) {
        const auto owner = at->owner;
        const auto last = std::ranges::find_if(at, named.end(), [&](const auto& row) { return row.owner != owner; });
        add(owner, [&](const topology_record& record) {
            return std::any_of(at, last, [&](const named_record& row) { return row.id == record.id; });
        });
        at = last;
    }
    return found;
}

void folder_standing_records::add_boxes(const std::vector<standing_record>& records, places& stand) {
    const auto is_new = [&](const standing_record& row) { return known(row.record) == nullptr; };
    const auto many = static_cast<std::size_t>(std::ranges::count_if(records, is_new));
    if (many == 0)
        return;
    // Room for the rows and for the older half of the list while it grows.
    const auto bytes = 3 * many * sizeof(known_box);
    if (!budget_.charge(bytes))
        throw budget_exceeded{};
    charged_ += bytes;
    const fp::FpScope scope;
    std::vector<known_box> fresh;
    fresh.reserve(many);
    for (const auto& row : records)
        if (is_new(row))
            fresh.push_back({row.record, stand.box(scope, row)});
    boxes_.reserve(boxes_.size() + many);
    boxes_.insert(boxes_.end(), fresh.begin(), fresh.end());
    std::ranges::sort(boxes_, std::less<>{}, &known_box::record);
}

row_answer<std::vector<record_ref>> folder_standing_records::over(const membership_rect& window) {
    growing_room lists(budget_);
    scene_box box{};
    {
        const fp::FpScope scope;
        box = {window.minimum.x.to_double(scope), 0, window.minimum.z.to_double(scope),
               window.maximum.x.to_double(scope), 0, window.maximum.z.to_double(scope)};
    }
    const auto close = near(box, lists);
    if (const auto* unread = std::get_if<not_loaded>(&close))
        return *unread;
    const auto& records = std::get<std::vector<standing_record>>(close);
    places stand(rows_, lists);
    not_loaded missing;
    for (const auto& row : records)
        if (known(row.record) == nullptr)
            stand.wait_for(*row.record, missing);
    if (missing.any())
        return missing;
    add_boxes(records, stand);
    std::vector<record_ref> found;
    const fp::FpScope scope;
    for (const auto& row : records)
        if (const auto& around = known(row.record)->box;
            around && window.touches(*around) && stand.touches(scope, row, window)) {
            lists.charge(3 * sizeof(record_ref));
            found.push_back({row.record->id, row.holder->key()});
        }
    std::ranges::sort(found, [](const record_ref& a, const record_ref& b) { return compare_record_ref(a, b) < 0; });
    return found;
}

} // namespace khaoz::worlddata::map
