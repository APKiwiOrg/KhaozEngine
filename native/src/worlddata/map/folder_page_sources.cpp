#include "folder_page_sources.hpp"

#include "map_json.hpp"
#include "prefab_set.hpp"
#include "refusal_error.hpp"
#include "resource_transforms.hpp"

#include "../json/json_reader.hpp"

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

} // namespace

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
    // Beside the list a digest looks up transforms, supports and floors.
    constexpr std::uint64_t row_bytes = 256;
    const auto rows = (square.things ? square.things->rows.size() : 0) + square.patches().size();
    return row_bytes * (rows + 1);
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

page_sources::page_sources(const fp::FpScope& scope, const map_pieces& pieces, folder_buildings& buildings,
                           folder_budget& budget)
    : budget_(budget), form_(pieces.settings.members()) {
    for (const auto floor : pieces.settings.surfaces())
        read_floor(floor);
    keep(pieces.squares.size() * sizeof(std::vector<standing_parts>));
    buildings_.resize(pieces.squares.size());
    for (std::size_t at = 0; at < pieces.squares.size(); ++at) {
        const auto& square = pieces.squares[at];
        for (const auto floor : square.of(thing_list::surface))
            read_floor(floor);
        read_transforms(square);
        read_chains(at, square);
        const typed_rows<prefab_set_block> rows(form_, square, thing_list::instance, budget);
        if (!rows)
            continue;
        const auto& instances = rows->data().instances;
        buildings_[at].reserve(instances.size());
        for (std::size_t row = 0; row < instances.size(); ++row) {
            auto& parts = buildings_[at].emplace_back();
            if (!instances[row].removed)
                parts = at_row(square.row_of(thing_list::instance, row),
                               [&] { return buildings.building(instances[row], budget); });
        }
    }
    read_outside_floors(scope, pieces, buildings);
    read_seats(scope, pieces);
}

void page_sources::keep(std::uint64_t bytes) {
    if (!budget_.charge(bytes))
        throw budget_exceeded{};
}

void page_sources::read_floor(std::string_view floor) {
    const canonical_object row(floor);
    const canonical_object frame(row.at("frame"));
    keep(node_bytes + row.at("id").size());
    frames_.emplace(canonical_decoded(row.at("id")),
                    lattice_frame{unit_of(frame.at("cellUnitMetres")), unit_of(frame.at("heightUnitMetres")),
                                  frame.at("rowDirection") == R"("NegativeZ")" ? row_direction::negative_z
                                                                               : row_direction::positive_z});
}

void page_sources::read_transforms(const square_pieces& square) {
    const typed_rows<resource_transforms_block> typed(form_, square, thing_list::transform, budget_);
    if (!typed)
        return;
    const auto rows = square.of(thing_list::transform);
    for (std::size_t at = 0; at < rows.size(); ++at) {
        const auto& row = typed->rows()[at];
        keep(node_bytes + row.owner_id.size());
        poses_.emplace(std::pair(std::string(row.kind), std::string(row.owner_id)), row.pose);
        const canonical_object text(rows[at]);
        if (text.at("kind") == R"("Surface")")
            moved_floors_.emplace(text.at("ownerId"), text.at("transform"));
        else if (text.at("kind") == R"("Record")")
            moved_records_.emplace(text.at("ownerId"), rows[at]);
    }
}

void page_sources::read_chains(std::size_t at, const square_pieces& square) {
    const auto patches = square.patches();
    for (std::size_t patch = 0; patch < patches.size(); ++patch) {
        const canonical_object text(patches[patch]);
        const auto records = canonical_items(text.at("records"));
        const auto is_chain = [](std::string_view record) {
            return canonical_object(record).at("type") == R"("chain")";
        };
        if (std::ranges::none_of(records, is_chain))
            continue;
        const budget_room room(budget_, row_form::typed_bytes(patches[patch].size()));
        const auto typed = row_form::read_patch(patches[patch]);
        for (std::size_t record = 0; record < records.size(); ++record) {
            if (!is_chain(records[record]))
                continue;
            // A point takes less room than the text that names its floor and its place.
            keep(node_bytes + 2 * records[record].size());
            chain_row row{at, records[record], {}};
            add_points(row.points, typed.data().records[record]);
            chains_.emplace(anchored_name{text.at("key"), canonical_object(records[record]).at("id")}, std::move(row));
        }
    }
}

void page_sources::keep_wanted(const standing_parts& parts, std::set<std::string, std::less<>>& wanted) {
    for (const auto& [name, floor] : parts.floors)
        if (wanted.erase(name) != 0) {
            keep(2 * (node_bytes + name.size()));
            frames_.emplace(name, floor.frame);
            poses_.emplace(std::pair(std::string("Surface"), name), floor.pose);
        }
}

void page_sources::read_outside_floors(const fp::FpScope& scope, const map_pieces& pieces,
                                       folder_buildings& buildings) {
    // Only few walls stand on a floor of another building or of a model, so only those floors stay.
    std::set<std::string, std::less<>> wanted;
    for (const auto& square : buildings_)
        for (const auto& building : square)
            for (const auto& [floor, points] : building.outside)
                if (!frames_.contains(floor)) {
                    keep(node_bytes + floor.size());
                    wanted.insert(floor);
                }
    for (auto& square : buildings_)
        for (auto& building : square) {
            keep_wanted(building, wanted);
            building.floors.clear();
        }
    if (wanted.empty())
        return;
    for (const auto& square : pieces.squares) {
        const auto rows = square.of(thing_list::placement);
        for (std::size_t at = 0; at < rows.size(); ++at)
            at_row(square.row_of(thing_list::placement, at), [&] {
                const object_row object(scope, rows[at]);
                const auto start = object.id + "/";
                if (const auto floor = wanted.lower_bound(start); floor == wanted.end() || !floor->starts_with(start))
                    return;
                const auto parts =
                    buildings.object_parts(object.value, pose("Placement", object.id).value_or(object.seat()), {});
                const budget_room room(budget_, parts.retained_bytes());
                keep_wanted(parts, wanted);
            });
    }
}

void page_sources::read_seats(const fp::FpScope& scope, const map_pieces& pieces) {
    // Only few objects own a light, so only their poses stay.
    std::set<std::string, std::less<>> wanted;
    for (const auto& square : pieces.squares)
        for (const auto light : square.of(thing_list::light))
            if (const auto owner = canonical_object(light).find("owner"); owner && *owner != "null") {
                keep(node_bytes + owner->size());
                wanted.insert(canonical_decoded(canonical_object(*owner).at("id")));
            }
    for (const auto& square : buildings_)
        for (const auto& building : square)
            for (const auto& light : building.lights) {
                keep(node_bytes + light.owner.size());
                wanted.insert(light.owner);
            }
    for (auto& square : buildings_)
        for (auto& building : square) {
            for (const auto& [owner, seat] : building.seats)
                if (wanted.contains(owner))
                    seats_.emplace(owner, seat);
            building.seats.clear();
        }
    for (const auto& square : pieces.squares)
        for (const auto row : square.of(thing_list::placement)) {
            if (wanted.empty())
                return;
            const auto id = canonical_decoded(canonical_object(row).at("id"));
            if (wanted.contains(id))
                seats_.emplace(id, pose("Placement", id).value_or(object_row(scope, row).seat()));
        }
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

const chain_row& page_sources::chain(std::string_view reference) const {
    const canonical_object name(reference);
    const auto found = chains_.find({name.at("anchor"), name.at("id")});
    if (found == chains_.end())
        reject(refusal(refusal_reason::reference_missing).subject_kind("chain"));
    return found->second;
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
