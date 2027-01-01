#include "folder_page_sources.hpp"

#include "folder_child_links.hpp"
#include "folder_homes.hpp"
#include "map_json.hpp"
#include "normal_form.hpp"
#include "prefab_set.hpp"
#include "refusal_error.hpp"
#include "resource_transforms.hpp"

#include "../json/json_reader.hpp"

#include <algorithm>
#include <limits>
#include <set>
#include <variant>

namespace khaoz::worlddata::map {
namespace {

/// A node of a map with its two names in the room of small texts.
constexpr std::uint64_t node_bytes = 256;

std::int32_t small_whole(std::string_view text) {
    const auto value = canonical_int64(text);
    if (!value || *value < 1 || *value > std::numeric_limits<std::int32_t>::max())
        throw json::read_error{};
    return static_cast<std::int32_t>(*value);
}

lattice_unit unit_of(std::string_view text) {
    const canonical_object unit(text);
    return {small_whole(unit.at("numerator")), small_whole(unit.at("denominator"))};
}

float binary32(const fp::FpScope& scope, std::string_view text) {
    float value = 0;
    if (json::parse_number(scope, text, value) != json::number_status::parsed)
        throw json::read_error{};
    return value;
}

/// The settings, after the charge for what the form of the rows keeps of them: their text and a list of layers.
const canonical_object& charged_settings(const map_pieces& pieces, folder_budget& budget) {
    if (!budget.charge(2 * pieces.settings.retained_bytes()))
        throw budget_exceeded{};
    return pieces.settings.members();
}

} // namespace

bool is_patch(std::string_view key, const patch_name& patch) {
    const canonical_object text(key);
    const auto slot = [&](std::string_view name) { return canonical_int64(canonical_inside(text.at(name))); };
    return slot("slotX") == patch.slot_x && slot("slotZ") == patch.slot_z &&
           canonical_decoded(text.at("surfaceId")) == patch.surface;
}

std::span<const prefab_attachment_transfer> attachments_of(const typed_rows<prefab_set_block>& attachments,
                                                           std::string_view object) {
    if (!attachments)
        return {};
    const std::span<const prefab_attachment_transfer> all(attachments->data().attachments);
    const auto own = std::ranges::equal_range(all, object, ordinal_less{}, &prefab_attachment_transfer::placement_id);
    return {own.begin(), own.end()};
}

square_rows rows_of(const square_pieces& square) {
    square_rows rows;
    for (std::size_t list = 0; list < rows.things.size(); ++list) {
        const auto from = square.of(static_cast<thing_list>(list));
        rows.things[list].assign(from.begin(), from.end());
    }
    if (square.ground)
        rows.patches = square.ground->patches;
    return rows;
}

std::uint64_t rows_room(const square_pieces& square) noexcept {
    // Beside the list a digest looks up transforms, supports and floors, and it holds the members of every patch.
    constexpr std::uint64_t row_bytes = 256, patch_bytes = 896;
    // One patch at a time is decoded, and its cells are written out again. A building can hold a patch too.
    std::size_t longest = 0;
    for (const auto rows : {square.patches(), square.of(thing_list::instance)})
        for (const auto row : rows)
            longest = std::max(longest, row.size());
    return row_bytes * ((square.things ? square.things->rows.size() : 0) + 1) + patch_bytes * square.patches().size() +
           3 * longest;
}

object_row::object_row(const fp::FpScope& scope, std::string_view row) {
    const canonical_object object(row);
    id = canonical_decoded(object.at("id"));
    value.id = id;
    value.kind = "";
    value.x = binary32(scope, object.at("x"));
    value.z = binary32(scope, object.at("z"));
    if (const auto y = object.find("y"))
        value.y = binary32(scope, *y);
    value.yaw = binary32(scope, object.at("yaw"));
    value.scale = binary32(scope, object.at("scale"));
    if (const auto model = object.find("assetId")) {
        asset = canonical_decoded(*model);
        value.asset_id = asset;
    }
}

page_sources::page_sources(const fp::FpScope& scope, const map_pieces& pieces, const name_table& names,
                           folder_buildings& buildings, folder_budget& budget, folder_reach_sources* reach)
    : budget_(budget), form_(charged_settings(pieces, budget)) {
    const reading from{scope, pieces, names, buildings, reach};
    for (const auto floor : pieces.settings.surfaces())
        read_floor(floor);
    keep(pieces.squares.size() * sizeof(std::vector<standing_parts>));
    buildings_.resize(pieces.squares.size());
    // A link can name a record of any square.
    for (const auto& square : pieces.squares)
        read_links(square);
    for (std::size_t at = 0; at < pieces.squares.size(); ++at) {
        const auto& square = pieces.squares[at];
        for (const auto floor : square.of(thing_list::surface))
            read_floor(floor);
        read_transforms(from, square);
        read_chains(square);
        read_buildings(from, at);
        read_objects(from, at);
    }
    // A chain can stand on a floor that nobody has asked for before.
    follow_chains(from);
    read_outside_floors(from);
    read_seats(from);
}

void page_sources::keep(std::uint64_t bytes) {
    if (!budget_.charge(bytes))
        throw budget_exceeded{};
}

void page_sources::read_floor(std::string_view floor) {
    const canonical_object row(floor);
    const canonical_object frame(row.at("frame"));
    if (const auto target = row.find("paintTargetSurfaceId");
        row.find("role") == R"("PaintOverride")" && target && *target != "null") {
        keep(node_bytes + row.at("id").size() + target->size());
        paint_targets_.emplace(canonical_decoded(row.at("id")), canonical_decoded(*target));
    }
    keep(node_bytes + row.at("id").size());
    frames_.emplace(canonical_decoded(row.at("id")),
                    lattice_frame{unit_of(frame.at("cellUnitMetres")), unit_of(frame.at("heightUnitMetres")),
                                  frame.at("rowDirection") == R"("NegativeZ")" ? row_direction::negative_z
                                                                               : row_direction::positive_z});
}

void page_sources::read_transforms(const reading& from, const square_pieces& square) {
    const typed_rows<resource_transforms_block> typed(form_, square, thing_list::transform, budget_);
    if (!typed)
        return;
    const auto rows = square.of(thing_list::transform);
    for (std::size_t at = 0; at < rows.size(); ++at) {
        const auto& row = typed->rows()[at];
        const canonical_object text(rows[at]);
        // A transform whose owner has no row of its own rests, also when a building or a model brings that name.
        const auto* home = from.names.own_row(kind_of_child(row.kind), text.at("ownerId"));
        if (home == nullptr || home->entry.square != square.place)
            continue;
        keep(node_bytes + row.owner_id.size());
        poses_.emplace(std::pair(std::string(row.kind), std::string(row.owner_id)), row.pose);
        if (text.at("kind") == R"("Surface")")
            moved_floors_.emplace(text.at("ownerId"), text.at("transform"));
        else if (text.at("kind") == R"("Record")")
            moved_records_.emplace(text.at("ownerId"), rows[at]);
    }
}

void page_sources::read_buildings(const reading& from, std::size_t at) {
    const auto& square = from.pieces.squares[at];
    const typed_rows<prefab_set_block> rows(form_, square, thing_list::instance, budget_);
    if (!rows)
        return;
    const auto& instances = rows->data().instances;
    keep(instances.size() * sizeof(standing_parts));
    buildings_[at].reserve(instances.size());
    for (std::size_t row = 0; row < instances.size(); ++row) {
        auto& parts = buildings_[at].emplace_back();
        if (!instances[row].removed)
            parts = with_models(square.row_of(thing_list::instance, row), "instance",
                                square.of(thing_list::instance)[row], [&] {
                                    return from.buildings.building(instances[row], budget_,
                                                                   {from.reach, square.place, instances[row].id});
                                });
    }
}

template <typename Work>
void page_sources::with_object(const reading& from, const square_pieces& square, std::size_t row,
                               const typed_rows<prefab_set_block>& attachments, const Work& work) const {
    const object_row object(from.scope, square.of(thing_list::placement)[row]);
    const auto stands = pose("Placement", object.id).value_or(object.seat());
    work(folder_buildings::standing_object{object.value, stands, attachments_of(attachments, object.id)});
}

void page_sources::read_objects(const reading& from, std::size_t at) {
    const auto& square = from.pieces.squares[at];
    const auto rows =
        from.buildings.any_model_needs_parts() ? square.of(thing_list::placement) : std::span<const std::string_view>();
    std::optional<typed_rows<prefab_set_block>> attachments;
    for (std::size_t row = 0; row < rows.size(); ++row)
        at_row(square.row_of(thing_list::placement, row), [&] {
            const auto model = canonical_object(rows[row]).find("assetId");
            if (!model || !from.buildings.model_needs_parts(canonical_decoded(*model)))
                return;
            if (!attachments)
                attachments.emplace(form_, square, thing_list::attachment, budget_);
            keep(node_bytes + sizeof(standing_parts));
            with_object(from, square, row, *attachments, [&](const folder_buildings::standing_object& object) {
                objects_.emplace(std::pair(at, row),
                                 from.buildings.object_parts(object, budget_, {from.reach, square.place, {}}));
            });
        });
}

void page_sources::read_links(const square_pieces& square) {
    for (const auto patch : square.patches()) {
        // Few patches have one, and the others need not be taken apart for it.
        if (patch.find(R"({"type":"link",)") == std::string_view::npos)
            continue;
        for (const auto record : canonical_elements(canonical_object(patch).at("records"))) {
            const canonical_object link(record);
            if (link.at("type") != R"("link")")
                continue;
            for (const auto member : link_members)
                for (const auto reference : canonical_elements(link.at(member))) {
                    const canonical_object name(reference);
                    keep(node_bytes);
                    linked_.try_emplace(anchored_name{name.at("anchor"), name.at("id")});
                }
        }
    }
}

void page_sources::read_chains(const square_pieces& square) {
    const auto patches = square.patches();
    for (const auto patch : patches) {
        const canonical_object text(patch);
        const canonical_elements records(text.at("records"));
        const auto is_chain = [](const canonical_object& record) { return record.at("type") == R"("chain")"; };
        const auto name_of = [&](const canonical_object& record) {
            return anchored_name{text.at("key"), record.at("id")};
        };
        const auto is_asked = [&](std::string_view record) {
            const canonical_object row(record);
            return is_chain(row) || (!linked_.empty() && linked_.contains(name_of(row)));
        };
        bool any = false;
        for (const auto record : records)
            any = any || is_asked(record);
        if (!any)
            continue;
        const budget_room room(budget_, row_form::typed_bytes(patch.size()));
        const auto typed = row_form::read_patch(patch);
        auto value = typed.data().records.begin();
        for (const auto record : records) {
            const auto& points = *value++;
            if (!is_asked(record))
                continue;
            // A point takes less room than the text that names its floor and its place.
            keep(node_bytes + 2 * record.size());
            chain_row row{record, {}};
            add_points(row.points, points);
            const canonical_object object(record);
            (is_chain(object) ? chains_ : linked_).insert_or_assign(name_of(object), std::move(row));
        }
    }
}

template <typename Work> void page_sources::each_standing(const Work& work) {
    for (auto& square : buildings_)
        for (auto& building : square)
            work(building);
    for (auto& [place, object] : objects_)
        work(object);
}

std::optional<page_sources::bringer> page_sources::bringer_of(const reading& from, const home_row& home) {
    if (!home.bringer)
        return std::nullopt;
    const auto& squares = from.pieces.squares;
    const auto square = std::ranges::lower_bound(
        squares, home.entry.square, [](square_place a, square_place b) { return place_order(a, b) < 0; },
        &square_pieces::place);
    if (square == squares.end() || home.row >= square->of(*home.bringer).size())
        reject(refusal(refusal_reason::prefab_state_unreadable));
    return bringer{static_cast<std::size_t>(square - squares.begin()), *home.bringer, home.row};
}

bool page_sources::ask(const reading& from, asked_names& asked, const home_row& home, std::string_view name) {
    const auto who = bringer_of(from, home);
    if (!who)
        return false;
    auto& names = asked.by_bringer[*who];
    if (!names.contains(name)) {
        asked.room.charge(2 * node_bytes + name.size());
        names.emplace(name, &home);
    }
    return true;
}

template <typename Work>
void page_sources::look_inside(const reading& from, const asked_names& asked, const Work& work) {
    const auto& all = asked.by_bringer;
    for (auto at = all.begin(); at != all.end();) {
        const auto [square_index, list, first] = at->first;
        const auto& square = from.pieces.squares[square_index];
        const typed_rows<prefab_set_block> rows(form_, square,
                                                list == thing_list::instance ? list : thing_list::attachment, budget_);
        for (; at != all.end() && at->first.square == square_index && at->first.list == list; ++at) {
            const auto& [who, names] = *at;
            const inner_work look = [&](const inner_parts& inner) {
                for (const auto& [name, home] : names)
                    work(name, *home, inner);
            };
            at_row(square.row_of(list, who.row), [&] {
                if (list == thing_list::instance)
                    from.buildings.look_inside(rows->data().instances[who.row], budget_, look);
                else
                    with_object(from, square, who.row, rows, [&](const folder_buildings::standing_object& object) {
                        from.buildings.look_inside(object, budget_, look);
                    });
            });
        }
    }
}

void page_sources::follow_chains(const reading& from) {
    asked_names asked{.room = growing_room(budget_)};
    each_standing([&](const standing_parts& parts) {
        for (const auto& name : parts.names) {
            const auto& patch = name.patch;
            if (!name.chain || !patch)
                continue;
            const auto* home = from.names.living(thing_kind::record, name.id);
            if (home == nullptr || ask(from, asked, *home, name.id) || !is_patch(home->anchor, *patch))
                continue;
            // A room with this name is no chain.
            if (const auto found = chains_.find({home->anchor, home->entry.id}); found != chains_.end()) {
                std::pair followed(name.id, *patch);
                if (followed_.contains(followed))
                    continue;
                keep(node_bytes + name.id.size() + patch->surface.size());
                followed_.emplace(std::move(followed), &found->second);
            }
        }
    });
    look_inside(from, asked, [&](const std::string& name, const home_row&, const inner_parts& inner) {
        const auto found = inner.chains.find(name);
        if (found == inner.chains.end())
            return;
        const auto& chain = found->second;
        keep(2 * node_bytes + name.size() + chain.patch.surface.size() + 3 * chain.row.size());
        const auto& row = brought_chains_.emplace_back(chain_row{texts_.emplace_back(chain.row), chain.points});
        followed_.emplace(std::pair(name, chain.patch), &row);
    });
}

void page_sources::read_outside_floors(const reading& from) {
    asked_names asked{.room = growing_room(budget_)};
    const auto want_floor = [&](const std::string& floor) {
        if (!frames_.contains(floor))
            if (const auto* home = from.names.living(thing_kind::surface, floor))
                ask(from, asked, *home, floor);
    };
    const auto want = [&](const floor_points& points_by_floor) {
        for (const auto& [floor, points] : points_by_floor)
            want_floor(floor);
    };
    for (const auto& [floor, target] : paint_targets_)
        want_floor(target);
    each_standing([&](const standing_parts& parts) {
        for (const auto& paint : parts.paints)
            want_floor(paint.target);
        want(parts.outside);
        for (const auto& name : parts.names)
            if (const auto* followed = chain(name))
                want(followed->points);
    });
    look_inside(from, asked, [&](const std::string& name, const home_row& home, const inner_parts& inner) {
        const auto found = inner.floors.find(name);
        if (found == inner.floors.end())
            return;
        // Two nodes with the name, and one for the text of the pose.
        keep(4 * node_bytes + 2 * name.size());
        frames_.emplace(name, found->second.frame);
        poses_.emplace(std::pair(std::string("Surface"), name), found->second.pose);
        auto& pose = texts_.emplace_back();
        form_writer out(from.scope, pose, member_order::written);
        prefab_wire::write_effective_transform(out, found->second.pose);
        moved_floors_.emplace(home.entry.id, pose);
    });
}

void page_sources::read_seats(const reading& from) {
    asked_names asked{.room = growing_room(budget_)};
    const auto want = [&](std::string_view owner) {
        const auto* home = from.names.living(thing_kind::placement, owner);
        if (home == nullptr || seats_.contains(owner) || ask(from, asked, *home, owner))
            return;
        const auto& squares = from.pieces.squares;
        const auto square = std::ranges::lower_bound(
            squares, home->entry.square, [](square_place a, square_place b) { return place_order(a, b) < 0; },
            &square_pieces::place);
        const object_row row(from.scope, square->of(thing_list::placement)[home->row]);
        keep(node_bytes + owner.size());
        seats_.emplace(owner, pose("Placement", owner).value_or(row.seat()));
    };
    for (const auto& square : from.pieces.squares)
        for (const auto light : square.of(thing_list::light))
            if (const auto owner = canonical_object(light).find("owner"); owner && *owner != "null")
                want(canonical_decoded(canonical_object(*owner).at("id")));
    each_standing([&](const standing_parts& parts) {
        for (const auto& light : parts.lights)
            want(light.owner);
    });
    look_inside(from, asked, [&](const std::string& name, const home_row&, const inner_parts& inner) {
        if (const auto found = inner.seats.find(name); found != inner.seats.end()) {
            keep(node_bytes + name.size());
            seats_.emplace(name, found->second);
        }
    });
}

const standing_parts* page_sources::object(std::size_t square, std::size_t row) const noexcept {
    const auto found = objects_.find({square, row});
    return found == objects_.end() ? nullptr : &found->second;
}

std::optional<effective_transform> page_sources::pose(std::string_view kind, std::string_view owner) const {
    const auto found = poses_.find({std::string(kind), std::string(owner)});
    return found == poses_.end() ? std::nullopt : std::optional(found->second);
}

effective_transform page_sources::seat(std::string_view owner) const {
    const auto found = seats_.find(owner);
    if (found == seats_.end())
        reject(refusal(refusal_reason::reference_missing).placement_id(owner));
    return found->second;
}

const lattice_frame& page_sources::frame(std::string_view floor) const {
    const auto found = frames_.find(floor);
    if (found == frames_.end())
        reject(refusal(refusal_reason::reference_missing).surface_id(floor));
    return found->second;
}

std::optional<paint_dependency> page_sources::paint_target(std::string_view floor) const {
    const auto target = paint_targets_.find(floor);
    return target == paint_targets_.end() ? std::nullopt : paint_frame(target->second);
}

std::optional<paint_dependency> page_sources::paint_frame(std::string_view target) const {
    const auto found = frames_.find(target);
    if (found == frames_.end())
        return std::nullopt;
    return paint_dependency{found->first, found->second.cell_unit_metres, pose("Surface", target)};
}

const chain_row& page_sources::chain(std::string_view reference) const {
    const canonical_object name(reference);
    const auto found = chains_.find({name.at("anchor"), name.at("id")});
    if (found == chains_.end())
        reject(refusal(refusal_reason::reference_missing).subject_kind("chain"));
    return found->second;
}

const chain_row& page_sources::linked(std::string_view reference) const {
    const canonical_object name(reference);
    const anchored_name named{name.at("anchor"), name.at("id")};
    if (const auto found = chains_.find(named); found != chains_.end())
        return found->second;
    const auto found = linked_.find(named);
    if (found == linked_.end() || found->second.row.empty())
        reject(refusal(refusal_reason::reference_missing).subject_kind("record"));
    return found->second;
}

const chain_row* page_sources::chain(const standing_parts::outside_name& name) const {
    const auto& patch = name.patch;
    if (!name.chain || !patch)
        return nullptr;
    const auto found = followed_.find({name.id, *patch});
    return found == followed_.end() ? nullptr : found->second;
}

std::optional<std::string_view> page_sources::moved_floor(std::string_view floor) const noexcept {
    const auto found = moved_floors_.find(floor);
    return found == moved_floors_.end() ? std::nullopt : std::optional(found->second);
}

std::optional<std::string_view> page_sources::moved_record(std::string_view record) const noexcept {
    const auto found = moved_records_.find(record);
    return found == moved_records_.end() ? std::nullopt : std::optional(found->second);
}

} // namespace khaoz::worlddata::map
