#include "folder_homes.hpp"

#include "folder_numbers.hpp"
#include "folder_refusal.hpp"
#include "map_json.hpp"

#include "../json/token_reader.hpp"

#include <algorithm>
#include <array>
#include <optional>
#include <set>
#include <string>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

/// What format 9 calls the kinds that a name can have.
constexpr std::array<std::pair<std::string_view, thing_kind>, 10> child_kinds{
    {{"\"Placement\"", thing_kind::placement},
     {"\"Surface\"", thing_kind::surface},
     {"\"Record\"", thing_kind::record},
     {"\"WaterMedium\"", thing_kind::medium},
     {"\"WaterBody\"", thing_kind::water},
     {"\"Light\"", thing_kind::light},
     {"\"Marker\"", thing_kind::marker},
     {"\"RoofLink\"", thing_kind::roof_link},
     {"\"RoofGroup\"", thing_kind::roof_group},
     {"\"Storey\"", thing_kind::storey}}};

/// The lists whose rows have an id of their own.
constexpr std::array<std::pair<thing_list, thing_kind>, 11> named_lists{
    {{thing_list::placement, thing_kind::placement},
     {thing_list::instance, thing_kind::instance},
     {thing_list::light, thing_kind::light},
     {thing_list::marker, thing_kind::marker},
     {thing_list::spawn, thing_kind::spawn},
     {thing_list::player_spawn, thing_kind::player_spawn},
     {thing_list::roof_link, thing_kind::roof_link},
     {thing_list::roof_group, thing_kind::roof_group},
     {thing_list::storey, thing_kind::storey},
     {thing_list::surface, thing_kind::surface},
     {thing_list::water, thing_kind::water}}};

thing_kind kind_of_child(std::string_view quoted) {
    const auto rows = std::span(child_kinds);
    const auto found = std::ranges::find(rows, quoted, &std::pair<std::string_view, thing_kind>::first);
    if (found == rows.end())
        throw json::read_error{};
    return found->second;
}

std::optional<std::int64_t> number_in(std::string_view quoted) { return canonical_int64(canonical_inside(quoted)); }

struct found_name {
    home_row row;
    row_place at;
};
struct found_number {
    number_entry entry;
    row_place at;
};

int name_order(const id_entry& a, const id_entry& b) {
    if (const auto order = canonical_order(a.id, b.id); order != 0)
        return order;
    return static_cast<int>(a.kind) - static_cast<int>(b.kind);
}

/// The way in which a building writes its own name into the names of its children.
std::string escaped_name(std::string_view name) {
    constexpr std::string_view digits("0123456789ABCDEF");
    std::string text;
    for (const char letter : name) {
        const auto unit = static_cast<unsigned char>(letter);
        const bool plain = (unit >= '0' && unit <= '9') || (unit >= 'A' && unit <= 'Z') ||
                           (unit >= 'a' && unit <= 'z') || unit == '-' || unit == '_';
        if (plain)
            text.push_back(letter);
        else
            text.append(1, '%').append(1, digits[unit / 16U]).append(1, digits[unit % 16U]);
    }
    return text;
}

/// The starts that the names of the children of one building can have.
class child_groups {
  public:
    explicit child_groups(std::string_view instance)
        : own_(std::string(canonical_inside(instance)) + "/"),
          made_("prefab/" + escaped_name(canonical_decoded(instance)) + "/") {}

    [[nodiscard]] std::string_view of(std::string_view name) const {
        const auto inside = canonical_inside(name);
        for (const auto* start : {&own_, &made_})
            if (inside.starts_with(*start))
                return inside.substr(0, start->size() - 1);
        return inside;
    }

  private:
    std::string own_;
    std::string made_;
};

class name_finder {
  public:
    name_finder(const map_pieces& pieces, folder_budget& budget) : pieces_(pieces), budget_(budget) {}

    name_table find() {
        for (const auto& square : pieces_.squares) {
            square_ = square.place;
            add_things(square);
            const auto patches = square.patches();
            for (std::size_t at = 0; at < patches.size(); ++at)
                for (const auto record : canonical_items(canonical_object(patches[at]).at("records")))
                    add_name(canonical_object(record).at("id"), thing_kind::record, square.patch_row(at));
        }
        return {sorted_names(), sorted_numbers()};
    }

  private:
    void charge(std::uint64_t bytes) {
        // Room for the row and for the older half of its list while it grows.
        if (!budget_.charge(3 * bytes))
            throw budget_exceeded{};
    }

    void add_name(std::string_view id, thing_kind kind, const row_place& at, std::string_view group = {},
                  bool kept = false) {
        charge(sizeof(found_name));
        names_.push_back(
            {{{id, square_, kind, kept}, group.empty() ? canonical_inside(id) : group, !group.empty()}, at});
    }

    void add_number(std::optional<std::int64_t> number, std::string_view id, thing_kind kind, const row_place& at,
                    bool kept) {
        if (!number)
            refuse_row(at, folder_fault::malformed);
        charge(sizeof(found_number));
        numbers_.push_back({{number.value_or(0), id, square_, kind, kept}, at});
    }

    void add_things(const square_pieces& things) {
        for (const auto& [list, kind] : named_lists) {
            const auto rows = things.of(list);
            for (std::size_t at = 0; at < rows.size(); ++at)
                add_name(canonical_object(rows[at]).at("id"), kind, things.row_of(list, at));
        }
        const auto objects = things.of(thing_list::placement);
        for (std::size_t at = 0; at < objects.size(); ++at) {
            const canonical_object row(objects[at]);
            if (const auto number = row.find("numericId"))
                add_number(number_in(*number), row.at("id"), thing_kind::placement,
                           things.row_of(thing_list::placement, at), false);
        }
        std::set<std::string_view> standing;
        const auto buildings = things.of(thing_list::instance);
        for (std::size_t at = 0; at < buildings.size(); ++at) {
            const canonical_object row(buildings[at]);
            const auto id = row.at("id");
            if (!row.is_true("removed"))
                standing.insert(id);
            const child_groups groups(id);
            for (const auto binding : canonical_items(canonical_object(row.at("bindings")).at("entries")))
                add_child(binding, groups, standing.contains(id), things.row_of(thing_list::instance, at));
        }
        const auto transfers = things.of(thing_list::transfer);
        for (std::size_t at = 0; at < transfers.size(); ++at) {
            const canonical_object row(transfers[at]);
            const auto id = row.at("instanceId");
            add_child(row.at("binding"), child_groups(id), standing.contains(id),
                      things.row_of(thing_list::transfer, at));
        }
    }

    void add_child(std::string_view text, const child_groups& groups, bool standing, const row_place& at) {
        const canonical_object binding(text);
        const auto id = binding.at("worldId");
        const auto kind = kind_of_child(canonical_object(binding.at("child")).at("kind"));
        const bool kept = !standing || binding.is_true("removed");
        add_name(id, kind, at, groups.of(id), kept);
        if (const auto number = binding.find("numericId"); number && *number != "null")
            add_number(number_in(*number), id, kind, at, kept);
    }

    std::vector<home_row> sorted_names() {
        // A living name comes before the kept ones, and of those the last one found counts.
        std::ranges::stable_sort(names_, [](const found_name& a, const found_name& b) {
            const auto order = name_order(a.row.entry, b.row.entry);
            return order != 0 ? order < 0 : !a.row.entry.kept && b.row.entry.kept;
        });
        std::vector<home_row> homes;
        homes.reserve(names_.size());
        for (const auto& name : names_) {
            const auto& entry = name.row.entry;
            const bool again = !homes.empty() && name_order(homes.back().entry, entry) == 0;
            if (!again)
                homes.push_back(name.row);
            else if (!entry.kept)
                refuse_row(name.at, folder_fault::number_refused);
            else if (homes.back().entry.kept)
                homes.back() = name.row;
        }
        return homes;
    }

    std::vector<number_entry> sorted_numbers() {
        std::ranges::stable_sort(numbers_, [](const found_number& a, const found_number& b) {
            return a.entry.number != b.entry.number ? a.entry.number < b.entry.number : !a.entry.kept && b.entry.kept;
        });
        std::vector<number_entry> numbers;
        numbers.reserve(numbers_.size());
        for (const auto& [entry, at] : numbers_) {
            if (!may_stand(entry.number))
                refuse_row(at, folder_fault::number_refused, entry.number);
            const bool again = !numbers.empty() && numbers.back().number == entry.number;
            if (!again)
                numbers.push_back(entry);
            else if (!entry.kept || numbers.back().id != entry.id)
                refuse_row(at, folder_fault::number_refused, entry.number);
            else if (numbers.back().kept)
                numbers.back() = entry;
        }
        return numbers;
    }

    /// Whether the square that a number names has given it.
    [[nodiscard]] bool may_stand(std::int64_t number) const {
        const auto given = given_by(number);
        if (!given)
            return number >= 1 && number <= pieces_.settings.old_mark();
        const auto found = std::ranges::lower_bound(
            pieces_.squares, given->square, [](square_place a, square_place b) { return place_order(a, b) < 0; },
            &square_pieces::place);
        return found != pieces_.squares.end() && found->place == given->square && found->things &&
               given->count <= found->things->mark;
    }

    const map_pieces& pieces_;
    folder_budget& budget_;
    square_place square_{};
    std::vector<found_name> names_;
    std::vector<found_number> numbers_;
};

/// The names in one row that carry neither a square nor a slot of a floor in map.json.
class loose_names {
  public:
    using name = std::pair<thing_kind, std::string_view>;

    explicit loose_names(std::set<std::string_view> floors) : floors_(std::move(floors)) {}

    /// The children of a building keep their local names, so only its room and its changes count. A removed one names
    /// nothing.
    void walk_building(std::string_view row) {
        const canonical_object building(row);
        if (building.is_true("removed"))
            return;
        if (const auto parent = building.find("parentSpace"))
            walk(*parent);
        walk(building.at("overrides"), false);
    }

    void walk_mask(std::string_view row) {
        const canonical_object mask(row);
        const auto ref = mask.at("owner");
        const canonical_object owner(ref);
        if (owner.at("kind") != R"("Surface")" || !floors_.contains(owner.at("id")))
            walk(ref);
        walk(mask.at("support"));
    }

    /// Inside the changes of a building only references to the world count.
    void walk(std::string_view text, bool whole = true) {
        if (text.starts_with('[')) {
            for (const auto item : canonical_items(text))
                walk(item, whole);
        } else if (text.starts_with('{')) {
            const canonical_object object(text);
            const auto members = object.members();
            if (members.size() == 3 && object.find("scope") && object.find("kind") && object.find("id")) {
                if (object.at("scope") == "\"World\"")
                    found.emplace_back(kind_of_child(object.at("kind")), object.at("id"));
                return;
            }
            if (whole)
                add_members(object);
            for (const auto& member : members)
                walk(member.value, whole);
        }
    }

    std::vector<name> found;

  private:
    void add_members(const canonical_object& object) {
        constexpr std::array<std::pair<std::string_view, thing_kind>, 5> names{
            {{"surfaceId", thing_kind::surface},
             {"paintTargetSurfaceId", thing_kind::surface},
             {"spaceId", thing_kind::record},
             {"storeyId", thing_kind::storey},
             {"instanceId", thing_kind::instance}}};
        for (const auto& [member, kind] : names)
            if (const auto id = object.find(member);
                id && id->starts_with('"') && *id != "\"\"" && !(kind == thing_kind::surface && floors_.contains(*id)))
                found.emplace_back(kind, *id);
        if (const auto child = object.find("localChild"))
            found.emplace_back(kind_of_child(canonical_object(*child).at("kind")), object.at("worldId"));
    }

    std::set<std::string_view> floors_;
};

} // namespace

const home_row* name_table::home_for(thing_kind kind, std::string_view id) const {
    const id_entry wanted{id, {}, kind, false};
    const auto found = std::ranges::lower_bound(
        ids, wanted, [](const id_entry& a, const id_entry& b) { return name_order(a, b) < 0; }, &home_row::entry);
    return found != ids.end() && name_order(found->entry, wanted) == 0 ? &*found : nullptr;
}

const id_entry* name_table::find(thing_kind kind, std::string_view id) const {
    const auto* row = home_for(kind, id);
    return row == nullptr ? nullptr : &row->entry;
}

name_table find_names(const map_pieces& pieces, folder_budget& budget) { return name_finder(pieces, budget).find(); }

std::vector<name_entry> find_references(const map_pieces& pieces, const name_table& names, folder_budget& budget) {
    std::set<std::string_view> floors;
    for (const auto floor : pieces.settings.surfaces())
        floors.insert(canonical_object(floor).at("id"));
    loose_names loose(std::move(floors));
    std::vector<name_entry> references;
    for (const auto& square : pieces.squares) {
        const auto first = references.size();
        const auto add = [&](const row_place& row) {
            for (const auto& [kind, id] : loose.found) {
                const auto* home = names.find(kind, id);
                if (home == nullptr || home->kept)
                    refuse_row(row, folder_fault::missing_target);
                if (home->square == square.place)
                    continue;
                if (!budget.charge(3 * sizeof(name_entry)))
                    throw budget_exceeded{};
                references.push_back({square.place, home->square, id, kind});
            }
            loose.found.clear();
        };
        for (std::size_t list = 0; list < thing_list_names.size(); ++list) {
            const auto rows = square.of(static_cast<thing_list>(list));
            for (std::size_t at = 0; at < rows.size(); ++at) {
                const auto kind = static_cast<thing_list>(list);
                if (kind == thing_list::instance)
                    loose.walk_building(rows[at]);
                else if (kind == thing_list::plant_mask)
                    loose.walk_mask(rows[at]);
                else
                    loose.walk(rows[at]);
                add(square.row_of(static_cast<thing_list>(list), at));
            }
        }
        const auto patches = square.patches();
        for (std::size_t at = 0; at < patches.size(); ++at) {
            loose.walk(patches[at]);
            add(square.patch_row(at));
        }
        // Each name stands once for a square.
        const auto own = std::span(references).subspan(first);
        std::ranges::sort(own, [](const name_entry& a, const name_entry& b) { return page_before(a, b); });
        const auto twice = std::ranges::unique(
            own, [](const name_entry& a, const name_entry& b) { return a.kind == b.kind && a.id == b.id; });
        references.resize(references.size() - twice.size());
    }
    return references;
}

} // namespace khaoz::worlddata::map
