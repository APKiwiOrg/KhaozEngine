#include "folder_homes.hpp"

#include "folder_numbers.hpp"
#include "folder_refusal.hpp"
#include "map_json.hpp"
#include "map_text.hpp"
#include "verified_assets.hpp"

#include "../json/js_escape.hpp"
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

/// Whether map.json has a floor or a medium of this name, which has no square of its own.
bool in_settings(const folder_settings& settings, thing_kind kind, std::string_view id) noexcept {
    return (kind == thing_kind::surface && settings.surface_digest(id) != nullptr) ||
           (kind == thing_kind::medium && settings.medium_digest(id) != nullptr);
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
struct found_area {
    std::string_view name;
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
    name_finder(const map_pieces& pieces, const verified_assets& models, folder_budget& budget)
        : pieces_(pieces), models_(models), budget_(budget) {}

    name_table find() {
        for (const auto& square : pieces_.squares) {
            square_ = square.place;
            add_things(square);
            const auto patches = square.patches();
            for (std::size_t at = 0; at < patches.size(); ++at) {
                const canonical_object patch(patches[at]);
                for (const auto record : canonical_items(patch.at("records"))) {
                    add_name(canonical_object(record).at("id"), thing_kind::record, square.patch_row(at));
                    names_.back().row.anchor = patch.at("key");
                }
            }
        }
        check_areas();
        auto names = sorted_names();
        return {std::move(names), sorted_numbers(), std::move(texts_)};
    }

  private:
    void charge(std::uint64_t bytes) {
        // Room for the row and for the older half of its list while it grows.
        if (!budget_.charge(3 * bytes))
            throw budget_exceeded{};
    }

    void add_name(std::string_view id, thing_kind kind, const row_place& at, std::string_view group = {},
                  bool kept = false) {
        if (!kept && in_settings(pieces_.settings, kind, id))
            refuse_row(at, folder_fault::number_refused);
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
            const bool never_blank =
                kind == thing_kind::placement || kind == thing_kind::spawn || kind == thing_kind::player_spawn;
            const auto rows = things.of(list);
            for (std::size_t at = 0; at < rows.size(); ++at) {
                const auto id = canonical_object(rows[at]).at("id");
                if (never_blank)
                    refuse_blank(id, things.row_of(list, at));
                add_name(id, kind, things.row_of(list, at));
            }
        }
        const auto areas = things.of(thing_list::area);
        for (std::size_t at = 0; at < areas.size(); ++at) {
            const found_area area{canonical_object(areas[at]).at("name"), things.row_of(thing_list::area, at)};
            refuse_blank(area.name, area.at);
            charge(sizeof(found_area));
            areas_.push_back(area);
        }
        const auto taken = attached_resources(things);
        const auto objects = things.of(thing_list::placement);
        for (std::size_t at = 0; at < objects.size(); ++at) {
            const canonical_object row(objects[at]);
            if (const auto model = row.find("assetId"))
                add_brought(row.at("id"), *model, taken, things.row_of(thing_list::placement, at));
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

    /// An object, the kind of an attachment and its resource, all as the exact bytes of a row.
    using attached = std::set<std::array<std::string_view, 3>>;

    /// What stands as rows of its own and comes no longer out of a model.
    attached attached_resources(const square_pieces& things) {
        attached taken;
        for (const auto text : things.of(thing_list::attachment)) {
            charge(128);
            const canonical_object row(text);
            taken.insert({row.at("placementId"), row.at("kind"), row.at("resourceId")});
        }
        return taken;
    }

    /// The floors, rooms and lights that the model of an object brings, under the names that format 9 gives them.
    void add_brought(std::string_view object, std::string_view model, const attached& taken, const row_place& at) {
        const auto* asset = models_.graph().find_asset(canonical_decoded(model));
        if (asset == nullptr)
            return;
        const auto add = [&](std::string_view resource, std::string_view child, thing_kind kind) {
            charge(sizeof(std::string) + 2 * (object.size() + 6 * (resource.size() + child.size())));
            auto& name = texts_.emplace_back(object.substr(0, object.size() - 1));
            for (const auto part : {resource, child}) {
                name.push_back('/');
                json::append_escaped(name, part);
            }
            name.push_back('"');
            add_name(name, kind, at);
            names_.back().row.object = object;
        };
        const auto comes_from_model = [&](std::string_view kind, std::string_view resource) {
            std::string quoted("\"");
            json::append_escaped(quoted, resource);
            return !taken.contains({object, kind, quoted.append("\"")});
        };
        for (const auto& resource : asset->support_resource_ids)
            if (const auto* support = models_.find_support(resource);
                support != nullptr && comes_from_model("\"Support\"", resource)) {
                for (const auto& surface : support->surfaces)
                    add(resource, surface.id, thing_kind::surface);
                for (const auto& patch : support->patches)
                    for (const auto& record : patch.data().records)
                        add(resource, record.id, thing_kind::record);
            }
        for (const auto& resource : asset->light_resource_ids)
            if (const auto* light = models_.find_light(resource);
                light != nullptr && comes_from_model("\"Light\"", resource))
                add(resource, light->id, thing_kind::light);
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

    static void refuse_blank(std::string_view name, const row_place& at) {
        if (blank(canonical_decoded(name)))
            refuse_row(at, folder_fault::malformed);
    }

    /// People and scripts find an area by its name alone, so it stands once in the whole map.
    void check_areas() {
        std::ranges::stable_sort(areas_, {}, &found_area::name);
        const auto twice = std::ranges::adjacent_find(areas_, {}, &found_area::name);
        if (twice != areas_.end())
            refuse_row(std::next(twice)->at, folder_fault::number_refused);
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
            // The name out of a model is in no page, so a kept one stays beside it.
            if (!again || (entry.kept && !homes.back().object.empty()))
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
    const verified_assets& models_;
    folder_budget& budget_;
    square_place square_{};
    std::deque<std::string> texts_;
    std::vector<found_name> names_;
    std::vector<found_number> numbers_;
    std::vector<found_area> areas_;
};

struct loose_name {
    thing_kind kind;
    std::string_view id;
    /// The patch in which a room or a line must stand. A reader finds its square from there.
    std::string_view anchor{};
};

/// The names in one row that carry neither a square nor a slot of a floor in map.json.
class loose_names {
  public:
    explicit loose_names(const folder_settings& settings) noexcept : settings_(settings) {}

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
                    add(kind_of_child(object.at("kind")), object.at("id"));
                return;
            }
            if (whole)
                add_members(object);
            for (const auto& member : members)
                walk(member.value, whole);
        }
    }

    std::vector<loose_name> found;

  private:
    void add(thing_kind kind, std::string_view id) {
        if (!in_settings(settings_, kind, id))
            found.push_back({kind, id});
    }

    void add_members(const canonical_object& object) {
        constexpr std::array<std::pair<std::string_view, thing_kind>, 5> names{
            {{"surfaceId", thing_kind::surface},
             {"paintTargetSurfaceId", thing_kind::surface},
             {"spaceId", thing_kind::record},
             {"storeyId", thing_kind::storey},
             {"instanceId", thing_kind::instance}}};
        for (const auto& [member, kind] : names)
            if (const auto id = object.find(member); id && id->starts_with('"') && *id != "\"\"")
                add(kind, *id);
        if (const auto child = object.find("localChild"))
            add(kind_of_child(canonical_object(*child).at("kind")), object.at("worldId"));
        if (const auto anchor = object.find("anchor"); object.members().size() == 2 && anchor && object.find("id"))
            found.push_back({thing_kind::record, object.at("id"), *anchor});
    }

    const folder_settings& settings_;
};

/// What a person calls the row, by the first of its members that is a name.
named_thing name_of_row(std::string_view list, const canonical_object& row) {
    for (const std::string_view member : {"id", "name", "ownerId", "resourceId", "instanceId"})
        if (const auto name = row.find(member))
            return {list, canonical_decoded(*name)};
    for (const auto& [member, name] :
         {std::pair<std::string_view, std::string_view>{"owner", "id"}, {"key", "surfaceId"}})
        if (const auto inside = row.find(member))
            return {list, canonical_decoded(canonical_object(*inside).at(name))};
    return {list, {}};
}

[[noreturn]] void refuse_target(const row_place& place, std::string_view list, std::string_view row,
                                const loose_name& target) {
    refuse_missing(
        place, {name_of_row(list, canonical_object(row)),
                named_thing{thing_kind_names[static_cast<std::size_t>(target.kind)], canonical_decoded(target.id)}});
}

/// What must stand beside a row, or in map.json when it is a medium.
std::optional<loose_name> owner_of(thing_list list, const canonical_object& row) {
    if (list == thing_list::attachment)
        return loose_name{thing_kind::placement, row.at("placementId")};
    if (list == thing_list::water)
        return loose_name{thing_kind::medium, row.at("medium")};
    if (list == thing_list::transform)
        return loose_name{kind_of_child(row.at("kind")), row.at("ownerId")};
    return std::nullopt;
}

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

name_table find_names(const map_pieces& pieces, const verified_assets& models, folder_budget& budget) {
    return name_finder(pieces, models, budget).find();
}

std::vector<name_entry> find_references(const map_pieces& pieces, const name_table& names, folder_budget& budget) {
    loose_names loose(pieces.settings);
    std::vector<name_entry> references;
    for (const auto& square : pieces.squares) {
        const auto first = references.size();
        const auto add = [&](const row_place& place, std::string_view list, std::string_view row) {
            for (const auto& target : loose.found) {
                const auto& [kind, id, anchor] = target;
                const auto* home = names.home_for(kind, id);
                // Format 9 leaves an object in the list of the roofs when it goes.
                if (list == "roof" && home != nullptr && home->entry.kept)
                    continue;
                // A child of a building has its patch in the model, so only its name is known here.
                if (home == nullptr || home->entry.kept ||
                    (!anchor.empty() && !home->anchor.empty() && home->anchor != anchor))
                    refuse_target(place, list, row, target);
                if (home->entry.square == square.place || !anchor.empty())
                    continue;
                if (!budget.charge(3 * sizeof(name_entry)))
                    throw budget_exceeded{};
                references.push_back({square.place, home->entry.square, id, kind});
            }
            loose.found.clear();
        };
        // Boxes and digests take a transform and an attachment only from the square of their owner.
        const auto stands_here = [&](const loose_name& owner) {
            if (owner.kind == thing_kind::medium && in_settings(pieces.settings, owner.kind, owner.id))
                return true;
            const auto* home = names.home_for(owner.kind, owner.id);
            return home != nullptr && !home->entry.kept && !home->from_building && home->object.empty() &&
                   home->entry.square == square.place;
        };
        for (std::size_t n = 0; n < thing_list_names.size(); ++n) {
            const auto list = static_cast<thing_list>(n);
            const auto rows = square.of(list);
            for (std::size_t at = 0; at < rows.size(); ++at) {
                const canonical_object row(rows[at]);
                if (list == thing_list::attachment && row.is_true("retired"))
                    continue;
                if (const auto owner = owner_of(list, row); owner && !stands_here(*owner))
                    refuse_target(square.row_of(list, at), thing_list_names[n], rows[at], *owner);
                if (list == thing_list::instance)
                    loose.walk_building(rows[at]);
                else
                    loose.walk(rows[at]);
                add(square.row_of(list, at), thing_list_names[n], rows[at]);
            }
        }
        const auto patches = square.patches();
        for (std::size_t at = 0; at < patches.size(); ++at) {
            loose.walk(patches[at]);
            add(square.patch_row(at), "patch", patches[at]);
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
